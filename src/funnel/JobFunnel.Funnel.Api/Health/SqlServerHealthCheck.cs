using JobFunnel.Funnel.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace JobFunnel.Funnel.Api.Health;

/// <summary>
/// Ready only while the database answers, so the pod leaves the service when SQL Server is down.
/// The check acts for no tenant, so it opens a plain connection rather than one the data context
/// binds to the request's tenant.
/// </summary>
internal sealed class SqlServerHealthCheck(FunnelDbContext db) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            await using var connection = new SqlConnection(db.Database.GetConnectionString());
            await connection.OpenAsync(cancellationToken);
            return HealthCheckResult.Healthy();
        }
        catch (SqlException)
        {
            return HealthCheckResult.Unhealthy("SQL Server does not answer.");
        }
    }
}
