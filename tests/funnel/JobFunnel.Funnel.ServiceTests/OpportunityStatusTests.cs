using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace JobFunnel.Funnel.ServiceTests;

/// <summary>
/// The owner moves an opportunity forward, skipping stages when reality did, accepts it or
/// discards it with a reason, corrects a wrong click by moving it back, reopens it, and reads its
/// history of transitions.
/// </summary>
public class OpportunityStatusTests(FunnelService service)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_owner_moves_an_opportunity_forward_skipping_statuses()
    {
        using var client = service.SignedInAs(Opportunities.NewTenant());
        var opportunity = await FunnelApi.RegisterAsync(client);

        var changed = await FunnelApi.ChangeStatusOrFailAsync(client, opportunity, "Interview");

        ((string?)changed["status"]).ShouldBe("Interview");
        changed["discardReason"].ShouldBeNull();
        changed["appliedAt"].ShouldNotBeNull();
        var item = await FunnelApi.FindAsync(client, opportunity);
        ((string?)item["status"]).ShouldBe("Interview");
        ((string?)item["appliedAt"]).ShouldBe((string?)changed["appliedAt"]);
        ((int)item["version"]!).ShouldBe((int)changed["version"]!);
    }

    [Fact]
    public async Task The_owner_accepts_an_offer()
    {
        using var client = service.SignedInAs(Opportunities.NewTenant());
        var opportunity = await FunnelApi.RegisterAsync(client);
        await FunnelApi.ChangeStatusOrFailAsync(client, opportunity, "Offer");

        var changed = await FunnelApi.ChangeStatusOrFailAsync(client, opportunity, "Accepted");

        ((string?)changed["status"]).ShouldBe("Accepted");
        ((string?)(await FunnelApi.FindAsync(client, opportunity))["status"]).ShouldBe("Accepted");
    }

    [Fact]
    public async Task The_owner_discards_an_opportunity_with_a_reason()
    {
        using var client = service.SignedInAs(Opportunities.NewTenant());
        var opportunity = await FunnelApi.RegisterAsync(client);

        var changed = await FunnelApi.ChangeStatusOrFailAsync(client, opportunity, "Discarded", "NotInterested");

        ((string?)changed["status"]).ShouldBe("Discarded");
        ((string?)changed["discardReason"]).ShouldBe("NotInterested");
        var item = await FunnelApi.FindAsync(client, opportunity);
        ((string?)item["status"]).ShouldBe("Discarded");
        ((string?)item["discardReason"]).ShouldBe("NotInterested");
        item["appliedAt"].ShouldBeNull();
    }

    [Theory]
    [InlineData("Discarded", null)]
    [InlineData("Applied", "NoResponse")]
    [InlineData("Discarded", "Bored")]
    [InlineData("Hired", null)]
    public async Task A_discard_reason_is_required_to_discard_and_refused_otherwise(string status, string? discardReason)
    {
        using var client = service.SignedInAs(Opportunities.NewTenant());
        var opportunity = await FunnelApi.RegisterAsync(client);
        var before = await FunnelApi.FindAsync(client, opportunity);

        using var response = await FunnelApi.ChangeStatusAsync(client, opportunity, status, (int)before["version"]!, discardReason);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
        var after = await FunnelApi.FindAsync(client, opportunity);
        ((string?)after["status"]).ShouldBe("ToApply");
        after["discardReason"].ShouldBeNull();
        (await FunnelApi.ReadTransitionsAsync(client, opportunity)).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("{\"status\": \"Applied\"}")]
    [InlineData("{\"status\": \"Applied\", \"version\": 0}")]
    [InlineData("{\"version\": 1}")]
    public async Task A_status_change_names_a_status_and_the_version_it_was_decided_on(string body)
    {
        using var client = service.SignedInAs(Opportunities.NewTenant());
        var opportunity = await FunnelApi.RegisterAsync(client);
        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");

        using var response = await client.PostAsync(FunnelApi.TransitionsOf(opportunity), content, Cancellation);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        ((string?)(await FunnelApi.FindAsync(client, opportunity))["status"]).ShouldBe("ToApply");
    }

    [Fact]
    public async Task The_application_date_is_set_on_first_reaching_applied_and_kept_moving_forward_and_discarding()
    {
        using var client = service.SignedInAs(Opportunities.NewTenant());
        var opportunity = await FunnelApi.RegisterAsync(client);

        var applied = await FunnelApi.ChangeStatusOrFailAsync(client, opportunity, "Applied");
        var interview = await FunnelApi.ChangeStatusOrFailAsync(client, opportunity, "Interview");
        var discarded = await FunnelApi.ChangeStatusOrFailAsync(client, opportunity, "Discarded", "RejectedByCompany");

        applied["appliedAt"].ShouldNotBeNull();
        ((string?)interview["appliedAt"]).ShouldBe((string?)applied["appliedAt"]);
        ((string?)discarded["appliedAt"]).ShouldBe((string?)applied["appliedAt"]);
        ((string?)(await FunnelApi.FindAsync(client, opportunity))["appliedAt"]).ShouldBe((string?)applied["appliedAt"]);
    }

    [Fact]
    public async Task The_history_lists_each_transition_in_order_with_its_date_and_actor()
    {
        using var client = service.SignedInAs(Opportunities.NewTenant());
        var opportunity = await FunnelApi.RegisterAsync(client);
        var start = DateTimeOffset.UtcNow.AddMinutes(-1);
        await FunnelApi.ChangeStatusOrFailAsync(client, opportunity, "Applied");
        await FunnelApi.ChangeStatusOrFailAsync(client, opportunity, "Offer");
        await FunnelApi.ChangeStatusOrFailAsync(client, opportunity, "Discarded", "OfferDeclined");

        var transitions = await FunnelApi.ReadTransitionsAsync(client, opportunity);

        transitions.Select(t => ((string?)t!["fromStatus"], (string?)t["toStatus"], (string?)t["discardReason"], (string?)t["actor"], (bool)t["voided"]!))
            .ShouldBe(
            [
                ("ToApply", "Applied", null, "Owner", false),
                ("Applied", "Offer", null, "Owner", false),
                ("Offer", "Discarded", "OfferDeclined", "Owner", false),
            ]);
        var dates = transitions.Select(t => DateTimeOffset.Parse((string)t!["occurredAt"]!, System.Globalization.CultureInfo.InvariantCulture)).ToList();
        dates.ShouldAllBe(date => date >= start && date <= DateTimeOffset.UtcNow);
        dates.ShouldBeInOrder();
    }

    [Fact]
    public async Task A_new_opportunity_has_no_transitions()
    {
        using var client = service.SignedInAs(Opportunities.NewTenant());
        var opportunity = await FunnelApi.RegisterAsync(client);

        (await FunnelApi.ReadTransitionsAsync(client, opportunity)).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_change_to_the_current_status_is_refused()
    {
        using var client = service.SignedInAs(Opportunities.NewTenant());
        var opportunity = await FunnelApi.RegisterAsync(client);
        var before = await FunnelApi.FindAsync(client, opportunity);

        using var response = await FunnelApi.ChangeStatusAsync(client, opportunity, "ToApply", (int)before["version"]!);

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
        (await FunnelApi.ReadTransitionsAsync(client, opportunity)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Moving_back_is_a_correction_that_voids_the_transitions_it_undoes()
    {
        using var client = service.SignedInAs(Opportunities.NewTenant());
        var opportunity = await FunnelApi.RegisterAsync(client);
        var applied = await FunnelApi.ChangeStatusOrFailAsync(client, opportunity, "Applied");
        await FunnelApi.ChangeStatusOrFailAsync(client, opportunity, "Offer");

        var corrected = await FunnelApi.ChangeStatusOrFailAsync(client, opportunity, "Applied");

        ((string?)corrected["status"]).ShouldBe("Applied");
        ((string?)corrected["appliedAt"]).ShouldBe((string?)applied["appliedAt"]);
        var item = await FunnelApi.FindAsync(client, opportunity);
        ((string?)item["status"]).ShouldBe("Applied");
        ((int)item["version"]!).ShouldBe((int)corrected["version"]!);
        (await FunnelApi.ReadTransitionsAsync(client, opportunity))
            .Select(t => ((string?)t!["fromStatus"], (string?)t["toStatus"], (bool)t["voided"]!))
            .ShouldBe(
            [
                ("ToApply", "Applied", false),
                ("Applied", "Offer", true),
                ("Offer", "Applied", false),
            ]);
    }

    [Fact]
    public async Task A_correction_to_before_applied_clears_the_application_date()
    {
        using var client = service.SignedInAs(Opportunities.NewTenant());
        var opportunity = await FunnelApi.RegisterAsync(client);
        await FunnelApi.ChangeStatusOrFailAsync(client, opportunity, "Applied");

        var corrected = await FunnelApi.ChangeStatusOrFailAsync(client, opportunity, "ToApply");

        corrected["appliedAt"].ShouldBeNull();
        (await FunnelApi.FindAsync(client, opportunity))["appliedAt"].ShouldBeNull();
        (await FunnelApi.ReadTransitionsAsync(client, opportunity))
            .Select(t => ((string?)t!["toStatus"], (bool)t["voided"]!))
            .ShouldBe([("Applied", true), ("ToApply", false)]);
    }

    [Fact]
    public async Task Reopening_returns_a_discarded_opportunity_to_its_status_before_and_clears_the_reason()
    {
        using var client = service.SignedInAs(Opportunities.NewTenant());
        var opportunity = await FunnelApi.RegisterAsync(client);
        await FunnelApi.ChangeStatusOrFailAsync(client, opportunity, "Interview");
        await FunnelApi.ChangeStatusOrFailAsync(client, opportunity, "Discarded", "RejectedByCompany");

        var reopened = await FunnelApi.ChangeStatusOrFailAsync(client, opportunity, "Interview");

        ((string?)reopened["status"]).ShouldBe("Interview");
        reopened["discardReason"].ShouldBeNull();
        var item = await FunnelApi.FindAsync(client, opportunity);
        ((string?)item["status"]).ShouldBe("Interview");
        item["discardReason"].ShouldBeNull();
        (await FunnelApi.ReadTransitionsAsync(client, opportunity))
            .Select(t => ((string?)t!["fromStatus"], (string?)t["toStatus"], (string?)t["discardReason"], (bool)t["voided"]!))
            .ShouldBe(
            [
                ("ToApply", "Interview", null, false),
                ("Interview", "Discarded", "RejectedByCompany", false),
                ("Discarded", "Interview", null, false),
            ]);
    }

    [Theory]
    [InlineData("Applied")]
    [InlineData("Offer")]
    public async Task A_discarded_opportunity_is_reopened_only_to_its_status_before(string status)
    {
        using var client = service.SignedInAs(Opportunities.NewTenant());
        var opportunity = await FunnelApi.RegisterAsync(client);
        await FunnelApi.ChangeStatusOrFailAsync(client, opportunity, "Interview");
        var discarded = await FunnelApi.ChangeStatusOrFailAsync(client, opportunity, "Discarded", "NoResponse");

        using var response = await FunnelApi.ChangeStatusAsync(client, opportunity, status, (int)discarded["version"]!);

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
        var item = await FunnelApi.FindAsync(client, opportunity);
        ((string?)item["status"]).ShouldBe("Discarded");
        ((string?)item["discardReason"]).ShouldBe("NoResponse");
        (await FunnelApi.ReadTransitionsAsync(client, opportunity)).Count.ShouldBe(2);
    }

    [Fact]
    public async Task A_discarded_opportunity_is_not_discarded_again()
    {
        using var client = service.SignedInAs(Opportunities.NewTenant());
        var opportunity = await FunnelApi.RegisterAsync(client);
        var discarded = await FunnelApi.ChangeStatusOrFailAsync(client, opportunity, "Discarded", "PostingClosed");

        using var response = await FunnelApi.ChangeStatusAsync(client, opportunity, "Discarded", (int)discarded["version"]!, "Duplicate");

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        ((string?)(await FunnelApi.FindAsync(client, opportunity))["discardReason"]).ShouldBe("PostingClosed");
    }

    [Fact]
    public async Task A_change_decided_on_a_stale_version_is_rejected()
    {
        using var client = service.SignedInAs(Opportunities.NewTenant());
        var opportunity = await FunnelApi.RegisterAsync(client);
        var seen = (int)(await FunnelApi.FindAsync(client, opportunity))["version"]!;
        await FunnelApi.ChangeStatusOrFailAsync(client, opportunity, "Applied");

        using var response = await FunnelApi.ChangeStatusAsync(client, opportunity, "Discarded", seen, "NotInterested");

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
        ((string?)(await FunnelApi.FindAsync(client, opportunity))["status"]).ShouldBe("Applied");
        (await FunnelApi.ReadTransitionsAsync(client, opportunity)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task Of_concurrent_changes_decided_on_the_same_version_one_wins_and_the_others_are_rejected()
    {
        using var client = service.SignedInAs(Opportunities.NewTenant());
        var opportunity = await FunnelApi.RegisterAsync(client);
        // Warmed up, so the requests race to the database instead of queueing behind start-up.
        await FunnelApi.ReadTransitionsAsync(client, opportunity);
        var version = (int)(await FunnelApi.FindAsync(client, opportunity))["version"]!;

        string[] statuses = ["Applied", "Interview", "Offer", "Accepted", "Applied", "Interview", "Offer", "Accepted"];
        var responses = await Task.WhenAll(statuses.Select(status => FunnelApi.ChangeStatusAsync(client, opportunity, status, version)));

        try
        {
            responses.Count(r => r.StatusCode == HttpStatusCode.OK).ShouldBe(1);
            responses.Count(r => r.StatusCode == HttpStatusCode.Conflict).ShouldBe(statuses.Length - 1);
            (await FunnelApi.ReadTransitionsAsync(client, opportunity)).ShouldHaveSingleItem();
        }
        finally
        {
            foreach (var response in responses)
            {
                response.Dispose();
            }
        }
    }

    [Fact]
    public async Task An_opportunity_the_tenant_does_not_have_is_not_found()
    {
        using var owner = service.SignedInAs(Opportunities.NewTenant());
        var others = await FunnelApi.RegisterAsync(owner);
        using var client = service.SignedInAs(Opportunities.NewTenant());

        foreach (var opportunity in new[] { others, Guid.NewGuid().ToString() })
        {
            using var change = await FunnelApi.ChangeStatusAsync(client, opportunity, "Applied", 1);
            using var history = await client.GetAsync(FunnelApi.TransitionsOf(opportunity), Cancellation);

            change.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            history.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }

        ((string?)(await FunnelApi.FindAsync(owner, others))["status"]).ShouldBe("ToApply");
    }

    [Fact]
    public async Task A_visitor_reads_the_demonstrations_history_but_cannot_change_statuses()
    {
        using var client = service.Factory.CreateClient();
        var list = await client.GetFromJsonAsync<JsonObject>("/v1/opportunities?status=Applied", Cancellation);
        var item = list!["items"]!.AsArray()[0]!;
        var opportunity = (string)item["id"]!;
        var before = await FunnelApi.ReadTransitionsAsync(client, opportunity);

        using var response = await FunnelApi.ChangeStatusAsync(client, opportunity, "Discarded", (int)item["version"]!, "NotInterested");

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        before.ShouldNotBeEmpty();
        (await FunnelApi.ReadTransitionsAsync(client, opportunity)).ToJsonString().ShouldBe(before.ToJsonString());
        ((string?)(await FunnelApi.FindAsync(client, opportunity))["status"]).ShouldBe("Applied");
    }
}
