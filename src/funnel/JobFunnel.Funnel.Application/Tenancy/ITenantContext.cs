using JobFunnel.Funnel.Domain.Tenancy;

namespace JobFunnel.Funnel.Application.Tenancy;

/// <summary>
/// The tenant the current request, or the current unit of work, acts for. Data access reads and
/// writes only that tenant's rows, whatever the query says (ADR 0008).
/// </summary>
public interface ITenantContext
{
    TenantId TenantId { get; }
}
