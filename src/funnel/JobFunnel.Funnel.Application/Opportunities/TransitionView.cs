using JobFunnel.Funnel.Domain.Opportunities;

namespace JobFunnel.Funnel.Application.Opportunities;

/// <summary>
/// One Transition of an Opportunity, as its history shows it.
/// </summary>
public sealed record TransitionView
{
    public required Guid Id { get; init; }

    public required OpportunityStatus FromStatus { get; init; }

    public required OpportunityStatus ToStatus { get; init; }

    /// <summary>
    /// Present when <see cref="ToStatus"/> is <see cref="OpportunityStatus.Discarded"/>.
    /// </summary>
    public DiscardReason? DiscardReason { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required Actor Actor { get; init; }

    /// <summary>
    /// True when a later Correction undid this Transition.
    /// </summary>
    public required bool Voided { get; init; }
}
