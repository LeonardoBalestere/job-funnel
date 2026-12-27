using JobFunnel.Catalog.Domain.Postings;
using JobFunnel.Catalog.Domain.Tenancy;

namespace JobFunnel.Catalog.Application.Postings;

/// <summary>
/// The current tenant's Job Postings.
/// </summary>
public interface IJobPostingRepository
{
    /// <summary>
    /// Stores <paramref name="posting"/> and its <see cref="JobPosting.Cataloged"/> event, in one
    /// transaction; false, with nothing stored, when the tenant already has a posting with its id.
    /// </summary>
    Task<bool> TryAddAsync(JobPosting posting, CancellationToken cancellationToken);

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
