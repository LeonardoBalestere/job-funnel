using JobFunnel.Funnel.Domain.Reminders;

namespace JobFunnel.Funnel.Application.Reminders;

/// <summary>
/// A tenant's Reminder Settings.
/// </summary>
/// <param name="FollowUpDays">The Follow-up Period: days without news after which an Applied or Interview opportunity is due for a follow-up.</param>
public sealed record ReminderSettingsView(int FollowUpDays)
{
    public static ReminderSettingsView From(ReminderSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return new(settings.FollowUpDays);
    }
}
