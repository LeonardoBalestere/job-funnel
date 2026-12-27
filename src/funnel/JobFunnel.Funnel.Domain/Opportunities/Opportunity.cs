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

    // Null for an Opportunity stored before the time was kept; StatusEnteredAt then reads it from
    // the Transitions, by the same rule.
    private DateTimeOffset? _statusEnteredAt;

    private Opportunity(TenantId tenantId, string postingId, PostingSnapshot snapshot, DateTimeOffset at)
    {
        Id = Guid.CreateVersion7(at);
        TenantId = tenantId;
        PostingId = postingId;
        Snapshot = snapshot;
        Status = snapshot.Origin == Origin.Manual ? OpportunityStatus.ToApply : OpportunityStatus.New;
        CreatedAt = at;
        _statusEnteredAt = at;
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

    /// <summary>
    /// When the owner last recorded a Follow-up; null when they never did.
    /// </summary>
    public DateTimeOffset? LastFollowUpAt { get; private set; }

    /// <summary>
    /// When the Opportunity entered its current Status, as its surviving history tells it: a
    /// Correction back to a Status returns to the moment that Status was first reached, since the
    /// Transitions it undoes no longer count (Funnel rule 3). The Follow-up Period is measured from
    /// it (rule 6).
    /// </summary>
    public DateTimeOffset StatusEnteredAt => _statusEnteredAt ?? EnteredFromHistory();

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
    /// Keeps the Posting Snapshot current: replaced only by a newer version of the posting (Funnel
    /// rule 8), so an event that arrives late changes nothing. True when it was replaced.
    /// </summary>
    public bool UpdateSnapshot(PostingSnapshot snapshot, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.PostingVersion <= Snapshot.PostingVersion)
        {
            return false;
        }

        Snapshot = snapshot;
        MarkChanged(at);
        return true;
    }

    /// <summary>
    /// Follows the Job Posting to another id, as when Catalog merges a duplicate and the posting
    /// this Opportunity tracked became an Alias of the one that survived.
    /// </summary>
    public void ReassignPosting(string postingId, DateTimeOffset at)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(postingId);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(postingId.Length, MaxPostingIdLength, nameof(postingId));
        if (postingId == PostingId)
        {
            return;
        }

        PostingId = postingId;
        MarkChanged(at);
    }

    /// <summary>
    /// Of the Opportunities of postings that were merged, the one that survives (Funnel rule 9):
    /// the one that reached the furthest Status, a discarded one counting where it was discarded
    /// from; on a tie one still in progress, then the oldest.
    /// </summary>
    public static Opportunity FurthestAlong(IEnumerable<Opportunity> opportunities)
    {
        ArgumentNullException.ThrowIfNull(opportunities);
        return opportunities
            .OrderByDescending(o => o.Reached)
            .ThenBy(o => o.Status == OpportunityStatus.Discarded)
            .ThenBy(o => o.CreatedAt)
            .First();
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

    /// <summary>
    /// The owner records having asked the company for a response, which restarts the Follow-up
    /// Period (Funnel rule 6). Only an Opportunity in <see cref="OpportunityStatus.Applied"/> or
    /// <see cref="OpportunityStatus.Interview"/> is waiting on the company. A Follow-up is not a
    /// Transition.
    /// </summary>
    public void RecordFollowUp(DateTimeOffset at)
    {
        if (!FollowUpRule.Applies(Status))
        {
            throw new DomainRuleException($"A follow-up is recorded only in Applied or Interview, not in {Status}.");
        }

        LastFollowUpAt = at;
        MarkChanged(at);
    }

    /// <summary>
    /// When the Opportunity is, or becomes, due for a Follow-up under a Follow-up Period of
    /// <paramref name="followUpDays"/>; null when its Status waits on no one (Funnel rule 6).
    /// </summary>
    public DateTimeOffset? FollowUpDueAt(int followUpDays) =>
        FollowUpRule.DueAt(Status, StatusEnteredAt, LastFollowUpAt, followUpDays);

    /// <summary>
    /// When an Opportunity in <see cref="OpportunityStatus.Applied"/> runs out of the No-response
    /// Period of <paramref name="noResponseDays"/>: that many days after its latest Transition.
    /// Null in any other Status (Funnel rule 7). A Follow-up is not a Transition, so it does not
    /// move the deadline.
    /// </summary>
    public DateTimeOffset? NoResponseDeadline(int noResponseDays)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(noResponseDays);
        return Status == OpportunityStatus.Applied ? _transitions[^1].OccurredAt.AddDays(noResponseDays) : null;
    }

    /// <summary>
    /// Discards the Opportunity for lack of response, as the system, when its No-response Period
    /// has run out by <paramref name="at"/> (Funnel rule 7). False, changing nothing, otherwise. The
    /// owner can reopen it as any other discard.
    /// </summary>
    public bool DiscardIfNoResponse(int noResponseDays, DateTimeOffset at)
    {
        if (NoResponseDeadline(noResponseDays) is not { } deadline || deadline > at)
        {
            return false;
        }

        Discard(Opportunities.DiscardReason.NoResponse, at, Actor.System);
        return true;
    }

    // The discard is the latest Transition of a discarded Opportunity: a Correction never reaches
    // one, since a discarded Opportunity is reopened before it is corrected.
    private OpportunityStatus StatusBeforeDiscard => _transitions[^1].FromStatus;

    // How far along the funnel the Opportunity got; a discarded one stays where it was discarded from.
    private OpportunityStatus Reached => Status == OpportunityStatus.Discarded ? StatusBeforeDiscard : Status;

    // Where the Opportunity stood in the funnel after the Transition; a discarded one stays where
    // it was discarded from.
    private static OpportunityStatus StatusAfter(Transition transition) =>
        transition.ToStatus == OpportunityStatus.Discarded ? transition.FromStatus : transition.ToStatus;

    private void Record(Transition transition, bool voidedEarlierTransitions = false)
    {
        _statusEnteredAt = EnteredAt(transition);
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
            voidedEarlierTransitions,
            PostingId));
    }

    // When the Opportunity entered the Status <paramref name="transition"/> brought it to: then,
    // unless it is a Correction, which returns to when that Status was reached in the Transitions
    // that still count.
    private DateTimeOffset EnteredAt(Transition transition) =>
        IsCorrection(transition)
            ? ReachedInSurvivingHistory(transition.ToStatus) ?? transition.OccurredAt
            : transition.OccurredAt;

    private DateTimeOffset EnteredFromHistory() => _transitions.Count == 0 ? CreatedAt : EnteredAt(_transitions[^1]);

    // A move back to an earlier Status of the funnel; reopening a discarded Opportunity is not one.
    private static bool IsCorrection(Transition transition) =>
        transition.FromStatus != OpportunityStatus.Discarded
        && transition.ToStatus != OpportunityStatus.Discarded
        && transition.ToStatus < transition.FromStatus;

    // When the Transitions that still count last brought the Opportunity to <paramref name="status"/>,
    // by moving forward to it or reopening to it. Null when it was only reached by skipping past it,
    // in a Transition the Correction voided; the Correction itself is then the best known entry.
    private DateTimeOffset? ReachedInSurvivingHistory(OpportunityStatus status) =>
        _transitions
            .Where(t => !t.Voided && !IsCorrection(t) && t.ToStatus == status)
            .Select(t => (DateTimeOffset?)t.OccurredAt)
            .LastOrDefault();

    private void MarkChanged(DateTimeOffset at)
    {
        UpdatedAt = at;
        Version++;
    }
}
