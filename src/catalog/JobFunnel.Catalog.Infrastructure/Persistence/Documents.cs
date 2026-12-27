using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace JobFunnel.Catalog.Infrastructure.Persistence;

/// <summary>
/// A Job Posting as stored in the <c>postings</c> collection: one document per tenant and posting id.
/// </summary>
internal sealed class JobPostingDocument
{
    [BsonId]
    public ObjectId Id { get; set; }

    [BsonGuidRepresentation(GuidRepresentation.Standard)]
    public Guid TenantId { get; set; }

    public string PostingId { get; set; } = "";

    /// <summary>
    /// The posting's other ids; absent from postings stored before aliases existed.
    /// </summary>
    public List<string> Aliases { get; set; } = [];

    public int Version { get; set; }

    public string Link { get; set; } = "";

    public string Title { get; set; } = "";

    public string Company { get; set; } = "";

    public string Location { get; set; } = "";

    [BsonRepresentation(BsonType.String)]
    public Domain.Postings.WorkMode WorkMode { get; set; }

    public string Level { get; set; } = "";

    public bool International { get; set; }

    public string SalaryText { get; set; } = "";

    public string Channel { get; set; } = "";

    [BsonRepresentation(BsonType.String)]
    public Domain.Postings.Origin Origin { get; set; }

    public int? FitScore { get; set; }

    public string? FitReason { get; set; }

    /// <summary>
    /// The date the company published it, as yyyy-MM-dd.
    /// </summary>
    public string? PublishedAt { get; set; }

    /// <summary>
    /// The posting's terms, each with its resolution; a posting stored before the Taxonomy had
    /// bare strings here, which the index creation rewrites once.
    /// </summary>
    public List<PostingTermDocument> Terms { get; set; } = [];

    /// <summary>
    /// The Channel <see cref="Channel"/> resolves to; null while it is pending or empty.
    /// </summary>
    public string? ChannelId { get; set; }

    /// <summary>
    /// The Channel's canonical name once resolved, otherwise <see cref="Channel"/> as received.
    /// </summary>
    public string? ChannelName { get; set; }

    /// <summary>
    /// <see cref="Channel"/>'s spelling key, so a pending Channel's postings are found.
    /// </summary>
    public string? ChannelKey { get; set; }

    public DateTime CatalogedAt { get; set; }

    /// <summary>
    /// The normalized company and title duplicate detection compares; absent from postings stored
    /// before detection, until the index creation fills it in.
    /// </summary>
    public string? MatchKey { get; set; }
}

/// <summary>
/// One of a posting's terms: its Spelling as received, the Spelling's key, its Requirement Level,
/// and the Term it resolves to (null while pending) with the Term's name, or the Spelling while
/// pending.
/// </summary>
[BsonSerializer(typeof(PostingTermDocumentSerializer))]
internal sealed class PostingTermDocument
{
    public string Spelling { get; set; } = "";

    public string Key { get; set; } = "";

    [BsonRepresentation(BsonType.String)]
    public Domain.Taxonomy.RequirementLevel Level { get; set; }

    public string? TermId { get; set; }

    public string Name { get; set; } = "";
}

/// <summary>
/// A Term, in the <c>terms</c> collection. Its name and Spellings are kept as written and, as
/// <see cref="Keys"/>, as their spelling keys, which are unique per tenant across all Terms.
/// </summary>
internal sealed class TermDocument
{
    [BsonId]
    public string Id { get; set; } = "";

    [BsonGuidRepresentation(GuidRepresentation.Standard)]
    public Guid TenantId { get; set; }

    public string Name { get; set; } = "";

    public string Category { get; set; } = "";

    public List<string> Spellings { get; set; } = [];

    public List<string> Keys { get; set; } = [];

    [BsonRepresentation(BsonType.String)]
    public Domain.Taxonomy.Coverage Coverage { get; set; } = Domain.Taxonomy.Coverage.Unconfirmed;

    public string Evidence { get; set; } = "";

    public DateTime UpdatedAt { get; set; }

    public int Version { get; set; }
}

/// <summary>
/// A Channel, in the <c>channels</c> collection, keyed as a Term is.
/// </summary>
internal sealed class ChannelDocument
{
    [BsonId]
    public string Id { get; set; } = "";

    [BsonGuidRepresentation(GuidRepresentation.Standard)]
    public Guid TenantId { get; set; }

    public string Name { get; set; } = "";

    public List<string> Aliases { get; set; } = [];

    public List<string> Keys { get; set; } = [];
}

/// <summary>
/// A Mapping Suggestion that holds something besides the postings carrying its raw value: the
/// search agent's proposal or the owner's decision, in the <c>mapping_suggestions</c> collection.
/// A pending raw value with neither has no document: the postings carrying it are its suggestion.
/// </summary>
internal sealed class MappingSuggestionDocument
{
    /// <summary>
    /// The tenant, kind and key, as <c>&lt;tenant&gt;/&lt;kind&gt;/&lt;key&gt;</c>.
    /// </summary>
    [BsonId]
    public string Id { get; set; } = "";

    [BsonGuidRepresentation(GuidRepresentation.Standard)]
    public Guid TenantId { get; set; }

    [BsonRepresentation(BsonType.String)]
    public Domain.Taxonomy.SuggestionKind Kind { get; set; }

    public string Key { get; set; } = "";

    public string RawValue { get; set; } = "";

    public string? SuggestedTargetId { get; set; }

    public string? SuggestedNewName { get; set; }

    public DateTime? SuggestedAt { get; set; }

    [BsonRepresentation(BsonType.String)]
    public Domain.Taxonomy.SuggestionStatus Status { get; set; }

    public DateTime? DecidedAt { get; set; }

    public static string IdOf(Guid tenantId, Domain.Taxonomy.SuggestionKind kind, string key) => $"{tenantId}/{kind}/{key}";
}

/// <summary>
/// A Duplicate Candidate, in the <c>duplicate_candidates</c> collection.
/// </summary>
internal sealed class DuplicateCandidateDocument
{
    [BsonId]
    [BsonGuidRepresentation(GuidRepresentation.Standard)]
    public Guid Id { get; set; }

    [BsonGuidRepresentation(GuidRepresentation.Standard)]
    public Guid TenantId { get; set; }

    public string ExistingPostingId { get; set; } = "";

    public string NewPostingId { get; set; } = "";

    [BsonRepresentation(BsonType.String)]
    public Domain.Duplicates.DuplicateStatus Status { get; set; }

    public DateTime DetectedAt { get; set; }

    public DateTime? DecidedAt { get; set; }
}

/// <summary>
/// One event in Catalog's outbox, the <c>outbox</c> collection, written in the same transaction as
/// the change it describes and kept after it is published: the permanent event log (ADR 0007).
/// </summary>
internal sealed class OutboxDocument
{
    /// <summary>
    /// The event's id, the message's id on the broker. Version 7, so it sorts by time.
    /// </summary>
    [BsonId]
    [BsonGuidRepresentation(GuidRepresentation.Standard)]
    public Guid Id { get; set; }

    [BsonGuidRepresentation(GuidRepresentation.Standard)]
    public Guid TenantId { get; set; }

    public string Type { get; set; } = "";

    /// <summary>
    /// The event as it is published: JSON.
    /// </summary>
    public string Payload { get; set; } = "";

    public DateTime OccurredAt { get; set; }

    public string? TraceParent { get; set; }

    public string? TraceState { get; set; }

    /// <summary>
    /// When the broker confirmed the event; null until then.
    /// </summary>
    public DateTime? PublishedAt { get; set; }

    internal JobFunnel.Messaging.OutboxEvent ToEvent() => new(
        Id, TenantId, Type, Payload, new DateTimeOffset(DateTime.SpecifyKind(OccurredAt, DateTimeKind.Utc)), TraceParent, TraceState);
}

/// <summary>
/// How many postings a tenant submitted through the search agent's tools on one UTC day, in the
/// <c>ingestion_quota</c> collection.
/// </summary>
internal sealed class IngestionQuotaDocument
{
    /// <summary>
    /// The tenant and the day, as <c>&lt;tenant&gt;/yyyy-MM-dd</c>.
    /// </summary>
    [BsonId]
    public string Id { get; set; } = "";

    public int Submitted { get; set; }

    /// <summary>
    /// When the document may go: a day after its day ends.
    /// </summary>
    public DateTime ExpiresAt { get; set; }
}
