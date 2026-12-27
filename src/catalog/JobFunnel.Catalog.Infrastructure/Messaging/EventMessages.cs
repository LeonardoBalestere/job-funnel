using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using JobFunnel.Catalog.Domain.Postings;
using JobFunnel.Catalog.Infrastructure.Persistence;

namespace JobFunnel.Catalog.Infrastructure.Messaging;

/// <summary>
/// The events Catalog publishes, as they travel: their names, routing keys and JSON bodies.
/// </summary>
/// <remarks>
/// Every body carries the event's id, its tenant, the time it occurred and the version of the
/// posting (docs/architecture.md). Events are fat: <c>PostingCataloged</c> carries the whole
/// posting, so a consumer never calls Catalog back.
/// </remarks>
public static class EventMessages
{
    /// <summary>
    /// The topic exchange every service publishes its domain events to.
    /// </summary>
    public const string Exchange = JobFunnel.Messaging.MessageNames.Exchange;

    public const string PostingCatalogedType = "PostingCataloged";

    public const string PostingRecatalogedType = "PostingRecataloged";

    /// <summary>
    /// Routing keys are <c>&lt;producer&gt;.&lt;event&gt;</c>.
    /// </summary>
    public const string PostingCatalogedRoutingKey = "catalog.posting-cataloged";

    public const string PostingRecatalogedRoutingKey = "catalog.posting-recataloged";

    public static JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    public static string RoutingKeyFor(string type) => type switch
    {
        PostingCatalogedType => PostingCatalogedRoutingKey,
        PostingRecatalogedType => PostingRecatalogedRoutingKey,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Catalog publishes no such event."),
    };

    internal static OutboxDocument ToOutboxDocument(PostingCataloged cataloged) =>
        ToOutboxDocument(PostingCatalogedType, cataloged.TenantId.Value, cataloged.OccurredAt, PostingCatalogedMessage.From(cataloged));

    internal static OutboxDocument ToOutboxDocument(PostingRecataloged recataloged) =>
        ToOutboxDocument(PostingRecatalogedType, recataloged.TenantId.Value, recataloged.OccurredAt, PostingCatalogedMessage.From(recataloged));

    private static OutboxDocument ToOutboxDocument(string type, Guid tenantId, DateTimeOffset occurredAt, PostingCatalogedMessage message)
    {
        var activity = Activity.Current;
        return new OutboxDocument
        {
            Id = message.Id,
            TenantId = tenantId,
            Type = type,
            Payload = JsonSerializer.Serialize(message, JsonOptions),
            OccurredAt = occurredAt.UtcDateTime,
            TraceParent = activity?.IdFormat == ActivityIdFormat.W3C ? activity.Id : null,
            TraceState = activity?.TraceStateString,
        };
    }
}

/// <summary>
/// The body of <c>PostingCataloged</c> and of <c>PostingRecataloged</c>: the posting's whole
/// snapshot; <c>PostingRecataloged</c> adds the posting's aliases.
/// </summary>
public sealed record PostingCatalogedMessage(
    Guid Id,
    Guid TenantId,
    DateTimeOffset OccurredAt,
    string PostingId,
    int PostingVersion,
    Uri Url,
    string Title,
    string Company,
    string Location,
    WorkMode WorkMode,
    string Level,
    bool International,
    string SalaryText,
    string Channel,
    Origin Origin,
    int? FitScore,
    string? FitReason,
    DateOnly? PublishedAt,
    IReadOnlyList<string> Terms,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Aliases = null)
{
    internal static PostingCatalogedMessage From(PostingCataloged cataloged) =>
        From(cataloged.Id, cataloged.TenantId, cataloged.OccurredAt, cataloged.PostingId, cataloged.PostingVersion, cataloged.Link, cataloged.Posting, aliases: null);

    internal static PostingCatalogedMessage From(PostingRecataloged recataloged) =>
        From(recataloged.Id, recataloged.TenantId, recataloged.OccurredAt, recataloged.PostingId, recataloged.PostingVersion, recataloged.Link, recataloged.Posting, recataloged.Aliases);

    private static PostingCatalogedMessage From(
        Guid id,
        Domain.Tenancy.TenantId tenantId,
        DateTimeOffset occurredAt,
        string postingId,
        int postingVersion,
        Uri link,
        JobPostingDetails posting,
        IReadOnlyList<string>? aliases)
    {
        return new(
            id,
            tenantId.Value,
            occurredAt,
            postingId,
            postingVersion,
            link,
            posting.Title,
            posting.Company,
            posting.Location,
            posting.WorkMode,
            posting.Level,
            posting.International,
            posting.SalaryText,
            posting.Channel,
            posting.Origin,
            posting.FitScore,
            posting.FitReason,
            posting.PublishedAt,
            posting.Terms,
            aliases);
    }
}
