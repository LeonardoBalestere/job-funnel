using JobFunnel.Catalog.Domain.Tenancy;

namespace JobFunnel.Catalog.Application.Tenancy;

/// <summary>
/// The tenant the current scope acts for. Every read and write of Catalog's data is confined to it.
/// </summary>
public interface ITenantContext
{
    TenantId TenantId { get; }
}
