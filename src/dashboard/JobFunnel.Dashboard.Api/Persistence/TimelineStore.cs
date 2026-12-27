using JobFunnel.Dashboard.Domain.Timelines;
using MongoDB.Driver;

namespace JobFunnel.Dashboard.Api.Persistence;

/// <summary>
/// Applies an event to the document it concerns: read, apply the rule, and write back only if the
/// document is still the one read. Two consumers racing on one Timeline, or a write between the
/// read and the write, make the loser read again.
/// </summary>
public sealed class TimelineStore(DashboardDatabase database)
{
    private const int Attempts = 5;

    /// <summary>
    /// Whether the Timeline changed.
    /// </summary>
    public async Task<bool> ApplyAsync(Guid tenantId, string postingId, Func<Timeline, Timeline> apply, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(apply);
        var id = DashboardDatabase.KeyOf(tenantId, postingId);
        for (var attempt = 1; ; attempt++)
        {
            var stored = await database.Timelines.Find(t => t.Id == id).FirstOrDefaultAsync(cancellationToken);
            var before = stored?.ToTimeline() ?? Timeline.Start(tenantId, postingId);
            var after = apply(before);
            if (ReferenceEquals(after, before))
            {
                return false;
            }

            try
            {
                if (stored is null)
                {
                    await database.Timelines.InsertOneAsync(TimelineDocument.From(after), cancellationToken: cancellationToken);
                    return true;
                }

                var replaced = await database.Timelines.ReplaceOneAsync(
                    t => t.Id == id && t.OpportunityVersion == stored.OpportunityVersion && t.PostingVersion == stored.PostingVersion,
                    TimelineDocument.From(after),
                    cancellationToken: cancellationToken);
                if (replaced.ModifiedCount == 1)
                {
                    return true;
                }
            }
            catch (MongoWriteException exception) when (exception.WriteError.Category == ServerErrorCategory.DuplicateKey && attempt < Attempts)
            {
                // Inserted meanwhile: read it and apply again.
            }

            if (attempt >= Attempts)
            {
                throw new InvalidOperationException($"Timeline {id} kept changing while an event was applied.");
            }
        }
    }

    /// <summary>
    /// Whether the Term's Coverage changed.
    /// </summary>
    public async Task<bool> ApplyAsync(TermCoverage changed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(changed);
        var id = DashboardDatabase.KeyOf(changed.TenantId, changed.TermId);
        var document = new TermCoverageDocument
        {
            Id = id,
            TenantId = changed.TenantId,
            TermId = changed.TermId,
            Name = changed.Name,
            Category = changed.Category,
            Coverage = changed.Coverage,
            TermVersion = changed.TermVersion,
            Removed = changed.Removed,
        };
        try
        {
            // Replaced only by a newer version; absent, it is inserted.
            var result = await database.TermCoverage.ReplaceOneAsync(
                t => t.Id == id && t.TermVersion < changed.TermVersion,
                document,
                new ReplaceOptions { IsUpsert = true },
                cancellationToken);
            return result.ModifiedCount == 1 || result.UpsertedId is not null;
        }
        catch (MongoWriteException exception) when (exception.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            // A version as new or newer is already there.
            return false;
        }
    }

    /// <summary>
    /// Every Timeline of the tenant, and the Coverage of its Terms, for the metrics.
    /// </summary>
    public async Task<(IReadOnlyList<Timeline> Timelines, IReadOnlyList<TermCoverage> Coverage)> ReadTenantAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var timelines = await database.Timelines.Find(t => t.TenantId == tenantId).ToListAsync(cancellationToken);
        var coverage = await database.TermCoverage.Find(t => t.TenantId == tenantId).ToListAsync(cancellationToken);
        return (
            [.. timelines.Select(t => t.ToTimeline())],
            [.. coverage.Select(t => new TermCoverage(t.TenantId, t.TermId, t.Name, t.Category, t.Coverage, t.TermVersion, t.Removed))]);
    }
}
