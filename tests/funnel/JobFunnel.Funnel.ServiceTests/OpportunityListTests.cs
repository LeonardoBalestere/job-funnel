using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using JobFunnel.Funnel.Domain.Opportunities;

namespace JobFunnel.Funnel.ServiceTests;

public class OpportunityListTests(FunnelService service)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_anonymous_visitor_sees_the_demonstration_opportunities_in_every_status()
    {
        using var client = service.Factory.CreateClient();

        var list = await client.GetFromJsonAsync<JsonObject>("/v1/opportunities", Cancellation);

        var counts = list!["countsByStatus"]!.AsObject();
        string[] statuses = ["new", "toApply", "applied", "interview", "offer", "accepted", "discarded"];
        counts.Select(c => c.Key).ShouldBe(statuses, ignoreOrder: true);
        counts.ShouldAllBe(c => c.Value!.GetValue<int>() > 0);
        list["items"]!.AsArray().Count.ShouldBe(counts.Sum(c => c.Value!.GetValue<int>()));

        var interview = list["items"]!.AsArray().Single(i => (string?)i!["postingId"] == "d3e0a1b2c3d4e5f6")!;
        ((string?)interview["title"]).ShouldBe("Senior Backend Engineer (.NET)");
        ((string?)interview["company"]).ShouldBe("Quillfeather Labs");
        ((string?)interview["url"]).ShouldBe("https://jobs.example/quillfeather/senior-backend-engineer");
        ((string?)interview["location"]).ShouldBe("Lisbon, Portugal");
        ((string?)interview["workMode"]).ShouldBe("Remote");
        ((string?)interview["status"]).ShouldBe("Interview");
        ((int?)interview["fitScore"]).ShouldBe(88);
        ((string?)interview["fitReason"]).ShouldNotBeNullOrWhiteSpace();
        ((string?)interview["origin"]).ShouldBe("AutomatedSearch");
        interview["terms"]!.AsArray().Select(t => (string?)t).ShouldContain("RabbitMQ");
        interview["appliedAt"].ShouldNotBeNull();
        ((int?)interview["postingVersion"]).ShouldBe(1);
    }

    [Fact]
    public async Task Filtering_by_status_lists_only_those_statuses_and_keeps_counting_every_status()
    {
        var tenant = Opportunities.NewTenant();
        var fresh = Opportunities.Register(tenant);
        var applied = Opportunities.Register(tenant);
        applied.MoveForward(OpportunityStatus.Applied, Opportunities.Found.AddDays(1), Actor.Owner);
        var interview = Opportunities.Register(tenant);
        interview.MoveForward(OpportunityStatus.Interview, Opportunities.Found.AddDays(1), Actor.Owner);
        await service.ArrangeAsync(tenant, fresh, applied, interview);
        using var client = service.ForTenant(tenant).CreateClient();

        var list = await client.GetFromJsonAsync<JsonObject>("/v1/opportunities?status=Applied&status=Interview", Cancellation);

        PostingIds(list!).ShouldBe([applied.PostingId, interview.PostingId], ignoreOrder: true);
        ((int?)list!["countsByStatus"]!["new"]).ShouldBe(1);
        ((int?)list["countsByStatus"]!["applied"]).ShouldBe(1);
        ((int?)list["countsByStatus"]!["interview"]).ShouldBe(1);
    }

    [Fact]
    public async Task Filtering_by_work_mode_lists_only_those_work_modes_and_narrows_the_counts()
    {
        var tenant = Opportunities.NewTenant();
        var remote = Opportunities.Register(tenant, Opportunities.Snapshot() with { WorkMode = WorkMode.Remote });
        var hybrid = Opportunities.Register(tenant, Opportunities.Snapshot() with { WorkMode = WorkMode.Hybrid });
        var onSite = Opportunities.Register(tenant, Opportunities.Snapshot() with { WorkMode = WorkMode.OnSite });
        await service.ArrangeAsync(tenant, remote, hybrid, onSite);
        using var client = service.ForTenant(tenant).CreateClient();

        var list = await client.GetFromJsonAsync<JsonObject>("/v1/opportunities?workMode=Hybrid&workMode=OnSite", Cancellation);

        PostingIds(list!).ShouldBe([hybrid.PostingId, onSite.PostingId], ignoreOrder: true);
        ((int?)list!["countsByStatus"]!["new"]).ShouldBe(2);
    }

    [Theory]
    [InlineData("platform")]
    [InlineData("BRIGHTMOOR")]
    [InlineData("são paulo")]
    [InlineData("sao paulo")]
    [InlineData("terraform")]
    public async Task Searching_matches_the_title_company_location_or_a_term_ignoring_case_and_accents(string search)
    {
        var tenant = Opportunities.NewTenant();
        var match = Opportunities.Register(tenant, Opportunities.Snapshot("Platform Engineer") with
        {
            Company = "Brightmoor Logistics",
            Location = "São Paulo, Brazil",
            Terms = ["Kubernetes", "Terraform"],
        });
        var other = Opportunities.Register(tenant);
        await service.ArrangeAsync(tenant, match, other);
        using var client = service.ForTenant(tenant).CreateClient();

        var list = await client.GetFromJsonAsync<JsonObject>($"/v1/opportunities?search={Uri.EscapeDataString(search)}", Cancellation);

        PostingIds(list!).ShouldBe([match.PostingId]);
        ((int?)list!["countsByStatus"]!["new"]).ShouldBe(1);
    }

    [Fact]
    public async Task Search_text_is_matched_literally()
    {
        var tenant = Opportunities.NewTenant();
        var percent = Opportunities.Register(tenant, Opportunities.Snapshot("100% remote engineer"));
        var other = Opportunities.Register(tenant, Opportunities.Snapshot("1000 remote engineers"));
        await service.ArrangeAsync(tenant, percent, other);
        using var client = service.ForTenant(tenant).CreateClient();

        var list = await client.GetFromJsonAsync<JsonObject>($"/v1/opportunities?search={Uri.EscapeDataString("100%")}", Cancellation);

        PostingIds(list!).ShouldBe([percent.PostingId]);
    }

    [Fact]
    public async Task Sorting_by_recency_lists_the_latest_to_enter_the_funnel_first()
    {
        var tenant = Opportunities.NewTenant();
        var oldest = Opportunities.Register(tenant, at: Opportunities.Found);
        var newest = Opportunities.Register(tenant, at: Opportunities.Found.AddDays(2));
        var middle = Opportunities.Register(tenant, at: Opportunities.Found.AddDays(1));
        await service.ArrangeAsync(tenant, oldest, newest, middle);
        using var client = service.ForTenant(tenant).CreateClient();

        var byDefault = await client.GetFromJsonAsync<JsonObject>("/v1/opportunities", Cancellation);
        var byRecency = await client.GetFromJsonAsync<JsonObject>("/v1/opportunities?sort=Recent", Cancellation);

        PostingIds(byDefault!).ShouldBe([newest.PostingId, middle.PostingId, oldest.PostingId]);
        PostingIds(byRecency!).ShouldBe([newest.PostingId, middle.PostingId, oldest.PostingId]);
    }

    [Fact]
    public async Task Sorting_by_fit_lists_the_highest_score_first_and_those_without_one_last()
    {
        var tenant = Opportunities.NewTenant();
        var manual = Opportunities.Register(tenant, Opportunities.Snapshot() with { Origin = Origin.Manual, FitScore = null, FitReason = null }, Opportunities.Found.AddDays(3));
        var low = Opportunities.Register(tenant, Opportunities.Snapshot() with { FitScore = 40 });
        var high = Opportunities.Register(tenant, Opportunities.Snapshot() with { FitScore = 95 });
        var middle = Opportunities.Register(tenant, Opportunities.Snapshot() with { FitScore = 70 });
        await service.ArrangeAsync(tenant, manual, low, high, middle);
        using var client = service.ForTenant(tenant).CreateClient();

        var list = await client.GetFromJsonAsync<JsonObject>("/v1/opportunities?sort=Fit", Cancellation);

        PostingIds(list!).ShouldBe([high.PostingId, middle.PostingId, low.PostingId, manual.PostingId]);
    }

    [Theory]
    [InlineData("status=Hired")]
    [InlineData("status=99")]
    [InlineData("workMode=Anywhere")]
    [InlineData("workMode=7")]
    [InlineData("sort=Salary")]
    [InlineData("sort=5")]
    public async Task An_unknown_filter_or_sort_value_is_rejected(string queryString)
    {
        using var client = service.Factory.CreateClient();

        using var response = await client.GetAsync(new Uri($"/v1/opportunities?{queryString}", UriKind.Relative), Cancellation);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
    }

    [Fact]
    public async Task A_search_longer_than_200_characters_is_rejected()
    {
        using var client = service.Factory.CreateClient();

        using var response = await client.GetAsync(new Uri($"/v1/opportunities?search={new string('a', 201)}", UriKind.Relative), Cancellation);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
    }

    private static string?[] PostingIds(JsonObject list) =>
        [.. list["items"]!.AsArray().Select(item => (string?)item!["postingId"])];
}
