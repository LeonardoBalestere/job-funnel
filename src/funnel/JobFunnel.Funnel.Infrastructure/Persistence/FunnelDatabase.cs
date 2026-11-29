using JobFunnel.Funnel.Application.Tenancy;
using JobFunnel.Funnel.Domain.Tenancy;
using JobFunnel.Funnel.Infrastructure.Seeding;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace JobFunnel.Funnel.Infrastructure.Persistence;

/// <summary>
/// Brings the database to the current schema and seeds the demonstration tenant. Run by the
/// deployment as a step of its own, before the new version of the API starts; the API never
/// migrates at start-up.
/// </summary>
public sealed partial class FunnelDatabase(FunnelConnectionString connectionString, TimeProvider time, ILogger<FunnelDatabase> logger)
{
    // SQL Server 2025, the version the cluster runs.
    private const int CompatibilityLevel = 170;

    public async Task MigrateAsync(CancellationToken cancellationToken)
    {
        // The demonstration tenant's own context, whoever the caller acts for: the seed is written
        // under row-level security like any other write.
        await using var db = new FunnelDbContext(CreateOptions(connectionString.Value, new FixedTenantContext(TenantId.Demonstration)));

        var pending = (await db.Database.GetPendingMigrationsAsync(cancellationToken)).ToList();
        LogApplying(logger, pending.Count, pending);
        await db.Database.MigrateAsync(cancellationToken);

        var added = await DemonstrationSeed.ApplyAsync(db, time.GetUtcNow(), cancellationToken);
        LogSeeded(logger, added);
    }

    internal static DbContextOptions<FunnelDbContext> CreateOptions(string connectionString, ITenantContext tenant)
    {
        var options = new DbContextOptionsBuilder<FunnelDbContext>();
        Configure(options, connectionString, tenant);
        return options.Options;
    }

    internal static void Configure(DbContextOptionsBuilder options, string connectionString, ITenantContext tenant) =>
        options
            .UseSqlServer(connectionString, sql => sql.UseCompatibilityLevel(CompatibilityLevel))
            .AddInterceptors(new TenantSessionInterceptor(tenant));

    [LoggerMessage(Level = LogLevel.Information, Message = "Applying {Count} pending migrations: {Migrations}")]
    private static partial void LogApplying(ILogger logger, int count, IReadOnlyList<string> migrations);

    [LoggerMessage(Level = LogLevel.Information, Message = "Seeded {Count} demonstration opportunities")]
    private static partial void LogSeeded(ILogger logger, int count);
}
