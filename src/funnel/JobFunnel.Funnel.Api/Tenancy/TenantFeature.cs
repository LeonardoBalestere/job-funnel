using JobFunnel.Funnel.Domain.Tenancy;

namespace JobFunnel.Funnel.Api.Tenancy;

/// <summary>
/// The tenant a request was resolved to.
/// </summary>
internal sealed record TenantFeature(TenantId TenantId);
