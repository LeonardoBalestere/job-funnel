using JobFunnel.Funnel.Application.Tenancy;
using JobFunnel.Funnel.Domain.Tenancy;

namespace JobFunnel.Funnel.Api.Tenancy;

/// <summary>
/// The tenant a request acts for. Every request is anonymous until sign-in exists, and an
/// anonymous request resolves to the demonstration tenant (ADR 0008).
/// </summary>
internal sealed class RequestTenantContext : ITenantContext
{
    public TenantId TenantId => TenantId.Demonstration;
}
