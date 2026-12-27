using JobFunnel.Funnel.Domain;
using JobFunnel.Funnel.Domain.Reminders;
using JobFunnel.Funnel.Domain.Tenancy;

namespace JobFunnel.Funnel.UnitTests.Reminders;

public class ReminderSettingsTests
{
    [Fact]
    public void A_tenant_that_never_changed_its_settings_has_a_follow_up_period_of_a_week()
    {
        ReminderSettings.Default(TenantId.Demonstration).FollowUpDays.ShouldBe(7);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(14)]
    [InlineData(365)]
    public void The_follow_up_period_changes_to_any_number_of_days_up_to_a_year(int days)
    {
        var settings = ReminderSettings.Default(TenantId.Demonstration);

        settings.ChangeFollowUpDays(days);

        settings.FollowUpDays.ShouldBe(days);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    [InlineData(366)]
    public void A_follow_up_period_outside_a_day_to_a_year_is_refused(int days)
    {
        var settings = ReminderSettings.Default(TenantId.Demonstration);

        Should.Throw<DomainRuleException>(() => settings.ChangeFollowUpDays(days));
        settings.FollowUpDays.ShouldBe(7);
    }
}
