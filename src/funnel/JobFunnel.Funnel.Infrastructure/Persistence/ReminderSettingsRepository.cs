using JobFunnel.Funnel.Application.Reminders;
using JobFunnel.Funnel.Application.Tenancy;
using JobFunnel.Funnel.Domain.Reminders;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace JobFunnel.Funnel.Infrastructure.Persistence;

/// <summary>
/// Reminder Settings through EF Core, under row-level security like every other table. A tenant
/// has no row until it first changes its settings.
/// </summary>
internal sealed class ReminderSettingsRepository(FunnelDbContext db, ITenantContext tenant) : IReminderSettingsRepository
{
    public async Task<ReminderSettings> GetAsync(CancellationToken cancellationToken) =>
        await db.ReminderSettings.SingleOrDefaultAsync(cancellationToken)
        ?? ReminderSettings.Default(tenant.TenantId);

    // The settings are replaced as a whole, so the last write wins; a first save that loses the
    // race to store the tenant's row is written over the row the other one stored.
    public async Task SaveAsync(ReminderSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (db.Entry(settings).State == EntityState.Detached)
        {
            db.ReminderSettings.Add(settings);
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is SqlException { Number: 2627 })
        {
            db.Entry(settings).State = EntityState.Modified;
            await db.SaveChangesAsync(cancellationToken);
        }
    }
}
