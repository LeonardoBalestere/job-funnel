using JobFunnel.Catalog.Application.Tenancy;
using JobFunnel.Catalog.Domain.Tenancy;

namespace JobFunnel.Catalog.Api.Tenancy;

/// <summary>
/// The tenant the current request acts for, as <see cref="TenantResolution"/> resolved it. A
/// request that reached data access without being resolved is a defect, not an anonymous visitor.
/// </summary>
internal sealed class RequestTenantContext(IHttpContextAccessor accessor) : ITenantContext
{
    public TenantId TenantId =>
        accessor.HttpContext?.Features.Get<TenantFeature>()?.TenantId
        ?? throw new InvalidOperationException("The request was not resolved to a tenant.");
}
