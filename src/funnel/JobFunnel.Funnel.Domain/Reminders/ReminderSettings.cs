using JobFunnel.Funnel.Domain.Tenancy;

namespace JobFunnel.Funnel.Domain.Reminders;

/// <summary>
/// How a Tenant wants to be reminded: one per Tenant. A Tenant that never changed them has the
/// defaults.
/// </summary>
public sealed class ReminderSettings
{
    public const int DefaultFollowUpDays = 7;

    public const int DefaultNoResponseDays = 30;

    /// <summary>
    /// The shortest and longest Period, in days, a setting accepts.
    /// </summary>
    public const int MinPeriodDays = 1;

    public const int MaxPeriodDays = 365;

    private ReminderSettings(TenantId tenantId)
    {
        TenantId = tenantId;
        FollowUpDays = DefaultFollowUpDays;
        NoResponseDays = DefaultNoResponseDays;
    }

    // For the persistence layer.
    private ReminderSettings()
    {
    }

    public TenantId TenantId { get; private set; }

    /// <summary>
    /// The Follow-up Period: days without news after which an Opportunity is due for a Follow-up.
    /// </summary>
    public int FollowUpDays { get; private set; }

    /// <summary>
    /// The No-response Period: days an Applied Opportunity may stay without any Transition before
    /// Funnel discards it for lack of response.
    /// </summary>
    public int NoResponseDays { get; private set; }

    /// <summary>
    /// The settings of a Tenant that never changed them.
    /// </summary>
    public static ReminderSettings Default(TenantId tenantId) => new(tenantId);

    public void ChangeFollowUpDays(int days)
    {
        EnsurePeriod(days, "follow-up period");
        FollowUpDays = days;
    }

    public void ChangeNoResponseDays(int days)
    {
        EnsurePeriod(days, "no-response period");
        NoResponseDays = days;
    }

    private static void EnsurePeriod(int days, string name)
    {
        if (days is < MinPeriodDays or > MaxPeriodDays)
        {
            throw new DomainRuleException($"The {name} is between {MinPeriodDays} and {MaxPeriodDays} days, not {days}.");
        }
    }
}
