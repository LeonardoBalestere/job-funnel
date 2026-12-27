using JobFunnel.Catalog.Application.Tenancy;
using JobFunnel.Catalog.Domain;
using JobFunnel.Catalog.Domain.Duplicates;
using JobFunnel.Catalog.Domain.Postings;
using JobFunnel.Catalog.Domain.Tenancy;

namespace JobFunnel.Catalog.Application.Duplicates;

/// <summary>
/// The current tenant's Duplicate Candidates.
/// </summary>
public interface IDuplicateCandidateRepository
{
    /// <summary>
    /// The pending candidates of <paramref name="tenant"/> whose two postings both exist, newest first.
    /// </summary>
    Task<IReadOnlyList<PendingDuplicate>> ListPendingAsync(TenantId tenant, CancellationToken cancellationToken);

    Task<DuplicateCandidate?> FindAsync(TenantId tenant, Guid id, CancellationToken cancellationToken);

    /// <summary>
    /// Stores a decided <paramref name="candidate"/>; false when it was decided meanwhile.
    /// </summary>
    Task<bool> TrySaveDecisionAsync(DuplicateCandidate candidate, CancellationToken cancellationToken);

    /// <summary>
    /// In one transaction: stores the merged <paramref name="candidate"/> and the
    /// <paramref name="survivor"/> with its new aliases and version, removes the posting
    /// <paramref name="aliasId"/>, points the other pending candidates of that posting at the
    /// survivor, and puts <paramref name="recataloged"/> in the outbox. False, with nothing
    /// changed, when the candidate or either posting changed meanwhile.
    /// </summary>
    Task<bool> TryMergeAsync(DuplicateCandidate candidate, JobPosting survivor, string aliasId, PostingRecataloged recataloged, CancellationToken cancellationToken);
}

/// <summary>
/// A pending candidate with both of its postings, as the owner reviews it.
/// </summary>
public sealed record PendingDuplicate(DuplicateCandidate Candidate, JobPosting Existing, JobPosting New);

public enum DuplicateDecision
{
    /// <summary>
    /// The same posting: the existing one survives and the new one becomes its Alias.
    /// </summary>
    Merge,

    /// <summary>
    /// Different postings: the candidate closes.
    /// </summary>
    Distinct,
}

public sealed record DecideDuplicateCandidate(Guid CandidateId, DuplicateDecision Decision);

public enum DecisionOutcome
{
    Merged,
    MarkedDistinct,
    NotFound,

    /// <summary>
    /// Decided before, or one of its postings was merged into another meanwhile; nothing changed.
    /// </summary>
    AlreadyDecided,
}

/// <summary>
/// The decision's outcome; on a merge, the surviving posting and the one that became its Alias.
/// </summary>
public sealed record DuplicateDecisionResult(DecisionOutcome Outcome, string? SurvivorPostingId = null, string? AliasPostingId = null);

public sealed class ListDuplicateCandidatesHandler(IDuplicateCandidateRepository candidates, ITenantContext tenant)
{
    public Task<IReadOnlyList<PendingDuplicate>> HandleAsync(CancellationToken cancellationToken) =>
        candidates.ListPendingAsync(tenant.TenantId, cancellationToken);
}

/// <summary>
/// The owner decides a Duplicate Candidate (Catalog rule 4). On a merge the existing posting
/// survives, the new one becomes its Alias, and Catalog announces <c>PostingRecataloged</c>, from
/// which Funnel keeps one Opportunity (Funnel rules 8 and 9).
/// </summary>
public sealed class DecideDuplicateCandidateHandler(
    IDuplicateCandidateRepository candidates,
    Postings.IJobPostingRepository postings,
    ITenantContext tenant,
    TimeProvider time)
{
    public async Task<DuplicateDecisionResult> HandleAsync(DecideDuplicateCandidate command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var candidate = await candidates.FindAsync(tenant.TenantId, command.CandidateId, cancellationToken);
        if (candidate is null)
        {
            return new DuplicateDecisionResult(DecisionOutcome.NotFound);
        }

        if (candidate.Status != DuplicateStatus.Pending)
        {
            return new DuplicateDecisionResult(DecisionOutcome.AlreadyDecided);
        }

        var at = time.GetUtcNow();
        if (command.Decision == DuplicateDecision.Distinct)
        {
            candidate.MarkDistinct(at);
            return await candidates.TrySaveDecisionAsync(candidate, cancellationToken)
                ? new DuplicateDecisionResult(DecisionOutcome.MarkedDistinct)
                : new DuplicateDecisionResult(DecisionOutcome.AlreadyDecided);
        }

        var survivor = await postings.FindAsync(tenant.TenantId, candidate.ExistingPostingId, cancellationToken);
        var duplicate = await postings.FindAsync(tenant.TenantId, candidate.NewPostingId, cancellationToken);
        if (survivor is null || duplicate is null)
        {
            return new DuplicateDecisionResult(DecisionOutcome.AlreadyDecided);
        }

        PostingRecataloged recataloged;
        try
        {
            candidate.Merge(at);
            recataloged = survivor.Absorb(duplicate, at);
        }
        catch (DomainRuleException)
        {
            return new DuplicateDecisionResult(DecisionOutcome.AlreadyDecided);
        }

        return await candidates.TryMergeAsync(candidate, survivor, duplicate.Id, recataloged, cancellationToken)
            ? new DuplicateDecisionResult(DecisionOutcome.Merged, survivor.Id, duplicate.Id)
            : new DuplicateDecisionResult(DecisionOutcome.AlreadyDecided);
    }
}
