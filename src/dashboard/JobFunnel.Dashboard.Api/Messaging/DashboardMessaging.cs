using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using JobFunnel.Dashboard.Api.Metrics;
using JobFunnel.Dashboard.Api.Persistence;
using JobFunnel.Dashboard.Domain.Timelines;
using JobFunnel.Messaging;
using Microsoft.Extensions.Options;

namespace JobFunnel.Dashboard.Api.Messaging;

/// <summary>
/// Dashboard's side of the broker: one durable queue bound to the four events it derives
/// everything from (docs/architecture.md, Events).
/// </summary>
public static class DashboardMessaging
{
    public const string ActivitySourceName = "JobFunnel.Dashboard.Messaging";

    public const string QueueName = "dashboard.events";

    /// <summary>
    /// The queue the producers' replays go to (<see cref="JobFunnel.Messaging.OutboxReplay"/>).
    /// </summary>
    public const string ReplayQueueName = JobFunnel.Messaging.OutboxReplay.DashboardQueue;

    public const string PostingCatalogedType = "PostingCataloged";
    public const string PostingRecatalogedType = "PostingRecataloged";
    public const string TaxonomyChangedType = "TaxonomyChanged";
    public const string OpportunityStatusChangedType = "OpportunityStatusChanged";

    internal static readonly ActivitySource ActivitySource = new(ActivitySourceName);

    internal static JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>
    /// Consumes the events when the configuration names a broker (<see cref="RabbitMqOptions"/>).
    /// </summary>
    public static IServiceCollection AddDashboardMessaging(this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection(RabbitMqOptions.Section);
        services.Configure<RabbitMqOptions>(section);
        if (!string.IsNullOrWhiteSpace(section[nameof(RabbitMqOptions.Host)]))
        {
            services.AddHostedService<DashboardConsumer>();
            services.AddHostedService<DashboardReplayConsumer>();
        }

        return services;
    }
}

/// <summary>
/// Keeps the Timelines and Term Coverage from the events of Catalog and Funnel. Each write is
/// conditioned on the version the event carries, so a redelivery or a late event changes nothing;
/// an unreadable event is dead-lettered at once, and any other failure is retried.
/// </summary>
internal partial class DashboardConsumer(
    TimelineStore store,
    SummaryCache cache,
    IOptions<RabbitMqOptions> options,
    TimeProvider time,
    ILogger<DashboardConsumer> logger) : RetryingConsumer(options, time, logger)
{
    protected override string Queue => DashboardMessaging.QueueName;

    /// <summary>
    /// Whether an event of a type Dashboard does not consume is passed over rather than
    /// dead-lettered: a replay carries the producer's whole log.
    /// </summary>
    protected virtual bool PassesOverOtherTypes => false;

    protected override IReadOnlyList<string> RoutingKeys { get; } =
    [
        "catalog.posting-cataloged",
        "catalog.posting-recataloged",
        "catalog.taxonomy-changed",
        "funnel.opportunity-status-changed",
    ];

    protected override ActivitySource ActivitySource => DashboardMessaging.ActivitySource;

    protected override async Task HandleAsync(ReceivedMessage message, CancellationToken cancellationToken)
    {
        // Told by the AMQP type: a retry comes back through the default exchange, without the
        // routing key it was published with.
        var type = message.Properties.Type;
        var changed = type switch
        {
            DashboardMessaging.PostingCatalogedType or DashboardMessaging.PostingRecatalogedType => await ApplyPostingAsync(Read<PostingMessage>(message), cancellationToken),
            DashboardMessaging.OpportunityStatusChangedType => await ApplyStatusAsync(Read<StatusChangedMessage>(message), cancellationToken),
            DashboardMessaging.TaxonomyChangedType => await ApplyTaxonomyAsync(Read<TaxonomyChangedMessage>(message), cancellationToken),
            _ when PassesOverOtherTypes => false,
            _ => throw new UndeliverableMessageException($"Dashboard does not consume {type ?? "untyped"} messages."),
        };
        Activity.Current?.SetTag("job_funnel.outcome", changed ? "Applied" : "AlreadyApplied");
        LogProcessed(logger, message.MessageId, type, changed);
    }

    private async Task<bool> ApplyPostingAsync(PostingMessage posting, CancellationToken cancellationToken)
    {
        if (posting.TenantId == Guid.Empty || string.IsNullOrWhiteSpace(posting.PostingId) || posting.PostingVersion < 1)
        {
            throw new UndeliverableMessageException("The message is not a readable posting event.");
        }

        // What a posting's trace is found by in Grafana (deploy/README.md).
        Activity.Current?.SetTag("job_funnel.posting_id", posting.PostingId);

        var snapshot = new PostingSnapshot(
            posting.PostingVersion,
            posting.OccurredAt,
            posting.Channel ?? "",
            posting.Origin ?? "",
            posting.Level ?? "",
            posting.International,
            posting.FitScore,
            [.. (posting.ClassifiedTerms ?? []).Select(t => new TimelineTerm(t.TermId, t.RequirementLevel))]);
        return await InvalidatedIfChangedAsync(
            posting.TenantId, await store.ApplyAsync(posting.TenantId, posting.PostingId, timeline => timeline.With(snapshot), cancellationToken));
    }

    private async Task<bool> ApplyStatusAsync(StatusChangedMessage change, CancellationToken cancellationToken)
    {
        if (change.TenantId == Guid.Empty || change.OpportunityVersion < 1)
        {
            throw new UndeliverableMessageException("The message is not a readable OpportunityStatusChanged.");
        }

        // Funnel's events from before they carried the posting id cannot be placed on a Timeline;
        // the replay of Funnel's event log brings them back with it.
        if (string.IsNullOrWhiteSpace(change.PostingId))
        {
            LogWithoutPosting(logger, change.Id);
            return false;
        }

        var status = new StatusChange(
            change.OpportunityId, change.OpportunityVersion, change.OccurredAt, change.FromStatus, change.ToStatus, change.DiscardReason, change.VoidedEarlierTransitions);
        return await InvalidatedIfChangedAsync(
            change.TenantId, await store.ApplyAsync(change.TenantId, change.PostingId, timeline => timeline.With(status), cancellationToken));
    }

    private async Task<bool> ApplyTaxonomyAsync(TaxonomyChangedMessage changed, CancellationToken cancellationToken)
    {
        if (changed.TenantId == Guid.Empty || string.IsNullOrWhiteSpace(changed.TermId) || changed.TermVersion < 1)
        {
            throw new UndeliverableMessageException("The message is not a readable TaxonomyChanged.");
        }

        return await InvalidatedIfChangedAsync(
            changed.TenantId,
            await store.ApplyAsync(
                new TermCoverage(changed.TenantId, changed.TermId, changed.Name ?? "", changed.Category ?? "", changed.Coverage ?? "", changed.TermVersion, changed.MergedIntoTermId is not null),
                cancellationToken));
    }

    // Any change to a tenant's data makes its cached summaries stale.
    private async Task<bool> InvalidatedIfChangedAsync(Guid tenantId, bool changed)
    {
        if (changed)
        {
            await cache.InvalidateAsync(tenantId);
        }

        return changed;
    }

    private static T Read<T>(ReceivedMessage message)
        where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(message.Body.Span, DashboardMessaging.JsonOptions)
                ?? throw new UndeliverableMessageException($"The message is not a readable {typeof(T).Name}.");
        }
        catch (JsonException exception)
        {
            throw new UndeliverableMessageException($"The message is not a readable {typeof(T).Name}.", exception);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Skipped event {EventId}: an OpportunityStatusChanged without a posting id")]
    private static partial void LogWithoutPosting(ILogger logger, Guid eventId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Processed event {EventId} of type {Type}: changed {Changed}")]
    private static partial void LogProcessed(ILogger logger, string? eventId, string? type, bool changed);
}

/// <summary>
/// Consumes the producers' replays as the live events, with the same writes: an event already
/// applied changes nothing, so replaying twice gives the same Timelines. Its queue is bound to
/// nothing; a replay publishes to it directly.
/// </summary>
internal sealed class DashboardReplayConsumer(
    TimelineStore store,
    SummaryCache cache,
    IOptions<RabbitMqOptions> options,
    TimeProvider time,
    ILogger<DashboardConsumer> logger) : DashboardConsumer(store, cache, options, time, logger)
{
    protected override string Queue => DashboardMessaging.ReplayQueueName;

    protected override IReadOnlyList<string> RoutingKeys => [];

    protected override bool PassesOverOtherTypes => true;
}

internal sealed record PostingMessage(
    Guid Id,
    Guid TenantId,
    DateTimeOffset OccurredAt,
    string PostingId,
    int PostingVersion,
    string? Channel,
    string? Origin,
    string? Level,
    bool International,
    int? FitScore,
    IReadOnlyList<ClassifiedTermMessage>? ClassifiedTerms);

internal sealed record ClassifiedTermMessage(string TermId, string RequirementLevel);

internal sealed record StatusChangedMessage(
    Guid Id,
    Guid TenantId,
    DateTimeOffset OccurredAt,
    Guid OpportunityId,
    int OpportunityVersion,
    Status FromStatus,
    Status ToStatus,
    string? DiscardReason,
    bool VoidedEarlierTransitions,
    string? PostingId);

internal sealed record TaxonomyChangedMessage(
    Guid Id,
    Guid TenantId,
    DateTimeOffset OccurredAt,
    string TermId,
    int TermVersion,
    string? Name,
    string? Category,
    string? Coverage,
    string? MergedIntoTermId);
