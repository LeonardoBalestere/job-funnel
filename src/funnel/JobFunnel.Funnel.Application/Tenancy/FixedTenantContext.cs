using JobFunnel.Funnel.Domain.Tenancy;

namespace JobFunnel.Funnel.Application.Tenancy;

/// <summary>
/// A tenant known in advance, such as the demonstration tenant while it is seeded.
/// </summary>
public sealed class FixedTenantContext(TenantId tenantId) : ITenantContext
{
    public TenantId TenantId { get; } = tenantId;
}
