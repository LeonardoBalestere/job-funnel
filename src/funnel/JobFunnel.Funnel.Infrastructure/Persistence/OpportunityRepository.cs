using JobFunnel.Funnel.Application.Opportunities;
using JobFunnel.Funnel.Domain.Opportunities;
using JobFunnel.Funnel.Infrastructure.Persistence.Configurations;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace JobFunnel.Funnel.Infrastructure.Persistence;

/// <summary>
/// Opportunities through EF Core, on a connection bound to the current tenant, so row-level
/// security confines every read and write to that tenant.
/// </summary>
internal sealed class OpportunityRepository(FunnelDbContext db) : IOpportunityRepository
{
    // Transitions load in the order they occurred, as the history lists them, since a Correction
    // walks back from the latest one and a reopening returns to where the discard came from.
    public Task<Opportunity?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        db.Opportunities
            .Include(o => o.Transitions.OrderBy(t => t.OccurredAt).ThenBy(t => t.Id))
            .SingleOrDefaultAsync(o => o.Id == id, cancellationToken);

    public async Task<Guid?> FindIdByPostingAsync(string postingId, CancellationToken cancellationToken) =>
        await db.Opportunities
            .Where(o => o.PostingId == postingId)
            .Select(o => (Guid?)o.Id)
            .SingleOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<Opportunity>> FindByPostingsAsync(IReadOnlyCollection<string> postingIds, CancellationToken cancellationToken) =>
        await db.Opportunities
            .Include(o => o.Transitions.OrderBy(t => t.OccurredAt).ThenBy(t => t.Id))
            .Where(o => postingIds.Contains(o.PostingId))
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Opportunity>> FindAppliedWithoutTransitionSinceAsync(DateTimeOffset cutoff, CancellationToken cancellationToken) =>
        await db.Opportunities
            .Include(o => o.Transitions.OrderBy(t => t.OccurredAt).ThenBy(t => t.Id))
            .Where(o => o.Status == OpportunityStatus.Applied && o.Transitions.Max(t => t.OccurredAt) <= cutoff)
            .ToListAsync(cancellationToken);

    public async Task<bool> TryAddAsync(Opportunity opportunity, CancellationToken cancellationToken)
    {
        db.Opportunities.Add(opportunity);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException exception) when (IsSecondOpportunityForPosting(exception))
        {
            db.Entry(opportunity).State = EntityState.Detached;
            return false;
        }
    }

    // The Version concurrency token makes a write to an Opportunity that changed since it was
    // loaded affect no row, which EF Core reports as a concurrency conflict.
    public async Task<bool> TrySaveChangesAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }

    // SQL Server's 2601 is a duplicate key in a unique index; the index name tells which one.
    private static bool IsSecondOpportunityForPosting(DbUpdateException exception) =>
        exception.InnerException is SqlException { Number: 2601 } duplicate
        && duplicate.Message.Contains(OpportunityConfiguration.PostingIndexName, StringComparison.Ordinal);
}
