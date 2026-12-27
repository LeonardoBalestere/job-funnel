using JobFunnel.Catalog.Domain.Postings;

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
}
