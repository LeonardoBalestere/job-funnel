namespace JobFunnel.Funnel.Domain.Opportunities;

/// <summary>
/// Why an Opportunity was discarded.
/// </summary>
public enum DiscardReason
{
    NotInterested,
    RejectedByCompany,
    NoResponse,
    PostingClosed,
    OfferDeclined,
    Duplicate,
}
