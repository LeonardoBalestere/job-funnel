using JobFunnel.Funnel.Domain.Tenancy;

namespace JobFunnel.Funnel.Domain.Opportunities;

/// <summary>
/// The owner's process regarding one Job Posting, from the moment it enters the funnel until its
/// outcome. Owns its Transitions.
/// </summary>
public sealed class Opportunity
{
    public const int MaxPostingIdLength = 64;

    private readonly List<Transition> _transitions = [];

    private Opportunity(TenantId tenantId, string postingId, PostingSnapshot snapshot, DateTimeOffset at)
    {
        Id = Guid.CreateVersion7(at);
        TenantId = tenantId;
        PostingId = postingId;
        Snapshot = snapshot;
        Status = snapshot.Origin == Origin.Manual ? OpportunityStatus.ToApply : OpportunityStatus.New;
        CreatedAt = at;
        UpdatedAt = at;
        Version = 1;
    }

    // For the persistence layer.
    private Opportunity()
    {
        PostingId = "";
        Snapshot = null!;
    }

    public Guid Id { get; private set; }

    public TenantId TenantId { get; private set; }

    public string PostingId { get; private set; }

    public OpportunityStatus Status { get; private set; }

    /// <summary>
    /// Set if and only if the Status is <see cref="OpportunityStatus.Discarded"/>.
    /// </summary>
    public DiscardReason? DiscardReason { get; private set; }

    public string Notes { get; private set; } = "";

    /// <summary>
    /// Set the first time the Opportunity reaches <see cref="OpportunityStatus.Applied"/> or a later Status.
    /// </summary>
    public DateTimeOffset? AppliedAt { get; private set; }

    public DateTimeOffset? LastFollowUpAt { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>
    /// When anything about the Opportunity last changed, its notes included. The Follow-up and
    /// No-response Periods are measured from Transitions and Follow-ups, never from this (Funnel
    /// rules 6 and 7).
    /// </summary>
    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>
    /// Incremented on every change, for concurrency control.
    /// </summary>
    public int Version { get; private set; }

    public PostingSnapshot Snapshot { get; private set; }

    public IReadOnlyList<Transition> Transitions => _transitions;

    /// <summary>
    /// A posting enters the funnel: as <see cref="OpportunityStatus.New"/> when it was found
    /// automatically, as <see cref="OpportunityStatus.ToApply"/> when it was added by hand (Funnel rule 1).
    /// </summary>
    public static Opportunity Register(TenantId tenantId, string postingId, PostingSnapshot snapshot, DateTimeOffset at)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(postingId);
        ArgumentNullException.ThrowIfNull(snapshot);
        return new Opportunity(tenantId, postingId, snapshot, at);
    }

    /// <summary>
    /// Changes the Status as the owner asks for it: discards the Opportunity when
    /// <paramref name="to"/> is <see cref="OpportunityStatus.Discarded"/>, which takes a Discard
    /// Reason, and otherwise moves it forward, which takes none (Funnel rules 2 and 5).
    /// </summary>
    public void ChangeStatus(OpportunityStatus to, DiscardReason? discardReason, DateTimeOffset at, Actor actor)
    {
        if (to == OpportunityStatus.Discarded)
        {
            Discard(discardReason ?? throw new DomainRuleException("Discarding requires a discard reason."), at, actor);
            return;
        }

        if (discardReason is not null)
        {
            throw new DomainRuleException("A discard reason is given only when discarding.");
        }

        MoveForward(to, at, actor);
    }

    /// <summary>
    /// Moves to a later Status, skipping the ones in between when reality did (Funnel rule 2).
    /// </summary>
    public void MoveForward(OpportunityStatus to, DateTimeOffset at, Actor actor)
    {
        if (!Enum.IsDefined(to))
        {
            throw new DomainRuleException($"{to} is not a status.");
        }

        if (to == OpportunityStatus.Discarded)
        {
            throw new DomainRuleException("An opportunity is discarded with a reason, not moved forward to Discarded.");
        }

        if (Status == OpportunityStatus.Discarded || to <= Status)
        {
            throw new DomainRuleException($"{to} is not later than {Status}.");
        }

        if (AppliedAt is null && to >= OpportunityStatus.Applied)
        {
            AppliedAt = at;
        }

        Record(new Transition(Status, to, discardReason: null, at, actor));
        Status = to;
    }

    /// <summary>
    /// Discards the Opportunity, which requires a Discard Reason (Funnel rule 5).
    /// </summary>
    public void Discard(DiscardReason reason, DateTimeOffset at, Actor actor)
    {
        if (!Enum.IsDefined(reason))
        {
            throw new DomainRuleException($"{reason} is not a discard reason.");
        }

        if (Status == OpportunityStatus.Discarded)
        {
            throw new DomainRuleException("The opportunity is already discarded.");
        }

        Record(new Transition(Status, OpportunityStatus.Discarded, reason, at, actor));
        Status = OpportunityStatus.Discarded;
        DiscardReason = reason;
    }

    /// <summary>
    /// Replaces the owner's notes with <paramref name="notes"/>; an empty text clears them. Editing
    /// notes is not a Transition, so it does not restart the Follow-up Period (Funnel rule 6).
    /// </summary>
    public void ReplaceNotes(string notes, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(notes);
        Notes = notes;
        MarkChanged(at);
    }

    private void Record(Transition transition)
    {
        _transitions.Add(transition);
        MarkChanged(transition.OccurredAt);
    }

    private void MarkChanged(DateTimeOffset at)
    {
        UpdatedAt = at;
        Version++;
    }
}
