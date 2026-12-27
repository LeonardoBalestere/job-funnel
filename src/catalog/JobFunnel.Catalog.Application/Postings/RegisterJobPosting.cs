using JobFunnel.Catalog.Application.Tenancy;
using JobFunnel.Catalog.Domain.Postings;

namespace JobFunnel.Catalog.Application.Postings;

/// <summary>
/// A Job Posting found at <paramref name="Link"/> enters the system for the current tenant.
/// </summary>
public sealed record RegisterJobPosting(Uri Link, JobPostingDetails Details);

/// <summary>
/// The posting's id, and whether the tenant already had it, in which case nothing changed.
/// </summary>
public sealed record JobPostingRegistration(string PostingId, bool AlreadyRegistered);

public sealed class RegisterJobPostingHandler(IJobPostingRepository postings, ITenantContext tenant, TimeProvider time)
{
    /// <exception cref="JobFunnel.Catalog.Domain.DomainRuleException">The posting breaks one of Catalog's rules.</exception>
    public async Task<JobPostingRegistration> HandleAsync(RegisterJobPosting command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var posting = JobPosting.Catalog(tenant.TenantId, command.Link, command.Details, time.GetUtcNow());
        var added = await postings.TryAddAsync(posting, cancellationToken);
        return new JobPostingRegistration(posting.Id, AlreadyRegistered: !added);
    }
}
