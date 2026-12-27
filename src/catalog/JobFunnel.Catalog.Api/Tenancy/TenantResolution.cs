using JobFunnel.Catalog.Domain.Tenancy;

namespace JobFunnel.Catalog.Api.Tenancy;

/// <summary>
/// Catalog's <see cref="JobFunnel.Hosting.TenantResolutionMiddleware"/>: the feature is what
/// <see cref="RequestTenantContext"/> reads.
/// </summary>
internal sealed class TenantResolution(RequestDelegate next, IConfiguration configuration)
    : JobFunnel.Hosting.TenantResolutionMiddleware(next, configuration)
{
    protected override Guid DemonstrationTenant => TenantId.Demonstration.Value;

    protected override void Bind(HttpContext context, Guid tenant) =>
        context.Features.Set(new TenantFeature(new TenantId(tenant)));
}
