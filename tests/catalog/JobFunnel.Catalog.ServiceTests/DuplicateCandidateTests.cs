using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace JobFunnel.Catalog.ServiceTests;

/// <summary>
/// A posting whose company and title match one the tenant has, under another link, becomes a
/// Duplicate Candidate (Catalog rule 3) that the owner merges or marks distinct (rule 4).
/// </summary>
public class DuplicateCandidateTests(CatalogService service)
{
    private static readonly Uri Postings = new("/v1/postings", UriKind.Relative);
    private static readonly Uri Candidates = new("/v1/duplicate-candidates", UriKind.Relative);

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static object Posting(string link, string title = "Backend Engineer", string company = "Fictitious Ltd") => new
    {
        title,
        company,
        url = link,
        workMode = "Remote",
        origin = "Manual",
        channel = "Example Board",
    };

    private static string NewLink() => $"https://jobs.example/duplicates/{Guid.NewGuid():N}";

    private static async Task<string> RegisterAsync(HttpClient client, object posting)
    {
        using var response = await client.PostAsJsonAsync(Postings, posting, Cancellation);
        response.StatusCode.ShouldBeOneOf(HttpStatusCode.Created, HttpStatusCode.OK);
        return (string)(await response.Content.ReadFromJsonAsync<JsonObject>(Cancellation))!["postingId"]!;
    }

    private static async Task<JsonArray> PendingAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonObject>(Candidates, Cancellation))!["items"]!.AsArray();

    [Fact]
    public async Task A_matching_posting_under_another_link_creates_one_pending_candidate_with_both_postings()
    {
        var tenant = Guid.NewGuid();
        using var client = service.SignedInAs(tenant);
        var existingLink = NewLink();
        var existing = await RegisterAsync(client, Posting(existingLink));

        var newcomer = await RegisterAsync(client, Posting(NewLink(), title: "  backend   ENGINEER ", company: "Fictítious, Ltd."));

        var pending = await PendingAsync(client);
        var candidate = pending.ShouldHaveSingleItem()!;
        ((string?)candidate["existing"]!["postingId"]).ShouldBe(existing);
        ((string?)candidate["existing"]!["url"]).ShouldBe(existingLink);
        ((string?)candidate["existing"]!["title"]).ShouldBe("Backend Engineer");
        ((string?)candidate["new"]!["postingId"]).ShouldBe(newcomer);
        ((string?)candidate["new"]!["company"]).ShouldBe("Fictítious, Ltd.");
        candidate["detectedAt"].ShouldNotBeNull();
    }

    [Fact]
    public async Task The_same_link_and_distinct_titles_create_no_candidate()
    {
        var tenant = Guid.NewGuid();
        using var client = service.SignedInAs(tenant);
        var link = NewLink();
        await RegisterAsync(client, Posting(link));

        await RegisterAsync(client, Posting(link + "?utm_source=alert"));
        await RegisterAsync(client, Posting(NewLink(), title: "Frontend Engineer"));
        await RegisterAsync(client, Posting(NewLink(), company: "Another Ltd"));

        (await PendingAsync(client)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Another_tenants_posting_is_never_a_match()
    {
        using var other = service.SignedInAs(Guid.NewGuid());
        await RegisterAsync(other, Posting(NewLink()));
        using var client = service.SignedInAs(Guid.NewGuid());

        await RegisterAsync(client, Posting(NewLink()));

        (await PendingAsync(client)).ShouldBeEmpty();
        (await PendingAsync(other)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Merging_makes_the_new_posting_an_alias_announced_with_PostingRecataloged()
    {
        var tenant = Guid.NewGuid();
        using var client = service.SignedInAs(tenant);
        var existing = await RegisterAsync(client, Posting(NewLink()));
        var aliasLink = NewLink();
        var alias = await RegisterAsync(client, Posting(aliasLink));
        var (_, _, cataloged) = await service.NextEventAsync(tenant, existing);
        await service.NextEventAsync(tenant, alias);
        var id = (string)(await PendingAsync(client)).ShouldHaveSingleItem()!["id"]!;

        using var merged = await client.PostAsync(new Uri($"{Candidates}/{id}/merge", UriKind.Relative), null, Cancellation);

        merged.StatusCode.ShouldBe(HttpStatusCode.OK);
        var answer = (await merged.Content.ReadFromJsonAsync<JsonObject>(Cancellation))!;
        ((string?)answer["survivorPostingId"]).ShouldBe(existing);
        ((string?)answer["aliasPostingId"]).ShouldBe(alias);

        // Delivery is at least once, so the survivor's PostingCataloged may arrive again first.
        var (properties, routingKey, body) = await service.NextEventAsync(tenant, existing);
        while (routingKey == "catalog.posting-cataloged")
        {
            (properties, routingKey, body) = await service.NextEventAsync(tenant, existing);
        }

        routingKey.ShouldBe("catalog.posting-recataloged");
        properties.Type.ShouldBe("PostingRecataloged");
        ((string?)body["id"]).ShouldNotBe((string?)cataloged["id"]);
        ((int)body["postingVersion"]!).ShouldBe(2);
        body["aliases"]!.AsArray().Select(a => (string?)a).ShouldBe([alias]);
        ((string?)body["title"]).ShouldBe("Backend Engineer");

        (await PendingAsync(client)).ShouldBeEmpty();
        using var resubmitted = await client.PostAsJsonAsync(Postings, Posting(aliasLink), Cancellation);
        resubmitted.StatusCode.ShouldBe(HttpStatusCode.OK);
        ((string?)(await resubmitted.Content.ReadFromJsonAsync<JsonObject>(Cancellation))!["postingId"]).ShouldBe(alias);
        (await PendingAsync(client)).ShouldBeEmpty();

        await using var agent = await service.SearchAgentAsync(tenant);
        var listed = await agent.CallToolAsync("list_posting_ids", cancellationToken: Cancellation);
        JsonNode.Parse(listed.StructuredContent!.Value.GetRawText())!["ids"]!.AsArray().Select(i => (string?)i)
            .Order(StringComparer.Ordinal).ShouldBe(new[] { existing, alias }.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Distinct_closes_the_candidate_for_good_and_a_decided_one_answers_409()
    {
        var tenant = Guid.NewGuid();
        using var client = service.SignedInAs(tenant);
        var link = NewLink();
        await RegisterAsync(client, Posting(NewLink()));
        await RegisterAsync(client, Posting(link));
        var id = (string)(await PendingAsync(client)).ShouldHaveSingleItem()!["id"]!;

        using var distinct = await client.PostAsync(new Uri($"{Candidates}/{id}/distinct", UriKind.Relative), null, Cancellation);
        distinct.StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await PendingAsync(client)).ShouldBeEmpty();
        await RegisterAsync(client, Posting(link));
        (await PendingAsync(client)).ShouldBeEmpty();
        using var again = await client.PostAsync(new Uri($"{Candidates}/{id}/merge", UriKind.Relative), null, Cancellation);
        again.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        using var unknown = await client.PostAsync(new Uri($"{Candidates}/{Guid.NewGuid()}/distinct", UriKind.Relative), null, Cancellation);
        unknown.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_third_match_follows_the_merge_to_the_survivor()
    {
        var tenant = Guid.NewGuid();
        using var client = service.SignedInAs(tenant);
        var existing = await RegisterAsync(client, Posting(NewLink()));
        var second = await RegisterAsync(client, Posting(NewLink()));
        var third = await RegisterAsync(client, Posting(NewLink()));
        var pending = await PendingAsync(client);
        pending.Count.ShouldBe(2);
        var withSecond = pending.Single(c => (string?)c!["new"]!["postingId"] == second)!;

        using var merged = await client.PostAsync(new Uri($"{Candidates}/{(string)withSecond["id"]!}/merge", UriKind.Relative), null, Cancellation);
        merged.StatusCode.ShouldBe(HttpStatusCode.OK);

        var left = (await PendingAsync(client)).ShouldHaveSingleItem()!;
        ((string?)left["existing"]!["postingId"]).ShouldBe(existing);
        ((string?)left["new"]!["postingId"]).ShouldBe(third);
    }

    [Fact]
    public async Task The_demonstration_lists_no_candidates_and_cannot_decide()
    {
        using var client = service.Factory.CreateClient();

        (await PendingAsync(client)).ShouldBeEmpty();
        using var merge = await client.PostAsync(new Uri($"{Candidates}/{Guid.NewGuid()}/merge", UriKind.Relative), null, Cancellation);
        merge.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }
}
