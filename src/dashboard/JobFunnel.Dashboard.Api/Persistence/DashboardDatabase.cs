using JobFunnel.Dashboard.Domain.Timelines;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace JobFunnel.Dashboard.Api.Persistence;

/// <summary>
/// Dashboard's own MongoDB database (ADR 0006): one Timeline per Opportunity and one Term Coverage
/// per Term, each keyed by its tenant and the id the other services give it.
/// </summary>
public sealed class DashboardDatabase
{
    public const string DatabaseName = "dashboard";

    public DashboardDatabase(IMongoClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        Client = client;
        var database = client.GetDatabase(DatabaseName);
        Timelines = database.GetCollection<TimelineDocument>("timelines");
        TermCoverage = database.GetCollection<TermCoverageDocument>("term_coverage");
    }

    public IMongoClient Client { get; }

    internal IMongoCollection<TimelineDocument> Timelines { get; }

    internal IMongoCollection<TermCoverageDocument> TermCoverage { get; }

    /// <summary>
    /// Creates the indexes the metrics read by; a no-op when they exist. Run as the process starts.
    /// </summary>
    public async Task EnsureIndexesAsync(CancellationToken cancellationToken)
    {
        await Timelines.Indexes.CreateOneAsync(
            new CreateIndexModel<TimelineDocument>(
                Builders<TimelineDocument>.IndexKeys.Ascending(t => t.TenantId).Ascending(t => t.FoundAt),
                new CreateIndexOptions { Name = "tenant_found" }),
            cancellationToken: cancellationToken);
        await TermCoverage.Indexes.CreateOneAsync(
            new CreateIndexModel<TermCoverageDocument>(
                Builders<TermCoverageDocument>.IndexKeys.Ascending(t => t.TenantId),
                new CreateIndexOptions { Name = "tenant" }),
            cancellationToken: cancellationToken);
    }

    internal static string KeyOf(Guid tenantId, string id) => $"{tenantId}/{id}";
}

/// <summary>
/// A <see cref="Timeline"/>, in the <c>timelines</c> collection.
/// </summary>
internal sealed class TimelineDocument
{
    /// <summary>
    /// <c>&lt;tenant&gt;/&lt;posting id&gt;</c>.
    /// </summary>
    [BsonId]
    public string Id { get; set; } = "";

    [BsonGuidRepresentation(GuidRepresentation.Standard)]
    public Guid TenantId { get; set; }

    public string PostingId { get; set; } = "";

    [BsonGuidRepresentation(GuidRepresentation.Standard)]
    public Guid? OpportunityId { get; set; }

    public string Channel { get; set; } = "";

    public string Origin { get; set; } = "";

    public string Level { get; set; } = "";

    public bool International { get; set; }

    public int? FitScore { get; set; }

    public DateTime? FoundAt { get; set; }

    public DateTime? AppliedAt { get; set; }

    [BsonRepresentation(BsonType.String)]
    public Status? CurrentStatus { get; set; }

    public string? DiscardReason { get; set; }

    public DateTime? DiscardedAt { get; set; }

    public List<StageDocument> StagesReached { get; set; } = [];

    public List<TermDocument> Terms { get; set; } = [];

    public int OpportunityVersion { get; set; }

    public int PostingVersion { get; set; }

    internal static TimelineDocument From(Timeline timeline) => new()
    {
        Id = DashboardDatabase.KeyOf(timeline.TenantId, timeline.PostingId),
        TenantId = timeline.TenantId,
        PostingId = timeline.PostingId,
        OpportunityId = timeline.OpportunityId,
        Channel = timeline.Channel,
        Origin = timeline.Origin,
        Level = timeline.Level,
        International = timeline.International,
        FitScore = timeline.FitScore,
        FoundAt = timeline.FoundAt?.UtcDateTime,
        AppliedAt = timeline.AppliedAt?.UtcDateTime,
        CurrentStatus = timeline.CurrentStatus,
        DiscardReason = timeline.DiscardReason,
        DiscardedAt = timeline.DiscardedAt?.UtcDateTime,
        StagesReached = [.. timeline.StagesReached.Select(s => new StageDocument { Status = s.Status, At = s.At.UtcDateTime })],
        Terms = [.. timeline.Terms.Select(t => new TermDocument { TermId = t.TermId, RequirementLevel = t.RequirementLevel })],
        OpportunityVersion = timeline.OpportunityVersion,
        PostingVersion = timeline.PostingVersion,
    };

    internal Timeline ToTimeline() => new()
    {
        TenantId = TenantId,
        PostingId = PostingId,
        OpportunityId = OpportunityId,
        Channel = Channel,
        Origin = Origin,
        Level = Level,
        International = International,
        FitScore = FitScore,
        FoundAt = Utc(FoundAt),
        AppliedAt = Utc(AppliedAt),
        CurrentStatus = CurrentStatus,
        DiscardReason = DiscardReason,
        DiscardedAt = Utc(DiscardedAt),
        StagesReached = [.. StagesReached.Select(s => new StageReached(s.Status, Utc(s.At)!.Value))],
        Terms = [.. Terms.Select(t => new TimelineTerm(t.TermId, t.RequirementLevel))],
        OpportunityVersion = OpportunityVersion,
        PostingVersion = PostingVersion,
    };

    private static DateTimeOffset? Utc(DateTime? value) =>
        value is { } at ? new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc)) : null;
}

internal sealed class StageDocument
{
    [BsonRepresentation(BsonType.String)]
    public Status Status { get; set; }

    public DateTime At { get; set; }
}

internal sealed class TermDocument
{
    public string TermId { get; set; } = "";

    public string RequirementLevel { get; set; } = "";
}

/// <summary>
/// A <see cref="TermCoverage"/>, in the <c>term_coverage</c> collection.
/// </summary>
internal sealed class TermCoverageDocument
{
    [BsonId]
    public string Id { get; set; } = "";

    [BsonGuidRepresentation(GuidRepresentation.Standard)]
    public Guid TenantId { get; set; }

    public string TermId { get; set; } = "";

    public string Name { get; set; } = "";

    public string Category { get; set; } = "";

    public string Coverage { get; set; } = "";

    public int TermVersion { get; set; }

    public bool Removed { get; set; }
}
