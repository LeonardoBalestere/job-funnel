using JobFunnel.Funnel.Domain.Opportunities;
using JobFunnel.Funnel.Domain.Reminders;
using Microsoft.EntityFrameworkCore;

namespace JobFunnel.Funnel.Infrastructure.Persistence;

/// <summary>
/// Funnel's SQL Server database, for writes. Every connection it opens is bound to one tenant by
/// <see cref="TenantSessionInterceptor"/>, and the database's row-level security shows and accepts
/// only that tenant's rows; reads through Dapper go through the same connection.
/// </summary>
public sealed class FunnelDbContext(DbContextOptions<FunnelDbContext> options) : DbContext(options)
{
    public const string Schema = "funnel";

    public DbSet<Opportunity> Opportunities => Set<Opportunity>();

    public DbSet<ReminderSettings> ReminderSettings => Set<ReminderSettings>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(FunnelDbContext).Assembly);
    }
}
