using JobFunnel.Funnel.Domain.Reminders;

namespace JobFunnel.Funnel.Application.Reminders;

/// <summary>
/// The current tenant's Reminder Settings, loaded and saved.
/// </summary>
public interface IReminderSettingsRepository
{
    /// <summary>
    /// The tenant's settings, or the defaults when it never changed them.
    /// </summary>
    Task<ReminderSettings> GetAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Saves the settings <see cref="GetAsync"/> returned, storing them the first time they change.
    /// </summary>
    Task SaveAsync(ReminderSettings settings, CancellationToken cancellationToken);
}
