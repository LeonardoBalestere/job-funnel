using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using JobFunnel.Funnel.Domain.Opportunities;

namespace JobFunnel.Funnel.ServiceTests;

/// <summary>
/// The owner records Follow-ups, and the list says which opportunities are due for one by
/// Funnel's own rule (Funnel rule 6), under the tenant's Follow-up Period.
/// </summary>
public class FollowUpTests(FunnelService service)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static DateTimeOffset DateOf(JsonNode? node) => node!.GetValue<DateTimeOffset>();

    // Applied well over a week ago, so it is due under the default period.
    private static Opportunity AppliedLongAgo(Domain.Tenancy.TenantId tenant)
    {
        var opportunity = Opportunities.Register(tenant);
        opportunity.MoveForward(OpportunityStatus.Applied, Opportunities.Found.AddDays(1), Actor.Owner);
        return opportunity;
    }

    [Fact]
    public async Task The_list_says_an_opportunity_applied_more_than_a_period_ago_is_due_and_since_when()
    {
        var tenant = Opportunities.NewTenant();
        var opportunity = AppliedLongAgo(tenant);
        await service.ArrangeAsync(tenant, opportunity, Opportunities.Register(tenant));
        using var client = service.SignedInAs(tenant);

        var items = await FunnelApi.ListAsync(client);

        var applied = items.Single(item => (string?)item!["id"] == opportunity.Id.ToString())!;
        ((bool?)applied["followUpDue"]).ShouldBe(true);
        DateOf(applied["followUpDueAt"]).ShouldBe(Opportunities.Found.AddDays(8));
        DateOf(applied["statusEnteredAt"]).ShouldBe(Opportunities.Found.AddDays(1));
        var fresh = items.Single(item => (string?)item!["id"] != opportunity.Id.ToString())!;
        ((bool?)fresh["followUpDue"]).ShouldBe(false);
        fresh["followUpDueAt"].ShouldBeNull();
    }

    [Fact]
    public async Task Recording_a_follow_up_restarts_the_period_and_the_opportunity_is_no_longer_due()
    {
        var tenant = Opportunities.NewTenant();
        var opportunity = AppliedLongAgo(tenant);
        await service.ArrangeAsync(tenant, opportunity);
        using var client = service.SignedInAs(tenant);
        var before = DateTimeOffset.UtcNow;

        using var response = await FunnelApi.RecordFollowUpAsync(client, opportunity.Id.ToString());

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var recorded = (await response.Content.ReadFromJsonAsync<JsonObject>(Cancellation))!;
        var followedUp = DateOf(recorded["lastFollowUpAt"]);
        followedUp.ShouldBeGreaterThanOrEqualTo(before);
        DateOf(recorded["followUpDueAt"]).ShouldBe(followedUp.AddDays(7));
        var item = await FunnelApi.FindAsync(client, opportunity.Id.ToString());
        ((bool?)item["followUpDue"]).ShouldBe(false);
        DateOf(item["lastFollowUpAt"]).ShouldBe(followedUp);
        DateOf(item["followUpDueAt"]).ShouldBe(followedUp.AddDays(7));
        ((int?)item["version"]).ShouldBe((int?)recorded["version"]);
        ((string?)item["status"]).ShouldBe("Applied");
        (await FunnelApi.ReadTransitionsAsync(client, opportunity.Id.ToString())).Count.ShouldBe(1);
    }

    [Fact]
    public async Task Editing_notes_does_not_restart_the_period()
    {
        var tenant = Opportunities.NewTenant();
        var opportunity = AppliedLongAgo(tenant);
        await service.ArrangeAsync(tenant, opportunity);
        using var client = service.SignedInAs(tenant);

        using var notes = await FunnelApi.ReplaceNotesAsync(client, opportunity.Id.ToString(), "Recruiter: Ana.");

        notes.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var item = await FunnelApi.FindAsync(client, opportunity.Id.ToString());
        ((bool?)item["followUpDue"]).ShouldBe(true);
        item["lastFollowUpAt"].ShouldBeNull();
    }

    [Fact]
    public async Task A_correction_back_to_applied_keeps_counting_from_when_it_was_applied()
    {
        var tenant = Opportunities.NewTenant();
        var opportunity = AppliedLongAgo(tenant);
        opportunity.MoveForward(OpportunityStatus.Interview, Opportunities.Found.AddDays(2), Actor.Owner);
        await service.ArrangeAsync(tenant, opportunity);
        using var client = service.SignedInAs(tenant);

        var corrected = await FunnelApi.ChangeStatusOrFailAsync(client, opportunity.Id.ToString(), "Applied");

        ((string?)corrected["status"]).ShouldBe("Applied");
        DateOf(corrected["followUpDueAt"]).ShouldBe(Opportunities.Found.AddDays(8));
        ((bool?)corrected["followUpDue"]).ShouldBe(true);
        var item = await FunnelApi.FindAsync(client, opportunity.Id.ToString());
        DateOf(item["followUpDueAt"]).ShouldBe(Opportunities.Found.AddDays(8));
        ((bool?)item["followUpDue"]).ShouldBe(true);
    }

    [Fact]
    public async Task Moving_to_interview_through_the_api_restarts_the_period()
    {
        var tenant = Opportunities.NewTenant();
        var opportunity = AppliedLongAgo(tenant);
        await service.ArrangeAsync(tenant, opportunity);
        using var client = service.SignedInAs(tenant);

        var changed = await FunnelApi.ChangeStatusOrFailAsync(client, opportunity.Id.ToString(), "Interview");

        ((bool?)changed["followUpDue"]).ShouldBe(false);
        DateOf(changed["followUpDueAt"]).ShouldBe(DateOf(changed["statusEnteredAt"]).AddDays(7));
        var item = await FunnelApi.FindAsync(client, opportunity.Id.ToString());
        ((bool?)item["followUpDue"]).ShouldBe(false);
        DateOf(item["followUpDueAt"]).ShouldBe(DateOf(item["statusEnteredAt"]).AddDays(7));
    }

    [Theory]
    [InlineData("ToApply")]
    [InlineData("Offer")]
    public async Task A_follow_up_outside_applied_and_interview_is_refused(string status)
    {
        using var client = service.SignedInAs(Opportunities.NewTenant());
        var opportunity = await FunnelApi.RegisterAsync(client);
        if (status != "ToApply")
        {
            await FunnelApi.ChangeStatusOrFailAsync(client, opportunity, status);
        }

        using var response = await FunnelApi.RecordFollowUpAsync(client, opportunity);

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await FunnelApi.FindAsync(client, opportunity))["lastFollowUpAt"].ShouldBeNull();
    }

    [Fact]
    public async Task A_follow_up_on_an_opportunity_the_tenant_does_not_have_is_not_found()
    {
        var owner = Opportunities.NewTenant();
        var opportunity = AppliedLongAgo(owner);
        await service.ArrangeAsync(owner, opportunity);
        using var other = service.SignedInAs(Opportunities.NewTenant());

        using var response = await FunnelApi.RecordFollowUpAsync(other, opportunity.Id.ToString());

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task The_demonstration_cannot_record_a_follow_up()
    {
        using var anonymous = service.Factory.CreateClient();
        var applied = (await FunnelApi.ListAsync(anonymous)).First(item => (string?)item!["status"] == "Applied")!;

        using var response = await FunnelApi.RecordFollowUpAsync(anonymous, (string)applied["id"]!);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task An_opportunity_stored_before_the_entry_time_was_kept_reads_it_from_its_transitions()
    {
        var tenant = Opportunities.NewTenant();
        var corrected = AppliedLongAgo(tenant);
        corrected.MoveForward(OpportunityStatus.Interview, Opportunities.Found.AddDays(2), Actor.Owner);
        corrected.Correct(OpportunityStatus.Applied, Opportunities.Found.AddDays(3), Actor.Owner);
        var interviewing = AppliedLongAgo(tenant);
        interviewing.MoveForward(OpportunityStatus.Interview, Opportunities.Found.AddDays(4), Actor.Owner);
        var untouched = Opportunities.Register(tenant);
        await service.ArrangeAsync(tenant, corrected, interviewing, untouched);
        await service.ForgetStatusEnteredAtAsync(tenant, corrected, interviewing, untouched);
        using var client = service.SignedInAs(tenant);

        var items = await FunnelApi.ListAsync(client);

        DateTimeOffset EnteredAt(Opportunity o) => DateOf(items.Single(i => (string?)i!["id"] == o.Id.ToString())!["statusEnteredAt"]);
        EnteredAt(corrected).ShouldBe(Opportunities.Found.AddDays(1));
        EnteredAt(interviewing).ShouldBe(Opportunities.Found.AddDays(4));
        EnteredAt(untouched).ShouldBe(Opportunities.Found);

        // Writing through the aggregate keeps reading it the same way.
        using var followUp = await FunnelApi.RecordFollowUpAsync(client, corrected.Id.ToString());
        followUp.StatusCode.ShouldBe(HttpStatusCode.OK);
        DateOf((await FunnelApi.FindAsync(client, corrected.Id.ToString()))["statusEnteredAt"]).ShouldBe(Opportunities.Found.AddDays(1));
    }
}
