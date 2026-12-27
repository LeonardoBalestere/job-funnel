using JobFunnel.Funnel.Domain.Reminders;

namespace JobFunnel.Funnel.Application.Reminders;

/// <summary>
/// A tenant's Reminder Settings.
/// </summary>
/// <param name="FollowUpDays">The Follow-up Period: days without news after which an Applied or Interview opportunity is due for a follow-up.</param>
/// <param name="NoResponseDays">The No-response Period: days an Applied opportunity may stay without any transition before it is discarded for lack of response.</param>
public sealed record ReminderSettingsView(int FollowUpDays, int NoResponseDays)
{
    public static ReminderSettingsView From(ReminderSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return new(settings.FollowUpDays, settings.NoResponseDays);
    }
}
