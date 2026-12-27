namespace JobFunnel.Dashboard.Domain.Timelines;

/// <summary>
/// A Status an Opportunity reached, or skipped over on its way forward, and when.
/// </summary>
public sealed record StageReached(Status Status, DateTimeOffset At);

/// <summary>
/// One of the posting's Terms the Taxonomy knows, with how much the posting asks for it.
/// </summary>
public sealed record TimelineTerm(string TermId, string RequirementLevel);

/// <summary>
/// The posting's attributes a Timeline keeps, as one <c>PostingCataloged</c> or
/// <c>PostingRecataloged</c> carries them.
/// </summary>
public sealed record PostingSnapshot(
    int PostingVersion,
    DateTimeOffset OccurredAt,
    string Channel,
    string Origin,
    string Level,
    bool International,
    int? FitScore,
    IReadOnlyList<TimelineTerm> Terms)
{
    /// <summary>
    /// Funnel rule 1: a posting added by hand enters as ToApply, one found automatically as New.
    /// </summary>
    public Status FirstStatus => string.Equals(Origin, "Manual", StringComparison.Ordinal) ? Status.ToApply : Status.New;
}

/// <summary>
/// One <c>OpportunityStatusChanged</c>.
/// </summary>
public sealed record StatusChange(
    Guid OpportunityId,
    int OpportunityVersion,
    DateTimeOffset OccurredAt,
    Status From,
    Status To,
    string? DiscardReason,
    bool VoidedEarlierTransitions);

/// <summary>
/// The history of one Opportunity as Dashboard sees it: which Statuses it reached and when, with
/// its Job Posting's attributes. It is keyed by the posting's id, which Catalog and Funnel share.
/// Each part changes only with an event newer than the one it holds, so a redelivered or late event
/// changes nothing.
/// </summary>
public sealed record Timeline
{
    public required Guid TenantId { get; init; }

    public required string PostingId { get; init; }

    public Guid? OpportunityId { get; init; }

    public string Channel { get; init; } = "";

    public string Origin { get; init; } = "";

    public string Level { get; init; } = "";

    public bool International { get; init; }

    public int? FitScore { get; init; }

    public DateTimeOffset? FoundAt { get; init; }

    public DateTimeOffset? AppliedAt { get; init; }

    public Status? CurrentStatus { get; init; }

    public string? DiscardReason { get; init; }

    /// <summary>
    /// When the Opportunity was discarded, while it is.
    /// </summary>
    public DateTimeOffset? DiscardedAt { get; init; }

    /// <summary>
    /// The Statuses reached, in funnel order, without those voided by a Correction.
    /// </summary>
    public IReadOnlyList<StageReached> StagesReached { get; init; } = [];

    public IReadOnlyList<TimelineTerm> Terms { get; init; } = [];

    public int OpportunityVersion { get; init; }

    public int PostingVersion { get; init; }

    public static Timeline Start(Guid tenantId, string postingId) => new() { TenantId = tenantId, PostingId = postingId };

    /// <summary>
    /// The Timeline with the posting's attributes from <paramref name="posting"/>, if it is newer
    /// than those held. The first one also starts the funnel where Funnel starts the Opportunity.
    /// </summary>
    public Timeline With(PostingSnapshot posting)
    {
        ArgumentNullException.ThrowIfNull(posting);
        if (posting.PostingVersion <= PostingVersion)
        {
            return this;
        }

        var updated = this with
        {
            Channel = posting.Channel,
            Origin = posting.Origin,
            Level = posting.Level,
            International = posting.International,
            FitScore = posting.FitScore,
            Terms = posting.Terms,
            PostingVersion = posting.PostingVersion,
            FoundAt = FoundAt ?? posting.OccurredAt,
        };
        return StagesReached.Count == 0 && OpportunityVersion == 0
            ? updated with { CurrentStatus = posting.FirstStatus, StagesReached = [new StageReached(posting.FirstStatus, posting.OccurredAt)] }
            : updated;
    }

    /// <summary>
    /// The Timeline after <paramref name="change"/>, if it is newer than the last one applied.
    /// Moving forward reaches every Status skipped; a Correction removes the Stages past the Status
    /// it returns to; a discard keeps the Stages and a reopening returns to the Status before it.
    /// </summary>
    public Timeline With(StatusChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (change.OpportunityVersion <= OpportunityVersion)
        {
            return this;
        }

        var stages = StagesReached.Count > 0
            ? StagesReached.ToList()
            : [new StageReached(change.From == Status.Discarded ? Status.New : change.From, FoundAt ?? change.OccurredAt)];
        var updated = this with { OpportunityId = change.OpportunityId, OpportunityVersion = change.OpportunityVersion };

        if (change.To == Status.Discarded)
        {
            return updated with { CurrentStatus = Status.Discarded, DiscardReason = change.DiscardReason, DiscardedAt = change.OccurredAt, StagesReached = stages };
        }

        if (change.From == Status.Discarded)
        {
            return updated with { CurrentStatus = change.To, DiscardReason = null, DiscardedAt = null, StagesReached = stages };
        }

        if (change.To < change.From || change.VoidedEarlierTransitions)
        {
            stages.RemoveAll(stage => stage.Status > change.To);
            return updated with
            {
                CurrentStatus = change.To,
                StagesReached = stages,
                AppliedAt = change.To < Status.Applied ? null : AppliedAt,
            };
        }

        for (var status = change.From + 1; status <= change.To; status++)
        {
            if (stages.TrueForAll(stage => stage.Status != status))
            {
                stages.Add(new StageReached(status, change.OccurredAt));
            }
        }

        return updated with
        {
            CurrentStatus = change.To,
            StagesReached = [.. stages.OrderBy(stage => stage.Status)],
            AppliedAt = change.To >= Status.Applied ? AppliedAt ?? change.OccurredAt : AppliedAt,
        };
    }
}

/// <summary>
/// A Term's Coverage as Dashboard keeps it, from <c>TaxonomyChanged</c>: kept only when its
/// version is newer than the one held; a Term merged into another is kept as removed.
/// </summary>
public sealed record TermCoverage(Guid TenantId, string TermId, string Name, string Category, string Coverage, int TermVersion, bool Removed = false);
