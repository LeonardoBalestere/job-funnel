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

    /// <summary>
    /// Routing keys are <c>&lt;producer&gt;.&lt;event&gt;</c>.
    /// </summary>
    public const string PostingCatalogedRoutingKey = "catalog.posting-cataloged";

    public static JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    public static string RoutingKeyFor(string type) => type switch
    {
        PostingCatalogedType => PostingCatalogedRoutingKey,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Catalog publishes no such event."),
    };

    internal static OutboxDocument ToOutboxDocument(PostingCataloged cataloged)
    {
        var activity = Activity.Current;
        return new OutboxDocument
        {
            Id = cataloged.Id,
            TenantId = cataloged.TenantId.Value,
            Type = PostingCatalogedType,
            Payload = JsonSerializer.Serialize(PostingCatalogedMessage.From(cataloged), JsonOptions),
            OccurredAt = cataloged.OccurredAt.UtcDateTime,
            TraceParent = activity?.IdFormat == ActivityIdFormat.W3C ? activity.Id : null,
            TraceState = activity?.TraceStateString,
        };
    }
}

/// <summary>
/// The body of <c>PostingCataloged</c>: the posting's whole snapshot.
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
    IReadOnlyList<string> Terms)
{
    internal static PostingCatalogedMessage From(PostingCataloged cataloged)
    {
        var posting = cataloged.Posting;
        return new(
            cataloged.Id,
            cataloged.TenantId.Value,
            cataloged.OccurredAt,
            cataloged.PostingId,
            cataloged.PostingVersion,
            cataloged.Link,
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
            posting.Terms);
    }
}
