using JobFunnel.Funnel.Domain.Tenancy;

namespace JobFunnel.Funnel.Domain.Opportunities;

/// <summary>
/// An Opportunity's Status changed: the Transition that was recorded, and where the Opportunity
/// stands after it. One is raised for every Transition, and Funnel publishes it to the other
/// services through its outbox.
/// </summary>
/// <remarks>
/// <c>Id</c> is the event's own, which consumers deduplicate by. <c>OpportunityVersion</c> is the
/// Opportunity's version after the change, so a consumer can tell an older event that arrives
/// late. <c>VoidedEarlierTransitions</c> is true when the change is a Correction that voided
/// earlier Transitions. <c>PostingId</c> is the Job Posting's id, which links the Opportunity to
/// its posting in Dashboard's Timeline.
/// </remarks>
public sealed record OpportunityStatusChanged(
    Guid Id,
    TenantId TenantId,
    Guid OpportunityId,
    int OpportunityVersion,
    DateTimeOffset OccurredAt,
    Guid TransitionId,
    OpportunityStatus FromStatus,
    OpportunityStatus ToStatus,
    DiscardReason? DiscardReason,
    Actor Actor,
    bool VoidedEarlierTransitions,
    string PostingId);
