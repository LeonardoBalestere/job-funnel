using JobFunnel.Funnel.Domain.Opportunities;

namespace JobFunnel.Funnel.Application.Opportunities;

/// <summary>
/// The opportunities a query matched, and how many of the tenant's opportunities are in each
/// Status. The counts apply every filter except the Status filter, so they keep showing the
/// shape of the funnel while one Status is selected.
/// </summary>
public sealed record OpportunityList(
    IReadOnlyList<OpportunitySummary> Items,
    IReadOnlyDictionary<OpportunityStatus, int> CountsByStatus);

/// <summary>
/// One opportunity as the list shows it: its Status and its Posting Snapshot.
/// </summary>
public sealed record OpportunitySummary
{
    public required Guid Id { get; init; }

    public required string PostingId { get; init; }

    public required OpportunityStatus Status { get; init; }

    public DiscardReason? DiscardReason { get; init; }

    public required string Title { get; init; }

    public required string Company { get; init; }

    public required Uri Url { get; init; }

    public required string Location { get; init; }

    public required WorkMode WorkMode { get; init; }

    public required string Level { get; init; }

    public required bool International { get; init; }

    public required string SalaryText { get; init; }

    public required string Channel { get; init; }

    public required Origin Origin { get; init; }

    public int? FitScore { get; init; }

    public string? FitReason { get; init; }

    public DateOnly? PublishedAt { get; init; }

    public required IReadOnlyList<string> Terms { get; init; }

    /// <summary>
    /// The version of the Job Posting the snapshot was taken from.
    /// </summary>
    public required int PostingVersion { get; init; }

    public DateTimeOffset? AppliedAt { get; init; }

    /// <summary>
    /// When the owner last recorded a Follow-up.
    /// </summary>
    public DateTimeOffset? LastFollowUpAt { get; init; }

    /// <summary>
    /// When the Opportunity entered its current Status; a Correction keeps the time the Status
    /// was first reached.
    /// </summary>
    public required DateTimeOffset StatusEnteredAt { get; init; }

    /// <summary>
    /// When the Opportunity is, or becomes, due for a Follow-up: the Follow-up Period after the
    /// later of entering its Status and the last Follow-up. Null outside Applied and Interview.
    /// </summary>
    public DateTimeOffset? FollowUpDueAt { get; init; }

    /// <summary>
    /// Whether the Opportunity is due for a Follow-up now, which it stays since <see cref="FollowUpDueAt"/>.
    /// </summary>
    public required bool FollowUpDue { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public required DateTimeOffset UpdatedAt { get; init; }

    /// <summary>
    /// The Opportunity's version, which a change of its Status names so that a change made
    /// meanwhile is not overwritten.
    /// </summary>
    public required int Version { get; init; }
}
