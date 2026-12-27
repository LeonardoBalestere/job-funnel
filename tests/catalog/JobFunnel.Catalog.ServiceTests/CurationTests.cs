using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace JobFunnel.Catalog.ServiceTests;

/// <summary>
/// The owner curates the Taxonomy: pending spellings and channels are listed from the postings that
/// carry them, and each decision recatalogs those postings and announces what changed.
/// </summary>
public class CurationTests(CatalogService service)
{
    private static readonly Uri Postings = new("/v1/postings", UriKind.Relative);
    private static readonly Uri Suggestions = new("/v1/taxonomy/suggestions", UriKind.Relative);
    private static readonly Uri Decision = new("/v1/taxonomy/suggestions/decision", UriKind.Relative);
    private static readonly Uri Terms = new("/v1/taxonomy/terms", UriKind.Relative);

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static object Posting(string channel, params string[] terms) => new
    {
        title = $"Engineer {Guid.NewGuid():N}",
        company = "Fictitious Ltd",
        url = $"https://jobs.example/curation/{Guid.NewGuid():N}",
        workMode = "Remote",
        channel,
        origin = "Manual",
        terms = terms.Select(t => new { spelling = t, requirementLevel = "Required" }).ToArray(),
    };

    private async Task<string> RegisterAsync(HttpClient client, Guid tenant, object posting)
    {
        using var response = await client.PostAsJsonAsync(Postings, posting, Cancellation);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Cancellation));
        var postingId = (string)(await response.Content.ReadFromJsonAsync<JsonObject>(Cancellation))!["postingId"]!;
        await service.NextEventAsync(tenant, postingId);
        return postingId;
    }

    private static async Task<JsonArray> ItemsAsync(HttpClient client, Uri uri) =>
        (await client.GetFromJsonAsync<JsonObject>(uri, Cancellation))!["items"]!.AsArray();

    private static async Task<JsonObject> DecideAsync(HttpClient client, object decision, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using var response = await client.PostAsJsonAsync(Decision, decision, Cancellation);
        response.StatusCode.ShouldBe(expected, await response.Content.ReadAsStringAsync(Cancellation));
        return expected == HttpStatusCode.OK ? (await response.Content.ReadFromJsonAsync<JsonObject>(Cancellation))! : [];
    }

    private Task<(RabbitMQ.Client.IReadOnlyBasicProperties Properties, string RoutingKey, JsonObject Body)> RecatalogedAsync(Guid tenant, string postingId, int version) =>
        service.NextEventWhereAsync(b => (string?)b["tenantId"] == tenant.ToString() && (string?)b["postingId"] == postingId && (int?)b["postingVersion"] == version);

    private Task<(RabbitMQ.Client.IReadOnlyBasicProperties Properties, string RoutingKey, JsonObject Body)> TaxonomyChangedAsync(Guid tenant, string termId, int version) =>
        service.NextEventWhereAsync(b => (string?)b["tenantId"] == tenant.ToString() && (string?)b["termId"] == termId && (int?)b["termVersion"] == version);

    [Fact]
    public async Task Pending_spellings_and_channels_are_listed_with_the_postings_carrying_them_most_first()
    {
        var tenant = Guid.NewGuid();
        using var client = service.SignedInAs(tenant);
        await RegisterAsync(client, tenant, Posting("Some Board", "Kafka", "Redis"));
        await RegisterAsync(client, tenant, Posting("some  board", "kafka"));

        var pending = await ItemsAsync(client, Suggestions);

        pending.Select(p => ((string?)p!["kind"], (string?)p["rawValue"], (int)p["occurrences"]!)).ShouldBe(
        [
            ("Term", "Kafka", 2),
            ("Channel", "Some Board", 2),
            ("Term", "Redis", 1),
        ]);
    }

    [Fact]
    public async Task Approving_a_spelling_makes_a_term_recatalogs_its_postings_and_announces_both()
    {
        var tenant = Guid.NewGuid();
        using var client = service.SignedInAs(tenant);
        var postingId = await RegisterAsync(client, tenant, Posting("", "dotnet core", "Kafka"));

        var done = await DecideAsync(client, new { kind = "Term", rawValue = "DotNet Core", action = "Approve", name = ".NET Core", category = "Platform" });

        var termId = (string)done["id"]!;
        ((int)done["recataloged"]!).ShouldBe(1);
        var (_, routingKey, body) = await RecatalogedAsync(tenant, postingId, 2);
        routingKey.ShouldBe("catalog.posting-recataloged");
        body["terms"]!.AsArray().Select(t => (string?)t).ShouldBe([".NET Core", "Kafka"]);
        ((string?)body["classifiedTerms"]!.AsArray().Single()!["termId"]).ShouldBe(termId);
        var (_, changedKey, changed) = await TaxonomyChangedAsync(tenant, termId, 1);
        changedKey.ShouldBe("catalog.taxonomy-changed");
        ((string?)changed["name"]).ShouldBe(".NET Core");
        ((string?)changed["category"]).ShouldBe("Platform");
        ((string?)changed["coverage"]).ShouldBe("Unconfirmed");

        var term = (await ItemsAsync(client, Terms)).Single()!;
        term["spellings"]!.AsArray().Select(s => (string?)s).ShouldBe([".NET Core", "DotNet Core"]);
        ((int)term["postings"]!).ShouldBe(1);
        (await ItemsAsync(client, Suggestions)).Select(p => (string?)p!["rawValue"]).ShouldBe(["Kafka"]);

        // A posting arriving later with the spelling resolves at once.
        using var later = await client.PostAsJsonAsync(Postings, Posting("", "DOTNET core"), Cancellation);
        var laterId = (string)(await later.Content.ReadFromJsonAsync<JsonObject>(Cancellation))!["postingId"]!;
        var (_, _, laterBody) = await service.NextEventAsync(tenant, laterId);
        laterBody["terms"]!.AsArray().Select(t => (string?)t).ShouldBe([".NET Core"]);
    }

    [Fact]
    public async Task Mapping_adds_the_spelling_to_an_existing_term_and_a_merge_moves_a_terms_postings()
    {
        var tenant = Guid.NewGuid();
        using var client = service.SignedInAs(tenant);
        var first = await RegisterAsync(client, tenant, Posting("", "Postgres"));
        var second = await RegisterAsync(client, tenant, Posting("", "PostgreSQL", "pg"));
        var postgres = (string)(await DecideAsync(client, new { kind = "Term", rawValue = "PostgreSQL", action = "Approve" }))["id"]!;
        var other = (string)(await DecideAsync(client, new { kind = "Term", rawValue = "Postgres", action = "Approve" }))["id"]!;
        await RecatalogedAsync(tenant, second, 2);
        await RecatalogedAsync(tenant, first, 2);

        var mapped = await DecideAsync(client, new { kind = "Term", rawValue = "pg", action = "Map", targetId = postgres });
        ((int)mapped["recataloged"]!).ShouldBe(1);
        await RecatalogedAsync(tenant, second, 3);

        using var merge = await client.PostAsJsonAsync(new Uri($"/v1/taxonomy/terms/{other}/merge", UriKind.Relative), new { intoTermId = postgres }, Cancellation);
        merge.StatusCode.ShouldBe(HttpStatusCode.OK);

        var (_, _, body) = await RecatalogedAsync(tenant, first, 3);
        body["terms"]!.AsArray().Select(t => (string?)t).ShouldBe(["PostgreSQL"]);
        var (_, _, gone) = await TaxonomyChangedAsync(tenant, other, 2);
        ((string?)gone["mergedIntoTermId"]).ShouldBe(postgres);
        var term = (await ItemsAsync(client, Terms)).Single()!;
        ((string?)term["id"]).ShouldBe(postgres);
        term["spellings"]!.AsArray().Select(s => (string?)s).Order(StringComparer.Ordinal).ShouldBe(["PostgreSQL", "Postgres", "pg"]);
        ((int)term["postings"]!).ShouldBe(2);
    }

    [Fact]
    public async Task An_ignored_spelling_never_comes_back_and_a_taken_name_is_refused()
    {
        var tenant = Guid.NewGuid();
        using var client = service.SignedInAs(tenant);
        await RegisterAsync(client, tenant, Posting("", "Agile", "Scrum"));

        await DecideAsync(client, new { kind = "Term", rawValue = "agile", action = "Ignore" });
        await RegisterAsync(client, tenant, Posting("", "Agile"));
        await DecideAsync(client, new { kind = "Term", rawValue = "Agile", action = "Approve" }, HttpStatusCode.NotFound);
        (await ItemsAsync(client, Suggestions)).Select(p => (string?)p!["rawValue"]).ShouldBe(["Scrum"]);

        await DecideAsync(client, new { kind = "Term", rawValue = "Scrum", action = "Approve", name = "Process" });
        await RegisterAsync(client, tenant, Posting("", "Kanban"));
        await DecideAsync(client, new { kind = "Term", rawValue = "Kanban", action = "Approve", name = "process" }, HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Coverage_is_recorded_with_its_evidence_and_announced()
    {
        var tenant = Guid.NewGuid();
        using var client = service.SignedInAs(tenant);
        await RegisterAsync(client, tenant, Posting("", "Docker"));
        var termId = (string)(await DecideAsync(client, new { kind = "Term", rawValue = "Docker", action = "Approve" }))["id"]!;

        using var response = await client.PutAsJsonAsync(new Uri($"/v1/taxonomy/terms/{termId}/coverage", UriKind.Relative), new { coverage = "Partial", evidence = "Compose in two projects" }, Cancellation);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var (_, _, changed) = await TaxonomyChangedAsync(tenant, termId, 2);
        ((string?)changed["coverage"]).ShouldBe("Partial");
        var term = (await ItemsAsync(client, Terms)).Single()!;
        ((string?)term["evidence"]).ShouldBe("Compose in two projects");
    }

    [Fact]
    public async Task A_channel_is_approved_and_its_postings_take_its_name()
    {
        var tenant = Guid.NewGuid();
        using var client = service.SignedInAs(tenant);
        var postingId = await RegisterAsync(client, tenant, Posting("linked in"));

        await DecideAsync(client, new { kind = "Channel", rawValue = "linked in", action = "Approve", name = "LinkedIn" });

        var (_, _, body) = await RecatalogedAsync(tenant, postingId, 2);
        ((string?)body["channel"]).ShouldBe("LinkedIn");
        body["channelId"].ShouldNotBeNull();
        var channels = await ItemsAsync(client, new Uri("/v1/taxonomy/channels", UriKind.Relative));
        ((string?)channels.Single()!["name"]).ShouldBe("LinkedIn");
    }

    [Fact]
    public async Task The_seed_makes_every_pending_spelling_a_term_once()
    {
        var tenant = Guid.NewGuid();
        using var client = service.SignedInAs(tenant);
        await RegisterAsync(client, tenant, Posting("Board", "Go", "Rust"));
        var seed = new Uri("/v1/taxonomy/seed", UriKind.Relative);

        using var first = await client.PostAsync(seed, null, Cancellation);
        using var second = await client.PostAsync(seed, null, Cancellation);

        ((int)(await first.Content.ReadFromJsonAsync<JsonObject>(Cancellation))!["termsCreated"]!).ShouldBe(2);
        ((int)(await second.Content.ReadFromJsonAsync<JsonObject>(Cancellation))!["termsCreated"]!).ShouldBe(0);
        (await ItemsAsync(client, Terms)).Select(t => (string?)t!["name"]).ShouldBe(["Go", "Rust"]);
        (await ItemsAsync(client, Suggestions)).Select(p => (string?)p!["kind"]).ShouldBe(["Channel"]);
    }

    [Fact]
    public async Task A_visitor_reads_the_demonstration_taxonomy_but_cannot_change_it()
    {
        using var client = service.Factory.CreateClient();

        (await client.GetAsync(Terms, Cancellation)).StatusCode.ShouldBe(HttpStatusCode.OK);
        using var decision = await client.PostAsJsonAsync(Decision, new { kind = "Term", rawValue = "x", action = "Ignore" }, Cancellation);
        decision.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }
}
