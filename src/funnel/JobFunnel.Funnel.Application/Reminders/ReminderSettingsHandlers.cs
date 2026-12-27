using JobFunnel.Funnel.Domain;

namespace JobFunnel.Funnel.Application.Reminders;

/// <summary>
/// The owner replaces the current tenant's Reminder Settings as a whole.
/// </summary>
public sealed record ChangeReminderSettings(int FollowUpDays, int NoResponseDays);

/// <summary>
/// How a <see cref="ChangeReminderSettings"/> ended.
/// </summary>
public abstract record ReminderSettingsChange
{
    private ReminderSettingsChange()
    {
    }

    public sealed record Changed(ReminderSettingsView Settings) : ReminderSettingsChange;

    /// <summary>
    /// A value is outside what the settings accept; nothing changed.
    /// </summary>
    public sealed record RuleBroken(string Field, string Reason) : ReminderSettingsChange;
}

public sealed class ReadReminderSettingsHandler(IReminderSettingsRepository settings)
{
    public async Task<ReminderSettingsView> HandleAsync(CancellationToken cancellationToken) =>
        ReminderSettingsView.From(await settings.GetAsync(cancellationToken));
}

public sealed class ChangeReminderSettingsHandler(IReminderSettingsRepository repository)
{
    public async Task<ReminderSettingsChange> HandleAsync(ChangeReminderSettings command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var settings = await repository.GetAsync(cancellationToken);
        try
        {
            settings.ChangeFollowUpDays(command.FollowUpDays);
        }
        catch (DomainRuleException broken)
        {
            return new ReminderSettingsChange.RuleBroken("followUpDays", broken.Message);
        }

        try
        {
            settings.ChangeNoResponseDays(command.NoResponseDays);
        }
        catch (DomainRuleException broken)
        {
            return new ReminderSettingsChange.RuleBroken("noResponseDays", broken.Message);
        }

        await repository.SaveAsync(settings, cancellationToken);
        return new ReminderSettingsChange.Changed(ReminderSettingsView.From(settings));
    }
}
