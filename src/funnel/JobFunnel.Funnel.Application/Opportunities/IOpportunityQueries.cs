namespace JobFunnel.Funnel.Application.Opportunities;

/// <summary>
/// The read side of the funnel. Reads only the current tenant's opportunities.
/// </summary>
public interface IOpportunityQueries
{
    Task<OpportunityList> ListAsync(OpportunityListQuery query, CancellationToken cancellationToken);

    /// <summary>
    /// The notes on the tenant's Opportunity <paramref name="opportunityId"/>; null when the tenant has no such Opportunity.
    /// </summary>
    Task<OpportunityNotes?> GetNotesAsync(Guid opportunityId, CancellationToken cancellationToken);

    /// <summary>
    /// The Transitions of the tenant's Opportunity <paramref name="opportunityId"/>, in the order
    /// they happened; null when the tenant has no such Opportunity.
    /// </summary>
    Task<IReadOnlyList<TransitionView>?> GetTransitionsAsync(Guid opportunityId, CancellationToken cancellationToken);
}
