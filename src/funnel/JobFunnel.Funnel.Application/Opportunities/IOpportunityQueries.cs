namespace JobFunnel.Funnel.Application.Opportunities;

/// <summary>
/// The read side of the funnel. Reads only the current tenant's opportunities.
/// </summary>
public interface IOpportunityQueries
{
    Task<OpportunityList> ListAsync(OpportunityListQuery query, CancellationToken cancellationToken);
}
