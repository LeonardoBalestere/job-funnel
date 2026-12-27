using System.Diagnostics;
using System.Text.Json;
using JobFunnel.Funnel.Domain;
using JobFunnel.Messaging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace JobFunnel.Funnel.Infrastructure.Messaging;

/// <summary>
/// Consumes Catalog's <c>PostingCataloged</c> and <c>PostingRecataloged</c> from Funnel's own queue and puts each posting into
/// its tenant's funnel (<see cref="PostingCatalogedProcessor"/>). Funnel rule 1: this is how an
/// Opportunity is created. The processed-event record makes a redelivery harmless; an event that
/// is unreadable or breaks a domain rule is dead-lettered at once, and any other failure, such as
/// SQL Server restarting, is retried (<see cref="RetryingConsumer"/>).
/// </summary>
internal sealed partial class PostingCatalogedConsumer(
    PostingCatalogedProcessor processor,
    IOptions<RabbitMqOptions> options,
    TimeProvider time,
    ILogger<PostingCatalogedConsumer> logger) : RetryingConsumer(options, time, logger)
{
    public const string QueueName = "funnel.posting-cataloged";

    protected override string Queue => QueueName;

    // The same queue takes PostingRecataloged, so a merge is never applied before the
    // PostingCataloged events published before it.
    protected override IReadOnlyList<string> RoutingKeys { get; } = [PostingCatalogedEvent.RoutingKey, PostingCatalogedEvent.RecatalogedRoutingKey];

    protected override ActivitySource ActivitySource => FunnelMessaging.ActivitySource;

    protected override async Task HandleAsync(ReceivedMessage message, CancellationToken cancellationToken)
    {
        PostingCatalogedEvent? cataloged;
        try
        {
            cataloged = JsonSerializer.Deserialize<PostingCatalogedEvent>(message.Body.Span, EventMessages.JsonOptions);
        }
        catch (JsonException exception)
        {
            throw new UndeliverableMessageException("The message is not a readable PostingCataloged.", exception);
        }

        if (cataloged is null || cataloged.Id == Guid.Empty || cataloged.TenantId == Guid.Empty || string.IsNullOrWhiteSpace(cataloged.PostingId))
        {
            throw new UndeliverableMessageException("The message is not a readable PostingCataloged.");
        }

        // What a posting's trace is found by in Grafana (deploy/README.md).
        Activity.Current?.SetTag("job_funnel.posting_id", cataloged.PostingId);
        try
        {
            // A retry comes back through the default exchange, so the event is told by its AMQP
            // type rather than by the routing key it was delivered with.
            var recataloged = message.Properties.Type == PostingCatalogedEvent.RecatalogedType;
            var outcome = await processor.ProcessAsync(cataloged, recataloged, cancellationToken);
            Activity.Current?.SetTag("job_funnel.outcome", outcome.ToString());
            LogProcessed(logger, cataloged.Id, cataloged.PostingId, outcome);
        }
        catch (DomainRuleException exception)
        {
            throw new UndeliverableMessageException($"Event {cataloged.Id} for posting {cataloged.PostingId} breaks a domain rule.", exception);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Processed event {EventId} for posting {PostingId}: {Outcome}")]
    private static partial void LogProcessed(ILogger logger, Guid eventId, string postingId, PostingCatalogedOutcome outcome);
}
