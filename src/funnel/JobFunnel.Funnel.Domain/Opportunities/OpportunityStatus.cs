namespace JobFunnel.Funnel.Domain.Opportunities;

/// <summary>
/// The stage an Opportunity is in. The order of declaration is the order of the funnel;
/// <see cref="Discarded"/> is outside it.
/// </summary>
public enum OpportunityStatus
{
    New,
    ToApply,
    Applied,
    Interview,
    Offer,
    Accepted,
    Discarded,
}
