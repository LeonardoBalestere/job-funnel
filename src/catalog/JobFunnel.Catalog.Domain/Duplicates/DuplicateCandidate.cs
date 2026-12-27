using JobFunnel.Catalog.Domain.Postings;
using JobFunnel.Catalog.Domain.Tenancy;

namespace JobFunnel.Catalog.Domain.Duplicates;

/// <summary>
/// A pair of Job Postings with equivalent company and title but different links, awaiting the
/// owner's decision on whether they are the same posting (Catalog rule 3). Nothing is merged on its own.
/// </summary>
public sealed class DuplicateCandidate
{
    private DuplicateCandidate(Guid id, TenantId tenantId, string existingPostingId, string newPostingId, DuplicateStatus status, DateTimeOffset detectedAt, DateTimeOffset? decidedAt)
    {
        Id = id;
        TenantId = tenantId;
        ExistingPostingId = existingPostingId;
        NewPostingId = newPostingId;
        Status = status;
        DetectedAt = detectedAt;
        DecidedAt = decidedAt;
    }

    public Guid Id { get; }

    public TenantId TenantId { get; }

    /// <summary>
    /// The posting Catalog had: on a merge it survives, and the new one becomes its Alias.
    /// </summary>
    public string ExistingPostingId { get; }

    /// <summary>
    /// The posting whose arrival made the pair.
    /// </summary>
    public string NewPostingId { get; }

    public DuplicateStatus Status { get; private set; }

    public DateTimeOffset DetectedAt { get; }

    public DateTimeOffset? DecidedAt { get; private set; }

    /// <summary>
    /// The pair <paramref name="newcomer"/> makes with <paramref name="existing"/>, when they match
    /// (<see cref="PostingMatch"/>) under different ids; null otherwise.
    /// </summary>
    public static DuplicateCandidate? Detect(JobPosting existing, JobPosting newcomer, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(newcomer);
        if (existing.TenantId != newcomer.TenantId || existing.Id == newcomer.Id || existing.Aliases.Contains(newcomer.Id) || existing.MatchKey != newcomer.MatchKey)
        {
            return null;
        }

        return new DuplicateCandidate(Guid.CreateVersion7(at), existing.TenantId, existing.Id, newcomer.Id, DuplicateStatus.Pending, at, decidedAt: null);
    }

    /// <summary>
    /// For the persistence layer.
    /// </summary>
    public static DuplicateCandidate Restore(Guid id, TenantId tenantId, string existingPostingId, string newPostingId, DuplicateStatus status, DateTimeOffset detectedAt, DateTimeOffset? decidedAt) =>
        new(id, tenantId, existingPostingId, newPostingId, status, detectedAt, decidedAt);

    /// <summary>
    /// The owner decides the two are the same posting.
    /// </summary>
    /// <exception cref="DomainRuleException">The candidate was already decided.</exception>
    public void Merge(DateTimeOffset at) => Decide(DuplicateStatus.Merged, at);

    /// <summary>
    /// The owner decides the two are different postings: the candidate closes and does not come back.
    /// </summary>
    /// <exception cref="DomainRuleException">The candidate was already decided.</exception>
    public void MarkDistinct(DateTimeOffset at) => Decide(DuplicateStatus.Distinct, at);

    private void Decide(DuplicateStatus decision, DateTimeOffset at)
    {
        if (Status != DuplicateStatus.Pending)
        {
            throw new DomainRuleException($"The duplicate candidate was already decided: {Status}.");
        }

        Status = decision;
        DecidedAt = at;
    }
}

public enum DuplicateStatus
{
    Pending,
    Merged,
    Distinct,
}
