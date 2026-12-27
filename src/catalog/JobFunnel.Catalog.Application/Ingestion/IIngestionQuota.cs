using JobFunnel.Catalog.Domain.Tenancy;

namespace JobFunnel.Catalog.Application.Ingestion;

/// <summary>
/// How many postings a tenant may still submit through the search agent's tools today (ADR 0004).
/// </summary>
public interface IIngestionQuota
{
    /// <summary>
    /// Counts <paramref name="postings"/> against <paramref name="tenant"/>'s quota of
    /// <paramref name="limit"/> for the UTC day of <paramref name="at"/>; false, with nothing
    /// counted, when they do not fit in what is left of it.
    /// </summary>
    Task<bool> TryReserveAsync(TenantId tenant, int postings, int limit, DateTimeOffset at, CancellationToken cancellationToken);
}
