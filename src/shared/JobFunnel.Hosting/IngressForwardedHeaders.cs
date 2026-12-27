using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.DependencyInjection;

namespace JobFunnel.Hosting;

/// <summary>
/// The cluster's ingress controller is the one proxy in front of every API, and it terminates TLS.
/// The client's address is the last one it appends to X-Forwarded-For, and the scheme the client
/// used is in X-Forwarded-Proto, so links an API builds to itself are https.
/// </summary>
public static class IngressForwardedHeaders
{
    public static IServiceCollection AddIngressForwardedHeaders(this IServiceCollection services) =>
        services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            options.ForwardLimit = 1;
            options.KnownIPNetworks.Clear();
            options.KnownProxies.Clear();
        });
}
