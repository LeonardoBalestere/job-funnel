using JobFunnel.Catalog.Application.Tenancy;
using JobFunnel.Catalog.Domain.Duplicates;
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
        // An id that is another posting's alias is that posting: submitting it changes nothing.
        if (await postings.IsKnownAsync(tenant.TenantId, posting.Id, cancellationToken))
        {
            return new JobPostingRegistration(posting.Id, AlreadyRegistered: true);
        }

        // A posting that looks like one the tenant has, under another link, waits for the owner's
        // decision as a Duplicate Candidate (Catalog rule 3); it is cataloged all the same.
        var match = await postings.FindMatchAsync(tenant.TenantId, posting.MatchKey, posting.Id, cancellationToken);
        var duplicate = match is null ? null : DuplicateCandidate.Detect(match, posting, posting.CatalogedAt);
        var added = await postings.TryAddAsync(posting, duplicate, cancellationToken);
        return new JobPostingRegistration(posting.Id, AlreadyRegistered: !added);
    }
}
