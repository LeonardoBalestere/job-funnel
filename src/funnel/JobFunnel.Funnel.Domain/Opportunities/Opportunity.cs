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
    private readonly List<OpportunityStatusChanged> _statusChanges = [];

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
    /// The status changes made since the Opportunity was loaded or since they were last taken,
    /// in the order they happened; saving the Opportunity takes them, to publish them.
    /// </summary>
    public IReadOnlyList<OpportunityStatusChanged> StatusChanges => _statusChanges;

    /// <summary>
    /// Returns <see cref="StatusChanges"/> and forgets them, once they are on their way.
    /// </summary>
    public IReadOnlyList<OpportunityStatusChanged> TakeStatusChanges()
    {
        var taken = _statusChanges.ToList();
        _statusChanges.Clear();
        return taken;
    }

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
    /// Changes the Status as the owner asks for it, in one gesture: discards the Opportunity when
    /// <paramref name="to"/> is <see cref="OpportunityStatus.Discarded"/>, which takes a Discard
    /// Reason (Funnel rule 5); otherwise, with no reason, reopens a discarded Opportunity (rule 4),
    /// moves it forward (rule 2) or corrects it back to an earlier Status (rule 3).
    /// </summary>
    public void ChangeStatus(OpportunityStatus to, DiscardReason? discardReason, DateTimeOffset at, Actor actor)
    {
        if (!Enum.IsDefined(to))
        {
            throw new DomainRuleException($"{to} is not a status.");
        }

        if (to == OpportunityStatus.Discarded)
        {
            Discard(discardReason ?? throw new DomainRuleException("Discarding requires a discard reason."), at, actor);
            return;
        }

        if (discardReason is not null)
        {
            throw new DomainRuleException("A discard reason is given only when discarding.");
        }

        if (Status == OpportunityStatus.Discarded)
        {
            if (to != StatusBeforeDiscard)
            {
                throw new DomainRuleException($"A discarded opportunity is reopened to {StatusBeforeDiscard}, the status it had before.");
            }

            Reopen(at, actor);
        }
        else if (to < Status)
        {
            Correct(to, at, actor);
        }
        else
        {
            MoveForward(to, at, actor);
        }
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
    /// Moves back to an earlier Status to fix a wrong click: a Correction. The Transitions it undoes,
    /// the latest ones that took the Opportunity past <paramref name="to"/>, are voided and stay in
    /// the history flagged as such (Funnel rule 3). A Correction to a Status before
    /// <see cref="OpportunityStatus.Applied"/> clears <see cref="AppliedAt"/>, since the Transitions
    /// that reached it no longer count.
    /// </summary>
    public void Correct(OpportunityStatus to, DateTimeOffset at, Actor actor)
    {
        if (!Enum.IsDefined(to) || to == OpportunityStatus.Discarded)
        {
            throw new DomainRuleException($"{to} is not a status an opportunity is corrected to.");
        }

        if (Status == OpportunityStatus.Discarded)
        {
            throw new DomainRuleException("A discarded opportunity is reopened, not corrected.");
        }

        if (to >= Status)
        {
            throw new DomainRuleException($"{to} is not earlier than {Status}.");
        }

        var undone = _transitions.Where(t => !t.Voided).Reverse().TakeWhile(t => StatusAfter(t) > to).ToList();
        foreach (var transition in undone)
        {
            transition.Void();
        }

        if (to < OpportunityStatus.Applied)
        {
            AppliedAt = null;
        }

        Record(new Transition(Status, to, discardReason: null, at, actor), voidedEarlierTransitions: undone.Count > 0);
        Status = to;
    }

    /// <summary>
    /// Reopens a discarded Opportunity: it returns to the Status it had before the discard, and
    /// loses its Discard Reason (Funnel rule 4).
    /// </summary>
    public void Reopen(DateTimeOffset at, Actor actor)
    {
        if (Status != OpportunityStatus.Discarded)
        {
            throw new DomainRuleException("Only a discarded opportunity is reopened.");
        }

        var to = StatusBeforeDiscard;
        Record(new Transition(Status, to, discardReason: null, at, actor));
        Status = to;
        DiscardReason = null;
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

    // The discard is the latest Transition of a discarded Opportunity: a Correction never reaches
    // one, since a discarded Opportunity is reopened before it is corrected.
    private OpportunityStatus StatusBeforeDiscard => _transitions[^1].FromStatus;

    // Where the Opportunity stood in the funnel after the Transition; a discarded one stays where
    // it was discarded from.
    private static OpportunityStatus StatusAfter(Transition transition) =>
        transition.ToStatus == OpportunityStatus.Discarded ? transition.FromStatus : transition.ToStatus;

    private void Record(Transition transition, bool voidedEarlierTransitions = false)
    {
        _transitions.Add(transition);
        MarkChanged(transition.OccurredAt);
        _statusChanges.Add(new OpportunityStatusChanged(
            Guid.CreateVersion7(transition.OccurredAt),
            TenantId,
            Id,
            Version,
            transition.OccurredAt,
            transition.Id,
            transition.FromStatus,
            transition.ToStatus,
            transition.DiscardReason,
            transition.Actor,
            voidedEarlierTransitions));
    }

    private void MarkChanged(DateTimeOffset at)
    {
        UpdatedAt = at;
        Version++;
    }
}
