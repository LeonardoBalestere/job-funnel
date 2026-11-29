using JobFunnel.Funnel.Application.Tenancy;
using JobFunnel.Funnel.Domain.Tenancy;
using Microsoft.EntityFrameworkCore.Design;

namespace JobFunnel.Funnel.Infrastructure.Persistence;

/// <summary>
/// Lets <c>dotnet ef migrations add</c> build the model without starting the API. It never
/// connects: migrations are applied by <see cref="FunnelDatabase"/>.
/// </summary>
internal sealed class DesignTimeFunnelDbContextFactory : IDesignTimeDbContextFactory<FunnelDbContext>
{
    public FunnelDbContext CreateDbContext(string[] args) =>
        new(FunnelDatabase.CreateOptions("Server=design-time;Database=Funnel", new FixedTenantContext(TenantId.Demonstration)));
}
