using JobFunnel.Funnel.Domain.Opportunities;
using JobFunnel.Funnel.Domain.Reminders;
using JobFunnel.Funnel.Infrastructure.Messaging;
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

    internal DbSet<OutboxMessage> Outbox => Set<OutboxMessage>();

    internal DbSet<ProcessedEvent> ProcessedEvents => Set<ProcessedEvent>();

    /// <summary>
    /// Saves, and writes the status changes of the Opportunities being saved to the outbox in the
    /// same transaction, so an event is published if and only if its change was stored.
    /// </summary>
    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        var changed = AddStatusChangesToOutbox();
        var saved = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        TakeStatusChanges(changed);
        return saved;
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        var changed = AddStatusChangesToOutbox();
        var saved = base.SaveChanges(acceptAllChangesOnSuccess);
        TakeStatusChanges(changed);
        return saved;
    }

    private List<Opportunity> AddStatusChangesToOutbox()
    {
        var changed = ChangeTracker.Entries<Opportunity>()
            .Where(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Unchanged)
            .Select(entry => entry.Entity)
            .Where(opportunity => opportunity.StatusChanges.Count > 0)
            .ToList();
        Outbox.AddRange(changed.SelectMany(opportunity => opportunity.StatusChanges).Select(EventMessages.ToOutboxMessage));
        return changed;
    }

    // Only once they are stored, so a save that fails, and is retried, writes them again.
    private static void TakeStatusChanges(List<Opportunity> changed)
    {
        foreach (var opportunity in changed)
        {
            opportunity.TakeStatusChanges();
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(FunnelDbContext).Assembly);
    }
}
