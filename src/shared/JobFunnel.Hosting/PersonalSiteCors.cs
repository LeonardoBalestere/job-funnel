using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace JobFunnel.Hosting;

/// <summary>
/// The web app lives in the personal site (ADR 0011), the one origin a browser may call the API
/// from. Without a configured origin, no browser may.
/// </summary>
public static class PersonalSiteCors
{
    public static IServiceCollection AddPersonalSiteCors(this IServiceCollection services, IConfiguration configuration)
    {
        var origin = configuration["Cors:AllowedOrigin"];
        services.AddCors(options => options.AddDefaultPolicy(policy =>
        {
            if (!string.IsNullOrWhiteSpace(origin))
            {
                policy.WithOrigins(origin.TrimEnd('/'))
                    .WithHeaders("Authorization", "Content-Type")
                    .WithMethods("GET", "POST", "PUT", "PATCH", "DELETE")
                    .SetPreflightMaxAge(TimeSpan.FromHours(1));
            }
        }));
        return services;
    }
}
