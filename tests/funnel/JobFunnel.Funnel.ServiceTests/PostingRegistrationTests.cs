using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace JobFunnel.Funnel.ServiceTests;

/// <summary>
/// Until Catalog exists, the owner registers postings through Funnel's provisional endpoint.
/// </summary>
public class PostingRegistrationTests(FunnelService service)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_posting_added_by_hand_enters_the_funnel_as_to_apply_with_its_posting_snapshot()
    {
        using var client = service.SignedInAs(Opportunities.NewTenant());
        var posting = Postings.Manual();

        using var response = await client.PostAsJsonAsync(FunnelApi.OpportunitiesUri, posting, Cancellation);

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var registered = await response.Content.ReadFromJsonAsync<JsonObject>(Cancellation);
        var item = (await FunnelApi.ListAsync(client)).ShouldHaveSingleItem()!;
        ((string?)item["id"]).ShouldBe((string?)registered!["id"]);
        ((string?)item["postingId"]).ShouldBe((string?)posting["postingId"]);
        ((string?)item["status"]).ShouldBe("ToApply");
        ((string?)item["title"]).ShouldBe("Backend Engineer, Integrations");
        ((string?)item["company"]).ShouldBe("Fictitious Ltd");
        ((string?)item["url"]).ShouldBe("https://jobs.example/fictitious/backend-engineer-integrations");
        ((string?)item["location"]).ShouldBe("Porto, Portugal");
        ((string?)item["workMode"]).ShouldBe("Hybrid");
        ((string?)item["level"]).ShouldBe("Senior");
        ((bool?)item["international"]).ShouldBe(true);
        ((string?)item["salaryText"]).ShouldBe("EUR 70k");
        ((string?)item["channel"]).ShouldBe("Referral");
        ((string?)item["origin"]).ShouldBe("Manual");
        item["fitScore"].ShouldBeNull();
        ((string?)item["publishedAt"]).ShouldBe("2026-11-20");
        item["terms"]!.AsArray().Select(t => (string?)t).ShouldBe([".NET", "SQL Server"]);
        ((int?)item["postingVersion"]).ShouldBe(1);
        item["appliedAt"].ShouldBeNull();
    }

    [Theory]
    [InlineData("AutomatedSearch")]
    [InlineData("EmailAlert")]
    public async Task A_posting_found_automatically_enters_the_funnel_as_new_with_its_fit(string origin)
    {
        using var client = service.SignedInAs(Opportunities.NewTenant());

        using var response = await client.PostAsJsonAsync(FunnelApi.OpportunitiesUri, Postings.Found(origin), Cancellation);

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var item = (await FunnelApi.ListAsync(client)).ShouldHaveSingleItem()!;
        ((string?)item["status"]).ShouldBe("New");
        ((string?)item["origin"]).ShouldBe(origin);
        ((int?)item["fitScore"]).ShouldBe(82);
        ((string?)item["fitReason"]).ShouldBe("Matches .NET and SQL Server.");
    }

    [Fact]
    public async Task Registering_a_posting_the_funnel_already_has_changes_nothing_and_does_not_fail()
    {
        using var client = service.SignedInAs(Opportunities.NewTenant());
        var original = Postings.Manual();
        using var first = await client.PostAsJsonAsync(FunnelApi.OpportunitiesUri, original, Cancellation);
        var registered = await first.Content.ReadFromJsonAsync<JsonObject>(Cancellation);
        var resubmitted = Postings.Found("AutomatedSearch", (string?)original["postingId"]);
        resubmitted["title"] = "Another title for the same posting";

        using var again = await client.PostAsJsonAsync(FunnelApi.OpportunitiesUri, resubmitted, Cancellation);

        again.StatusCode.ShouldBe(HttpStatusCode.OK);
        var existing = await again.Content.ReadFromJsonAsync<JsonObject>(Cancellation);
        ((string?)existing!["id"]).ShouldBe((string?)registered!["id"]);
        var item = (await FunnelApi.ListAsync(client)).ShouldHaveSingleItem()!;
        ((string?)item["title"]).ShouldBe("Backend Engineer, Integrations");
        ((string?)item["origin"]).ShouldBe("Manual");
        ((string?)item["status"]).ShouldBe("ToApply");
    }

    [Fact]
    public async Task Registering_the_same_posting_at_the_same_time_creates_one_opportunity_and_fails_no_request()
    {
        using var client = service.SignedInAs(Opportunities.NewTenant());
        var postingId = Opportunities.NewPostingId();
        // Warmed up, so the requests race to the database instead of queueing behind start-up.
        using (await client.PostAsJsonAsync(FunnelApi.OpportunitiesUri, Postings.Manual(), Cancellation))
        {
        }

        var responses = await Task.WhenAll(Enumerable.Range(0, 16)
            .Select(_ => client.PostAsJsonAsync(FunnelApi.OpportunitiesUri, Postings.Manual(postingId), Cancellation)));

        try
        {
            responses.Select(r => r.StatusCode).ShouldAllBe(status => status == HttpStatusCode.Created || status == HttpStatusCode.OK);
            responses.Count(r => r.StatusCode == HttpStatusCode.Created).ShouldBe(1);
            var ids = await Task.WhenAll(responses.Select(async r => (string?)(await r.Content.ReadFromJsonAsync<JsonObject>(Cancellation))!["id"]));
            ids.Distinct().ShouldHaveSingleItem();
            (await FunnelApi.ListAsync(client)).Count(item => (string?)item!["postingId"] == postingId).ShouldBe(1);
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
    public async Task The_demonstration_tenant_cannot_register_postings()
    {
        using var client = service.Factory.CreateClient();
        var posting = Postings.Manual();

        using var response = await client.PostAsJsonAsync(FunnelApi.OpportunitiesUri, posting, Cancellation);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await FunnelApi.ListAsync(client)).ShouldNotContain(item => (string?)item!["postingId"] == (string?)posting["postingId"]);
    }

    // Each case replaces one field of a valid posting with a JSON value, or removes it when null.
    [Theory]
    [InlineData("postingId", null)]
    [InlineData("postingId", "\"  \"")]
    [InlineData("postingId", "\"not-a-posting-id\"")]
    [InlineData("postingId", "\"A1B2C3D4E5F60718\"")]
    [InlineData("postingId", "\"a1b2c3d4e5f6071\"")]
    [InlineData("postingId", "\"a1b2c3d4e5f607189\"")]
    [InlineData("title", null)]
    [InlineData("title", "\"\"")]
    [InlineData("company", "null")]
    [InlineData("url", "\"/fictitious/backend-engineer\"")]
    [InlineData("url", "\"ftp://jobs.example/fictitious/backend-engineer\"")]
    [InlineData("workMode", "\"Anywhere\"")]
    [InlineData("workMode", "7")]
    [InlineData("origin", null)]
    [InlineData("origin", "9")]
    [InlineData("fitScore", "101")]
    [InlineData("fitScore", "-1")]
    [InlineData("postingVersion", "0")]
    [InlineData("terms", "[\".NET\", \" \"]")]
    public async Task A_posting_that_is_not_valid_is_rejected_and_not_registered(string field, string? json)
    {
        using var client = service.SignedInAs(Opportunities.NewTenant());
        var posting = Postings.Found("AutomatedSearch");
        if (json is null)
        {
            posting.Remove(field);
        }
        else
        {
            posting[field] = JsonNode.Parse(json);
        }

        using var response = await client.PostAsJsonAsync(FunnelApi.OpportunitiesUri, posting, Cancellation);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
        (await FunnelApi.ListAsync(client)).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("fitScore", "80")]
    [InlineData("fitReason", "\"Matches .NET.\"")]
    public async Task A_posting_added_by_hand_has_no_fit_assessment(string field, string json)
    {
        using var client = service.SignedInAs(Opportunities.NewTenant());
        var posting = Postings.Manual();
        posting[field] = JsonNode.Parse(json);

        using var response = await client.PostAsJsonAsync(FunnelApi.OpportunitiesUri, posting, Cancellation);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await FunnelApi.ListAsync(client)).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_title_longer_than_300_characters_is_rejected()
    {
        using var client = service.SignedInAs(Opportunities.NewTenant());
        var posting = Postings.Manual();
        posting["title"] = new string('a', 301);

        using var response = await client.PostAsJsonAsync(FunnelApi.OpportunitiesUri, posting, Cancellation);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var problem = await response.Content.ReadFromJsonAsync<JsonObject>(Cancellation);
        problem!["errors"]!.AsObject().ShouldContainKey("title");
    }

    [Fact]
    public async Task Optional_fields_left_out_or_null_are_empty()
    {
        using var client = service.SignedInAs(Opportunities.NewTenant());
        var posting = new JsonObject
        {
            ["postingId"] = Opportunities.NewPostingId(),
            ["title"] = "Backend Engineer",
            ["company"] = "Fictitious Ltd",
            ["url"] = "https://jobs.example/fictitious/backend-engineer",
            ["workMode"] = "Remote",
            ["origin"] = "Manual",
            ["location"] = null,
            ["terms"] = null,
        };

        using var response = await client.PostAsJsonAsync(FunnelApi.OpportunitiesUri, posting, Cancellation);

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var item = (await FunnelApi.ListAsync(client)).ShouldHaveSingleItem()!;
        ((string?)item["location"]).ShouldBe("");
        ((string?)item["level"]).ShouldBe("");
        ((string?)item["channel"]).ShouldBe("");
        item["terms"]!.AsArray().ShouldBeEmpty();
        ((int?)item["postingVersion"]).ShouldBe(1);
    }
}
