using JobFunnel.Funnel.Domain.Opportunities;

namespace JobFunnel.Funnel.Application.Opportunities;

/// <summary>
/// The write side of the funnel: whole Opportunities, loaded and saved. Sees only the current
/// tenant's opportunities.
/// </summary>
public interface IOpportunityRepository
{
    /// <summary>
    /// The tenant's Opportunity <paramref name="id"/>, with its Transitions; null when it has no such Opportunity.
    /// </summary>
    Task<Opportunity?> FindAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>
    /// The id of the tenant's Opportunity for the Job Posting <paramref name="postingId"/>, if it has one.
    /// </summary>
    Task<Guid?> FindIdByPostingAsync(string postingId, CancellationToken cancellationToken);

    /// <summary>
    /// The tenant's Opportunities for any of the Job Postings <paramref name="postingIds"/>, with
    /// their Transitions.
    /// </summary>
    Task<IReadOnlyList<Opportunity>> FindByPostingsAsync(IReadOnlyCollection<string> postingIds, CancellationToken cancellationToken);

    /// <summary>
    /// The tenant's Opportunities in Applied whose latest Transition is no later than
    /// <paramref name="cutoff"/>, with their Transitions.
    /// </summary>
    Task<IReadOnlyList<Opportunity>> FindAppliedWithoutTransitionSinceAsync(DateTimeOffset cutoff, CancellationToken cancellationToken);

    /// <summary>
    /// Stores a new Opportunity. False, with nothing stored, when the tenant already has one for
    /// the same Job Posting, as when another registration of the posting got there first.
    /// </summary>
    Task<bool> TryAddAsync(Opportunity opportunity, CancellationToken cancellationToken);

    /// <summary>
    /// Saves the changes made to the Opportunities this repository loaded. False, discarding them,
    /// when one of those Opportunities changed since it was loaded.
    /// </summary>
    Task<bool> TrySaveChangesAsync(CancellationToken cancellationToken);
}
