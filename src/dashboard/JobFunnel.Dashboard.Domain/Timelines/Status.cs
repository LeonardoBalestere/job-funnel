namespace JobFunnel.Dashboard.Domain.Timelines;

/// <summary>
/// An Opportunity's Status, as Funnel announces it, in funnel order; <see cref="Discarded"/> is
/// outside the order.
/// </summary>
public enum Status
{
    New,
    ToApply,
    Applied,
    Interview,
    Offer,
    Accepted,
    Discarded,
}
