using JobFunnel.Funnel.Domain.Tenancy;

namespace JobFunnel.Funnel.Application.Opportunities;

/// <summary>
/// Tells the boards open for a tenant that its funnel changed, so they need not be reloaded by
/// hand. Delivery is best effort: a board that misses a message is current again when it reloads.
/// </summary>
public interface IOpportunityFeed
{
    /// <summary>
    /// A posting entered <paramref name="tenant"/>'s funnel as a new Opportunity.
    /// </summary>
    Task OpportunityCreatedAsync(TenantId tenant, OpportunityCreated created, CancellationToken cancellationToken);
}

/// <summary>
/// What a board hears when an Opportunity is created: enough to know its list is out of date and
/// which item is new. The board reloads the list rather than trusting a copy of the item.
/// </summary>
public sealed record OpportunityCreated(Guid OpportunityId, string PostingId);

/// <summary>
/// The feed of a host that serves no boards, such as the outbox replay: nobody hears anything.
/// </summary>
public sealed class SilentOpportunityFeed : IOpportunityFeed
{
    public Task OpportunityCreatedAsync(TenantId tenant, OpportunityCreated created, CancellationToken cancellationToken) =>
        Task.CompletedTask;
}
