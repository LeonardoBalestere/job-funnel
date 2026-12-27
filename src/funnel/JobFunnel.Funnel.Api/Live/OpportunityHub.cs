using JobFunnel.Funnel.Api.Tenancy;
using JobFunnel.Funnel.Application.Opportunities;
using JobFunnel.Funnel.Domain.Tenancy;
using Microsoft.AspNetCore.SignalR;

namespace JobFunnel.Funnel.Api.Live;

/// <summary>
/// What an open board is sent.
/// </summary>
public interface IBoard
{
    Task OpportunityCreated(OpportunityCreated created);
}

/// <summary>
/// The open boards (ADR 0002's real-time feed). A connection is a request under /v1 like any other,
/// so it is resolved to one tenant before it is accepted: the owner's token to the owner's tenant,
/// no token to the demonstration. Each connection joins its tenant's group and hears only of it.
/// Boards only listen; the hub takes no calls.
/// </summary>
internal sealed class OpportunityHub : Hub<IBoard>
{
    public const string Path = "/v1/live";

    public static string GroupOf(TenantId tenant) => $"tenant:{tenant}";

    public override async Task OnConnectedAsync()
    {
        var tenant = Context.GetHttpContext()?.Features.Get<TenantFeature>()?.TenantId
            ?? throw new HubException("The connection has no tenant.");
        await Groups.AddToGroupAsync(Context.ConnectionId, GroupOf(tenant), Context.ConnectionAborted);
        await base.OnConnectedAsync();
    }
}

/// <summary>
/// <see cref="IOpportunityFeed"/> through <see cref="OpportunityHub"/>.
/// </summary>
internal sealed class HubOpportunityFeed(IHubContext<OpportunityHub, IBoard> hub) : IOpportunityFeed
{
    public Task OpportunityCreatedAsync(TenantId tenant, OpportunityCreated created, CancellationToken cancellationToken) =>
        hub.Clients.Group(OpportunityHub.GroupOf(tenant)).OpportunityCreated(created);
}
