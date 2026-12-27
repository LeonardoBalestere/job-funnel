using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using JobFunnel.Funnel.Domain.Opportunities;

namespace JobFunnel.Funnel.ServiceTests;

/// <summary>
/// Each tenant has Reminder Settings of its own; the demonstration's are read-only.
/// </summary>
public class ReminderSettingsTests(FunnelService service)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_tenant_that_never_changed_its_settings_has_a_follow_up_period_of_a_week()
    {
        using var client = service.SignedInAs(Opportunities.NewTenant());

        var settings = await FunnelApi.ReadReminderSettingsAsync(client);

        ((int?)settings["followUpDays"]).ShouldBe(7);
        ((int?)settings["noResponseDays"]).ShouldBe(30);
    }

    [Fact]
    public async Task The_owner_changes_the_no_response_period()
    {
        using var client = service.SignedInAs(Opportunities.NewTenant());

        using var response = await FunnelApi.ReplaceReminderSettingsAsync(client, new JsonObject { ["followUpDays"] = 7, ["noResponseDays"] = 45 });

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var settings = await FunnelApi.ReadReminderSettingsAsync(client);
        ((int?)settings["noResponseDays"]).ShouldBe(45);
        ((int?)settings["followUpDays"]).ShouldBe(7);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(366)]
    public async Task A_no_response_period_outside_a_day_to_a_year_is_refused(int days)
    {
        using var client = service.SignedInAs(Opportunities.NewTenant());

        using var response = await FunnelApi.ReplaceReminderSettingsAsync(client, new JsonObject { ["followUpDays"] = 7, ["noResponseDays"] = days });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.Content.ReadFromJsonAsync<JsonObject>(Cancellation))!["errors"]!.AsObject().ShouldContainKey("noResponseDays");
        ((int?)(await FunnelApi.ReadReminderSettingsAsync(client))["noResponseDays"]).ShouldBe(30);
    }

    [Fact]
    public async Task The_owner_changes_the_follow_up_period_and_the_due_flags_follow()
    {
        var tenant = Opportunities.NewTenant();
        var opportunity = Opportunities.Register(tenant);
        var applied = DateTimeOffset.UtcNow.AddDays(-10);
        opportunity.MoveForward(OpportunityStatus.Applied, applied, Actor.Owner);
        await service.ArrangeAsync(tenant, opportunity);
        using var client = service.SignedInAs(tenant);
        ((bool?)(await FunnelApi.FindAsync(client, opportunity.Id.ToString()))["followUpDue"]).ShouldBe(true);

        using var response = await FunnelApi.ReplaceReminderSettingsAsync(client, new JsonObject { ["followUpDays"] = 14, ["noResponseDays"] = 30 });

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        ((int?)(await response.Content.ReadFromJsonAsync<JsonObject>(Cancellation))!["followUpDays"]).ShouldBe(14);
        ((int?)(await FunnelApi.ReadReminderSettingsAsync(client))["followUpDays"]).ShouldBe(14);
        var item = await FunnelApi.FindAsync(client, opportunity.Id.ToString());
        ((bool?)item["followUpDue"]).ShouldBe(false);
        item["followUpDueAt"]!.GetValue<DateTimeOffset>().ShouldBe(applied.AddDays(14), TimeSpan.FromMilliseconds(1));
    }

    [Fact]
    public async Task Changing_the_settings_again_replaces_them()
    {
        using var client = service.SignedInAs(Opportunities.NewTenant());
        using var first = await FunnelApi.ReplaceReminderSettingsAsync(client, new JsonObject { ["followUpDays"] = 14, ["noResponseDays"] = 30 });

        using var second = await FunnelApi.ReplaceReminderSettingsAsync(client, new JsonObject { ["followUpDays"] = 3, ["noResponseDays"] = 30 });

        second.StatusCode.ShouldBe(HttpStatusCode.OK);
        ((int?)(await FunnelApi.ReadReminderSettingsAsync(client))["followUpDays"]).ShouldBe(3);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(366)]
    public async Task A_period_outside_a_day_to_a_year_is_refused(int days)
    {
        using var client = service.SignedInAs(Opportunities.NewTenant());

        using var response = await FunnelApi.ReplaceReminderSettingsAsync(client, new JsonObject { ["followUpDays"] = days, ["noResponseDays"] = 30 });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var problem = (await response.Content.ReadFromJsonAsync<JsonObject>(Cancellation))!;
        problem["errors"]!.AsObject().ShouldContainKey("followUpDays");
        ((int?)(await FunnelApi.ReadReminderSettingsAsync(client))["followUpDays"]).ShouldBe(7);
    }

    [Fact]
    public async Task Both_periods_are_required()
    {
        using var client = service.SignedInAs(Opportunities.NewTenant());

        using var response = await FunnelApi.ReplaceReminderSettingsAsync(client, []);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var errors = (await response.Content.ReadFromJsonAsync<JsonObject>(Cancellation))!["errors"]!.AsObject();
        errors.Select(e => e.Key).ShouldBe(["followUpDays", "noResponseDays"], ignoreOrder: true);
    }

    [Fact]
    public async Task One_tenants_settings_do_not_change_anothers()
    {
        using var owner = service.SignedInAs(Opportunities.NewTenant());
        using var other = service.SignedInAs(Opportunities.NewTenant());

        using var response = await FunnelApi.ReplaceReminderSettingsAsync(owner, new JsonObject { ["followUpDays"] = 21, ["noResponseDays"] = 30 });

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        ((int?)(await FunnelApi.ReadReminderSettingsAsync(other))["followUpDays"]).ShouldBe(7);
        using var anonymous = service.Factory.CreateClient();
        ((int?)(await FunnelApi.ReadReminderSettingsAsync(anonymous))["followUpDays"]).ShouldBe(7);
    }

    [Fact]
    public async Task The_demonstration_reads_its_own_settings_and_cannot_change_them()
    {
        using var anonymous = service.Factory.CreateClient();

        var settings = await FunnelApi.ReadReminderSettingsAsync(anonymous);
        using var response = await FunnelApi.ReplaceReminderSettingsAsync(anonymous, new JsonObject { ["followUpDays"] = 1, ["noResponseDays"] = 30 });

        ((int?)settings["followUpDays"]).ShouldBe(7);
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }
}
