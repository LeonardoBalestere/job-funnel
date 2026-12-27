using JobFunnel.Funnel.Domain.Opportunities;

namespace JobFunnel.Funnel.Application.Opportunities;

/// <summary>
/// Catalog announced a new version of the Job Posting <paramref name="PostingId"/>, which
/// <paramref name="Aliases"/> also name, as after a duplicate merge (<c>PostingRecataloged</c>).
/// </summary>
public sealed record RecatalogPosting(string PostingId, IReadOnlyList<string> Aliases, PostingSnapshot Posting);

public enum RecatalogOutcome
{
    /// <summary>
    /// The funnel has no Opportunity for the posting or its aliases; nothing changed.
    /// </summary>
    NoOpportunity,

    /// <summary>
    /// One Opportunity tracks the posting, with its snapshot current.
    /// </summary>
    Updated,

    /// <summary>
    /// Several Opportunities tracked the merged postings: the one further along kept the posting,
    /// and the others were discarded as Duplicate.
    /// </summary>
    Merged,
}

/// <summary>
/// Applies <c>PostingRecataloged</c> to the current tenant's funnel. The Opportunity that survives
/// (Funnel rule 9) tracks the surviving posting and takes the snapshot if it is newer (rule 8);
/// any other Opportunity of the merged postings is discarded with reason Duplicate by the system.
/// </summary>
/// <remarks>
/// An Opportunity's posting id is unique in its tenant, so when the survivor was tracking an
/// alias, it swaps ids with the Opportunity that held the surviving posting's id, through a
/// placeholder, in three saves inside the caller's transaction.
/// </remarks>
public sealed class RecatalogPostingHandler(IOpportunityRepository opportunities, TimeProvider time)
{
    public async Task<RecatalogOutcome> HandleAsync(RecatalogPosting command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var ids = command.Aliases.Prepend(command.PostingId).Distinct(StringComparer.Ordinal).ToList();
        var tracking = await opportunities.FindByPostingsAsync(ids, cancellationToken);
        if (tracking.Count == 0)
        {
            return RecatalogOutcome.NoOpportunity;
        }

        var at = time.GetUtcNow();
        var survivor = Opportunity.FurthestAlong(tracking);
        var duplicates = tracking.Where(o => o != survivor).ToList();
        foreach (var duplicate in duplicates.Where(o => o.Status != OpportunityStatus.Discarded))
        {
            duplicate.Discard(DiscardReason.Duplicate, at, Actor.System);
        }

        survivor.UpdateSnapshot(command.Posting, at);
        if (survivor.PostingId != command.PostingId)
        {
            var aliasId = survivor.PostingId;
            if (duplicates.SingleOrDefault(o => o.PostingId == command.PostingId) is { } holder)
            {
                holder.ReassignPosting($"~{Guid.CreateVersion7(at):N}", at);
                await SaveAsync(cancellationToken);
                survivor.ReassignPosting(command.PostingId, at);
                await SaveAsync(cancellationToken);
                holder.ReassignPosting(aliasId, at);
            }
            else
            {
                survivor.ReassignPosting(command.PostingId, at);
            }
        }

        await SaveAsync(cancellationToken);
        return duplicates.Count == 0 ? RecatalogOutcome.Updated : RecatalogOutcome.Merged;
    }

    // The owner changed one of the Opportunities meanwhile: the event is tried again from the start.
    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        if (!await opportunities.TrySaveChangesAsync(cancellationToken))
        {
            throw new InvalidOperationException("An opportunity changed while the recataloged posting was applied; retrying.");
        }
    }
}
