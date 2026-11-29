using JobFunnel.Funnel.Infrastructure.Persistence;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace JobFunnel.Funnel.Api.Health;

/// <summary>
/// Ready only while the database answers, so the pod leaves the service when SQL Server is down.
/// </summary>
internal sealed class SqlServerHealthCheck(FunnelDbContext db) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        await db.Database.CanConnectAsync(cancellationToken)
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy("SQL Server does not answer.");
}
