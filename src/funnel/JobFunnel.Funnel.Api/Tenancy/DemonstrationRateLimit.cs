using JobFunnel.Funnel.Domain.Tenancy;

namespace JobFunnel.Funnel.Api.Tenancy;

/// <summary>
/// Funnel's <see cref="JobFunnel.Hosting.DemonstrationRateLimit"/>: a request is the
/// demonstration's when it was resolved to the demonstration tenant.
/// </summary>
internal static class DemonstrationRateLimit
{
    public static IServiceCollection AddDemonstrationRateLimit(this IServiceCollection services, IConfiguration configuration) =>
        JobFunnel.Hosting.DemonstrationRateLimit.AddDemonstrationRateLimit(
            services, configuration, context => context.Features.Get<TenantFeature>()?.TenantId == TenantId.Demonstration);
}
