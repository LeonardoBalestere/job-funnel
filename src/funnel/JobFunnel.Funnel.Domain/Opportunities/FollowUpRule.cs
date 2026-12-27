namespace JobFunnel.Funnel.Domain.Opportunities;

/// <summary>
/// When an Opportunity is due for a Follow-up (Funnel rule 6): in Applied or Interview, once the
/// Follow-up Period has passed since the later of entering that Status and the last Follow-up.
/// The rule lives only here, so the board and the Reminder agree (ADR 0012).
/// </summary>
public static class FollowUpRule
{
    /// <summary>
    /// Whether an Opportunity in <paramref name="status"/> waits on the company, and so can be
    /// followed up and fall due.
    /// </summary>
    public static bool Applies(OpportunityStatus status) =>
        status is OpportunityStatus.Applied or OpportunityStatus.Interview;

    /// <summary>
    /// When an Opportunity in <paramref name="status"/> since <paramref name="statusEnteredAt"/>,
    /// last followed up at <paramref name="lastFollowUpAt"/>, is or becomes due under a Follow-up
    /// Period of <paramref name="followUpDays"/>; null when its Status waits on no one.
    /// </summary>
    public static DateTimeOffset? DueAt(
        OpportunityStatus status, DateTimeOffset statusEnteredAt, DateTimeOffset? lastFollowUpAt, int followUpDays)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(followUpDays);
        if (!Applies(status))
        {
            return null;
        }

        var since = lastFollowUpAt is { } followedUp && followedUp > statusEnteredAt ? followedUp : statusEnteredAt;
        return since.AddDays(followUpDays);
    }

    /// <summary>
    /// Whether an Opportunity that is due at <paramref name="dueAt"/> is due at <paramref name="now"/>.
    /// </summary>
    public static bool IsDue(DateTimeOffset? dueAt, DateTimeOffset now) => dueAt is { } due && due <= now;
}
