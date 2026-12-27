using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace JobFunnel.Hosting;

/// <summary>
/// The demonstration tenant is public, so it is rate-limited per client address (ADR 0008). The
/// owner and requests outside the API, such as the health checks, are not limited. Settings:
/// <c>RateLimiting:Demonstration:PermitLimit</c> (60) per <c>Window</c> (a minute).
/// </summary>
public static class DemonstrationRateLimit
{
    /// <summary>
    /// Limits the requests for which <paramref name="isDemonstration"/> holds, once the request is
    /// resolved to its tenant.
    /// </summary>
    public static IServiceCollection AddDemonstrationRateLimit(
        this IServiceCollection services, IConfiguration configuration, Func<HttpContext, bool> isDemonstration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection("RateLimiting:Demonstration");
        var permitLimit = section.GetValue("PermitLimit", 60);
        var window = section.GetValue("Window", TimeSpan.FromMinutes(1));

        // The partition is the visitor's address, as the ingress controller saw it.
        services.AddIngressForwardedHeaders();

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
                isDemonstration(context)
                    ? RateLimitPartition.GetFixedWindowLimiter(
                        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                        _ => new FixedWindowRateLimiterOptions { PermitLimit = permitLimit, Window = window, QueueLimit = 0 })
                    : RateLimitPartition.GetNoLimiter("unlimited"));
        });

        return services;
    }
}
