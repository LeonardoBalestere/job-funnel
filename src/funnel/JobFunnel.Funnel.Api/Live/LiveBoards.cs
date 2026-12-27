using JobFunnel.Funnel.Application.Opportunities;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http.Connections;

namespace JobFunnel.Funnel.Api.Live;

internal static class LiveBoards
{
    /// <summary>
    /// The hub and the feed the consumer tells of new Opportunities. A browser cannot set headers
    /// on a WebSocket, so on the hub's path the owner's token may come as <c>access_token</c> in
    /// the query string, as SignalR's client sends it.
    /// </summary>
    public static IServiceCollection AddLiveBoards(this IServiceCollection services)
    {
        services.AddSignalR();
        services.AddSingleton<IOpportunityFeed, HubOpportunityFeed>();
        services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
        {
            var events = options.Events ??= new JwtBearerEvents();
            var received = events.OnMessageReceived;
            events.OnMessageReceived = async context =>
            {
                await received(context);
                if (context.Token is null
                    && context.Request.Path.StartsWithSegments(OpportunityHub.Path)
                    && context.Request.Query["access_token"] is [{ Length: > 0 } token])
                {
                    context.Token = token;
                }
            };
        });
        return services;
    }

    /// <summary>
    /// Maps the hub, WebSockets only: a board connects with one GET and skips negotiation, which
    /// is a POST the read-only demonstration would refuse. One pod serves every board, so no
    /// backplane; a board reconnects when the pod is replaced.
    /// </summary>
    public static void MapLiveBoards(this IEndpointRouteBuilder app) =>
        app.MapHub<OpportunityHub>(OpportunityHub.Path, options => options.Transports = HttpTransportType.WebSockets);
}
