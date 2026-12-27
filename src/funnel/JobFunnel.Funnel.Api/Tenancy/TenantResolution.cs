using JobFunnel.Funnel.Application.Tenancy;
using JobFunnel.Funnel.Domain.Tenancy;

namespace JobFunnel.Funnel.Api.Tenancy;

/// <summary>
/// Funnel's <see cref="JobFunnel.Hosting.TenantResolutionMiddleware"/>. The scope's tenant is what data access
/// binds every connection to; the feature is what the demonstration rate limit reads.
/// </summary>
internal sealed class TenantResolution(RequestDelegate next, IConfiguration configuration)
    : JobFunnel.Hosting.TenantResolutionMiddleware(next, configuration)
{
    protected override Guid DemonstrationTenant => TenantId.Demonstration.Value;

    protected override void Bind(HttpContext context, Guid tenant)
    {
        var tenantId = new TenantId(tenant);
        context.RequestServices.GetRequiredService<TenantScope>().Bind(tenantId);
        context.Features.Set(new TenantFeature(tenantId));
    }
}
