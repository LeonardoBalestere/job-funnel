using JobFunnel.Hosting;

namespace JobFunnel.Dashboard.Api.Tenancy;

/// <summary>
/// The tenants Dashboard serves (ADR 0008): the owner's, and the demonstration's, which has the
/// same id in every service.
/// </summary>
public static class DashboardTenancy
{
    public static readonly Guid Demonstration = Guid.Parse("d3e0f1a2-5b6c-4d7e-8f90-a1b2c3d4e5f6");

    /// <summary>
    /// The tenant the request was resolved to; only the API's routes are resolved.
    /// </summary>
    public static Guid TenantOf(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Features.Get<TenantFeature>()?.TenantId
            ?? throw new InvalidOperationException("The request was not resolved to a tenant.");
    }

    public static IServiceCollection AddDashboardTenancy(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        services.AddOwnerSignIn(configuration, environment);
        services.AddPersonalSiteCors(configuration);
        services.AddDemonstrationRateLimit(configuration, context => context.Features.Get<TenantFeature>()?.TenantId == Demonstration);
        return services;
    }
}

/// <summary>
/// The tenant a request was resolved to.
/// </summary>
internal sealed record TenantFeature(Guid TenantId);

/// <summary>
/// Dashboard's <see cref="TenantResolutionMiddleware"/>.
/// </summary>
internal sealed class TenantResolution(RequestDelegate next, IConfiguration configuration)
    : TenantResolutionMiddleware(next, configuration)
{
    protected override Guid DemonstrationTenant => DashboardTenancy.Demonstration;

    protected override void Bind(HttpContext context, Guid tenant) => context.Features.Set(new TenantFeature(tenant));
}
