using System.Threading.RateLimiting;
using JobFunnel.Funnel.Domain.Tenancy;
using Microsoft.AspNetCore.HttpOverrides;

namespace JobFunnel.Funnel.Api.Tenancy;

/// <summary>
/// The demonstration tenant is public, so it is rate-limited per client address (ADR 0008). The
/// owner and requests outside the API, such as the health checks, are not limited.
/// </summary>
internal static class DemonstrationRateLimit
{
    public static IServiceCollection AddDemonstrationRateLimit(this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection("RateLimiting:Demonstration");
        var permitLimit = section.GetValue("PermitLimit", 60);
        var window = section.GetValue("Window", TimeSpan.FromMinutes(1));

        // The ingress controller is the one proxy in front of the API; the address it saw is the
        // last one it appends to X-Forwarded-For.
        services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            options.ForwardLimit = 1;
            options.KnownIPNetworks.Clear();
            options.KnownProxies.Clear();
        });

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
                context.Features.Get<TenantFeature>()?.TenantId == TenantId.Demonstration
                    ? RateLimitPartition.GetFixedWindowLimiter(
                        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                        _ => new FixedWindowRateLimiterOptions { PermitLimit = permitLimit, Window = window, QueueLimit = 0 })
                    : RateLimitPartition.GetNoLimiter("unlimited"));
        });

        return services;
    }
}
