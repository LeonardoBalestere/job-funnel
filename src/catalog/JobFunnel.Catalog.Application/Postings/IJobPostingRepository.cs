using JobFunnel.Catalog.Domain.Duplicates;
using JobFunnel.Catalog.Domain.Postings;
using JobFunnel.Catalog.Domain.Tenancy;

namespace JobFunnel.Catalog.Application.Postings;

/// <summary>
/// The current tenant's Job Postings.
/// </summary>
public interface IJobPostingRepository
{
    /// <summary>
    /// Stores <paramref name="posting"/>, its <see cref="JobPosting.Cataloged"/> event and the
    /// <paramref name="duplicate"/> it makes, if any, in one transaction; false, with nothing
    /// stored, when the tenant already has a posting with its id.
    /// </summary>
    Task<bool> TryAddAsync(JobPosting posting, DuplicateCandidate? duplicate, CancellationToken cancellationToken);

    /// <summary>
    /// The tenant's posting whose own id is <paramref name="postingId"/> (not an alias); null when none.
    /// </summary>
    Task<JobPosting?> FindAsync(TenantId tenant, string postingId, CancellationToken cancellationToken);

    /// <summary>
    /// The oldest posting of <paramref name="tenant"/> with <paramref name="matchKey"/>
    /// (<see cref="JobPosting.MatchKey"/>), other than <paramref name="excludingId"/>; null when none.
    /// </summary>
    Task<JobPosting?> FindMatchAsync(TenantId tenant, string matchKey, string excludingId, CancellationToken cancellationToken);

    /// <summary>
    /// Whether <paramref name="tenant"/> has a posting whose id or one of whose aliases is
    /// <paramref name="postingId"/>.
    /// </summary>
    Task<bool> IsKnownAsync(TenantId tenant, string postingId, CancellationToken cancellationToken);

    /// <summary>
    /// The ids and aliases of every posting of <paramref name="tenant"/>, in no order.
    /// </summary>
    Task<IReadOnlyList<string>> ListKnownIdsAsync(TenantId tenant, CancellationToken cancellationToken);
}
