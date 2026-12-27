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

    public const string TaxonomyChangedType = "TaxonomyChanged";

    /// <summary>
    /// Routing keys are <c>&lt;producer&gt;.&lt;event&gt;</c>.
    /// </summary>
    public const string PostingCatalogedRoutingKey = "catalog.posting-cataloged";

    public const string PostingRecatalogedRoutingKey = "catalog.posting-recataloged";

    public const string TaxonomyChangedRoutingKey = "catalog.taxonomy-changed";

    public static JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    public static string RoutingKeyFor(string type) => type switch
    {
        PostingCatalogedType => PostingCatalogedRoutingKey,
        PostingRecatalogedType => PostingRecatalogedRoutingKey,
        TaxonomyChangedType => TaxonomyChangedRoutingKey,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Catalog publishes no such event."),
    };

    internal static OutboxDocument ToOutboxDocument(PostingCataloged cataloged) =>
        ToOutboxDocument(PostingCatalogedType, cataloged.TenantId.Value, cataloged.OccurredAt, PostingCatalogedMessage.From(cataloged));

    internal static OutboxDocument ToOutboxDocument(PostingRecataloged recataloged) =>
        ToOutboxDocument(PostingRecatalogedType, recataloged.TenantId.Value, recataloged.OccurredAt, PostingCatalogedMessage.From(recataloged));

    internal static OutboxDocument ToOutboxDocument(Domain.Taxonomy.TaxonomyChanged changed) =>
        ToOutboxDocument(TaxonomyChangedType, changed.Id, changed.TenantId.Value, changed.OccurredAt, TaxonomyChangedMessage.From(changed));

    private static OutboxDocument ToOutboxDocument(string type, Guid tenantId, DateTimeOffset occurredAt, PostingCatalogedMessage message) =>
        ToOutboxDocument(type, message.Id, tenantId, occurredAt, message);

    private static OutboxDocument ToOutboxDocument<T>(string type, Guid id, Guid tenantId, DateTimeOffset occurredAt, T message)
    {
        var activity = Activity.Current;
        return new OutboxDocument
        {
            Id = id,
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
/// The body of <c>TaxonomyChanged</c>: the Term as it now stands, and, for a Term merged into
/// another, the Term it became part of.
/// </summary>
public sealed record TaxonomyChangedMessage(
    Guid Id,
    Guid TenantId,
    DateTimeOffset OccurredAt,
    string TermId,
    int TermVersion,
    string Name,
    string Category,
    Domain.Taxonomy.Coverage Coverage,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? MergedIntoTermId)
{
    internal static TaxonomyChangedMessage From(Domain.Taxonomy.TaxonomyChanged changed) => new(
        changed.Id, changed.TenantId.Value, changed.OccurredAt, changed.TermId, changed.TermVersion, changed.Name, changed.Category, changed.Coverage, changed.MergedIntoTermId);
}

/// <summary>
/// A posting's term that the Taxonomy knows: the Term's id and canonical name, and how much the
/// posting asks for it.
/// </summary>
public sealed record ClassifiedTermMessage(string TermId, string Name, Domain.Taxonomy.RequirementLevel RequirementLevel);

/// <summary>
/// The body of <c>PostingCataloged</c> and of <c>PostingRecataloged</c>: the posting's whole
/// snapshot; <c>PostingRecataloged</c> adds the posting's aliases. <c>Channel</c> and
/// <c>Terms</c> hold canonical names once the Taxonomy knows them and the names as received while
/// they are pending; <c>ClassifiedTerms</c> holds only the known Terms, with their ids and levels.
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
    string? ChannelId,
    IReadOnlyList<ClassifiedTermMessage> ClassifiedTerms,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Aliases = null)
{
    internal static PostingCatalogedMessage From(PostingCataloged cataloged) =>
        From(cataloged.Id, cataloged.TenantId, cataloged.OccurredAt, cataloged.PostingId, cataloged.PostingVersion, cataloged.Link, cataloged.Posting, cataloged.Classification, aliases: null);

    internal static PostingCatalogedMessage From(PostingRecataloged recataloged) =>
        From(recataloged.Id, recataloged.TenantId, recataloged.OccurredAt, recataloged.PostingId, recataloged.PostingVersion, recataloged.Link, recataloged.Posting, recataloged.Classification, recataloged.Aliases);

    private static PostingCatalogedMessage From(
        Guid id,
        Domain.Tenancy.TenantId tenantId,
        DateTimeOffset occurredAt,
        string postingId,
        int postingVersion,
        Uri link,
        JobPostingDetails posting,
        PostingClassification classification,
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
            classification.ChannelName,
            posting.Origin,
            posting.FitScore,
            posting.FitReason,
            posting.PublishedAt,
            classification.TermNames,
            classification.ChannelId,
            [.. classification.Terms
                .Where(term => !term.IsPending)
                .Select(term => new ClassifiedTermMessage(term.TermId!, term.Name, term.Level))
                .DistinctBy(term => term.TermId, StringComparer.Ordinal)],
            aliases);
    }
}
