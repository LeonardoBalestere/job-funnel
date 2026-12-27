using JobFunnel.Catalog.Domain.Tenancy;

namespace JobFunnel.Catalog.Api.Tenancy;

/// <summary>
/// The tenant a request was resolved to.
/// </summary>
internal sealed record TenantFeature(TenantId TenantId);
