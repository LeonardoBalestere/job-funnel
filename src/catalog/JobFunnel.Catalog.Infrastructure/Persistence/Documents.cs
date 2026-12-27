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

    public List<string> Terms { get; set; } = [];

    public DateTime CatalogedAt { get; set; }

    /// <summary>
    /// The normalized company and title duplicate detection compares; absent from postings stored
    /// before detection, until the index creation fills it in.
    /// </summary>
    public string? MatchKey { get; set; }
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
