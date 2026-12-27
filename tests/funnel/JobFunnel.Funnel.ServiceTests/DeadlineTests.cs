using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using JobFunnel.Funnel.Domain.Opportunities;
using JobFunnel.Funnel.Domain.Tenancy;

namespace JobFunnel.Funnel.ServiceTests;

/// <summary>
/// Processing the deadlines discards the opportunities that got no response within the
/// No-response Period (Funnel rule 7).
/// </summary>
public class DeadlineTests(FunnelService service)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static Opportunity AppliedDaysAgo(TenantId tenant, int days)
    {
        var opportunity = Opportunities.Register(tenant, at: DateTimeOffset.UtcNow.AddDays(-days - 1));
        opportunity.MoveForward(OpportunityStatus.Applied, DateTimeOffset.UtcNow.AddDays(-days), Actor.Owner);
        return opportunity;
    }

    private static async Task<IReadOnlyList<string>> ProcessOrFailAsync(HttpClient client)
    {
        using var response = await FunnelApi.ProcessDeadlinesAsync(client);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var body = (await response.Content.ReadFromJsonAsync<JsonObject>(Cancellation))!;
        return [.. body["discarded"]!.AsArray().Select(id => (string)id!)];
    }

    [Fact]
    public async Task Processing_discards_exactly_the_opportunities_past_the_period_as_the_system()
    {
        var tenant = Opportunities.NewTenant();
        var stale = AppliedDaysAgo(tenant, 31);
        var recent = AppliedDaysAgo(tenant, 29);
        var interview = AppliedDaysAgo(tenant, 60);
        interview.MoveForward(OpportunityStatus.Interview, DateTimeOffset.UtcNow.AddDays(-50), Actor.Owner);
        var untouched = Opportunities.Register(tenant, at: DateTimeOffset.UtcNow.AddDays(-90));
        await service.ArrangeAsync(tenant, stale, recent, interview, untouched);
        using var client = service.SignedInAs(tenant);

        var discarded = await ProcessOrFailAsync(client);

        discarded.ShouldBe([stale.Id.ToString()]);
        var items = await FunnelApi.ListAsync(client);
        string? StatusOf(Opportunity o) => (string?)items.Single(i => (string?)i!["id"] == o.Id.ToString())!["status"];
        StatusOf(stale).ShouldBe("Discarded");
        StatusOf(recent).ShouldBe("Applied");
        StatusOf(interview).ShouldBe("Interview");
        StatusOf(untouched).ShouldBe("New");
        var discard = (await FunnelApi.ReadTransitionsAsync(client, stale.Id.ToString()))[^1]!;
        ((string?)discard["toStatus"]).ShouldBe("Discarded");
        ((string?)discard["discardReason"]).ShouldBe("NoResponse");
        ((string?)discard["actor"]).ShouldBe("System");
    }

    [Fact]
    public async Task Processing_again_discards_nothing_more()
    {
        var tenant = Opportunities.NewTenant();
        var stale = AppliedDaysAgo(tenant, 40);
        await service.ArrangeAsync(tenant, stale);
        using var client = service.SignedInAs(tenant);
        (await ProcessOrFailAsync(client)).Count.ShouldBe(1);

        var again = await ProcessOrFailAsync(client);

        again.ShouldBeEmpty();
        (await FunnelApi.ReadTransitionsAsync(client, stale.Id.ToString())).Count.ShouldBe(2);
    }

    [Fact]
    public async Task The_tenants_no_response_period_decides()
    {
        var tenant = Opportunities.NewTenant();
        var opportunity = AppliedDaysAgo(tenant, 12);
        await service.ArrangeAsync(tenant, opportunity);
        using var client = service.SignedInAs(tenant);
        (await ProcessOrFailAsync(client)).ShouldBeEmpty();
        using var changed = await FunnelApi.ReplaceReminderSettingsAsync(client, new JsonObject { ["followUpDays"] = 7, ["noResponseDays"] = 10 });
        changed.StatusCode.ShouldBe(HttpStatusCode.OK);

        var discarded = await ProcessOrFailAsync(client);

        discarded.ShouldBe([opportunity.Id.ToString()]);
    }

    [Fact]
    public async Task A_system_discard_is_reopened_to_applied()
    {
        var tenant = Opportunities.NewTenant();
        var stale = AppliedDaysAgo(tenant, 31);
        await service.ArrangeAsync(tenant, stale);
        using var client = service.SignedInAs(tenant);
        await ProcessOrFailAsync(client);

        var reopened = await FunnelApi.ChangeStatusOrFailAsync(client, stale.Id.ToString(), "Applied");

        ((string?)reopened["status"]).ShouldBe("Applied");
        reopened["discardReason"].ShouldBeNull();
        (await ProcessOrFailAsync(client)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Processing_touches_only_the_callers_tenant()
    {
        var other = Opportunities.NewTenant();
        var othersStale = AppliedDaysAgo(other, 40);
        await service.ArrangeAsync(other, othersStale);
        using var client = service.SignedInAs(Opportunities.NewTenant());

        (await ProcessOrFailAsync(client)).ShouldBeEmpty();

        using var owner = service.SignedInAs(other);
        ((string?)(await FunnelApi.FindAsync(owner, othersStale.Id.ToString()))["status"]).ShouldBe("Applied");
    }

    [Fact]
    public async Task The_demonstration_never_processes_its_deadlines()
    {
        using var anonymous = service.Factory.CreateClient();
        var before = await FunnelApi.ListAsync(anonymous);

        using var refused = await FunnelApi.ProcessDeadlinesAsync(anonymous);

        refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await FunnelApi.ListAsync(anonymous)).Select(i => (string?)i!["status"]).ShouldBe(before.Select(i => (string?)i!["status"]));
    }
}
