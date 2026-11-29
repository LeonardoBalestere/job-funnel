using System.Data.Common;
using JobFunnel.Funnel.Application.Tenancy;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace JobFunnel.Funnel.Infrastructure.Persistence;

/// <summary>
/// Binds every connection <see cref="FunnelDbContext"/> opens to the current tenant, before
/// anything else runs on it.
/// </summary>
internal sealed class TenantSessionInterceptor(ITenantContext tenant) : DbConnectionInterceptor
{
    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData) =>
        TenantSession.Bind(connection, tenant.TenantId);

    public override Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default) =>
        TenantSession.BindAsync(connection, tenant.TenantId, cancellationToken);
}
