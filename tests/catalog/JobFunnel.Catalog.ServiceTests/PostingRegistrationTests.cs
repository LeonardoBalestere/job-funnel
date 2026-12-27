using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using JobFunnel.Catalog.Infrastructure.Persistence;
using MongoDB.Bson;
using MongoDB.Driver;

namespace JobFunnel.Catalog.ServiceTests;

/// <summary>
/// The owner registers a Job Posting by hand; Catalog stores it under the id its link gives it and
/// announces it with <c>PostingCataloged</c>, through its outbox, to the domain events exchange.
/// </summary>
public class PostingRegistrationTests(CatalogService service)
{
    private static readonly Uri Postings = new("/v1/postings", UriKind.Relative);

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static object Posting(string link, string origin = "AutomatedSearch") => new
    {
        title = "Backend Engineer",
        company = "Fictitious Ltd",
        url = link,
        location = "Lisbon, Portugal",
        workMode = "Remote",
        level = "Senior",
        international = true,
        salaryText = "€60k",
        channel = "Example Board",
        origin,
        fitScore = origin == "Manual" ? (int?)null : 70,
        fitReason = origin == "Manual" ? null : "Fictitious",
        publishedAt = "2026-11-30",
        terms = new[] { new { spelling = ".NET", requirementLevel = (string?)"Required" }, new { spelling = "RabbitMQ", requirementLevel = (string?)"Mentioned" } },
    };

    private static string NewLink() => $"https://jobs.example/fictitious/{Guid.NewGuid():N}";

    [Fact]
    public async Task A_registered_posting_is_announced_with_its_whole_snapshot_and_its_tenant()
    {
        var tenant = Guid.NewGuid();
        using var client = service.SignedInAs(tenant);
        var link = NewLink();

        using var response = await client.PostAsJsonAsync(Postings, Posting(link + "?utm_source=newsletter#apply"), Cancellation);

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var postingId = (string?)(await response.Content.ReadFromJsonAsync<JsonObject>(Cancellation))!["postingId"];
        postingId.ShouldNotBeNull();
        postingId.Length.ShouldBe(16);

        var (properties, routingKey, body) = await service.NextEventAsync(tenant, postingId);
        routingKey.ShouldBe("catalog.posting-cataloged");
        properties.Type.ShouldBe("PostingCataloged");
        properties.Persistent.ShouldBeTrue();
        ((string?)body["id"]).ShouldBe(properties.MessageId);
        ((string?)body["url"]).ShouldBe(link);
        ((int)body["postingVersion"]!).ShouldBe(1);
        ((string?)body["title"]).ShouldBe("Backend Engineer");
        ((string?)body["company"]).ShouldBe("Fictitious Ltd");
        ((string?)body["location"]).ShouldBe("Lisbon, Portugal");
        ((string?)body["workMode"]).ShouldBe("Remote");
        ((string?)body["level"]).ShouldBe("Senior");
        ((bool)body["international"]!).ShouldBeTrue();
        ((string?)body["salaryText"]).ShouldBe("€60k");
        ((string?)body["channel"]).ShouldBe("Example Board");
        ((string?)body["origin"]).ShouldBe("AutomatedSearch");
        ((int)body["fitScore"]!).ShouldBe(70);
        ((string?)body["fitReason"]).ShouldBe("Fictitious");
        ((string?)body["publishedAt"]).ShouldBe("2026-11-30");
        body["terms"]!.AsArray().Select(t => (string?)t).ShouldBe([".NET", "RabbitMQ"]);
        body["occurredAt"].ShouldNotBeNull();
    }

    [Fact]
    public async Task The_web_apps_request_from_before_the_taxonomy_still_registers_a_posting()
    {
        // Exactly what the live front sends (funnel-api.ts registerPosting): terms as bare strings.
        var tenant = Guid.NewGuid();
        using var client = service.SignedInAs(tenant);
        using var content = new StringContent(
            $$"""{"title":"Backend Engineer","company":"Fictitious Ltd","url":"{{NewLink()}}","workMode":"Remote","origin":"Manual","location":null,"level":null,"international":false,"salaryText":null,"channel":null,"publishedAt":null,"terms":["C#","SQL Server"]}""",
            System.Text.Encoding.UTF8,
            "application/json");

        using var response = await client.PostAsync(Postings, content, Cancellation);

        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Cancellation));
        var postingId = (string)(await response.Content.ReadFromJsonAsync<JsonObject>(Cancellation))!["postingId"]!;
        var (_, _, body) = await service.NextEventAsync(tenant, postingId);
        body["terms"]!.AsArray().Select(t => (string?)t).ShouldBe(["C#", "SQL Server"]);
    }

    [Fact]
    public async Task A_term_with_an_unknown_requirement_level_is_refused()
    {
        using var client = service.SignedInAs(Guid.NewGuid());
        using var content = new StringContent(
            $$"""{"title":"Backend Engineer","company":"Fictitious Ltd","url":"{{NewLink()}}","workMode":"Remote","origin":"Manual","terms":[{"spelling":"C#","requirementLevel":"Essential"}]}""",
            System.Text.Encoding.UTF8,
            "application/json");

        using var response = await client.PostAsync(Postings, content, Cancellation);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task The_id_is_the_one_phase_1_gave_the_same_link()
    {
        var tenant = Guid.NewGuid();
        using var client = service.SignedInAs(tenant);

        // The first row of the examples in docs/domain-model.md.
        using var response = await client.PostAsJsonAsync(Postings, Posting("http://Jobs.Example:80/fictitious/backend-engineer#apply"), Cancellation);

        ((string?)(await response.Content.ReadFromJsonAsync<JsonObject>(Cancellation))!["postingId"]).ShouldBe("5c3393ea0baea3b0");
    }

    [Fact]
    public async Task Registering_a_link_again_changes_nothing_and_announces_nothing()
    {
        var tenant = Guid.NewGuid();
        using var client = service.SignedInAs(tenant);
        var link = NewLink();
        using var first = await client.PostAsJsonAsync(Postings, Posting(link), Cancellation);
        var postingId = (string?)(await first.Content.ReadFromJsonAsync<JsonObject>(Cancellation))!["postingId"];
        var announced = (string?)(await service.NextEventAsync(tenant, postingId!)).Body["id"];

        using var again = await client.PostAsJsonAsync(Postings, Posting(link + "#again"), Cancellation);

        again.StatusCode.ShouldBe(HttpStatusCode.OK);
        ((string?)(await again.Content.ReadFromJsonAsync<JsonObject>(Cancellation))!["postingId"]).ShouldBe(postingId);
        (await service.AnyOtherEventAsync(tenant, postingId!, announced!, TimeSpan.FromSeconds(2))).ShouldBeFalse();
        (await CountAsync("postings", tenant)).ShouldBe(1);
        (await CountAsync("outbox", tenant)).ShouldBe(1);
    }

    [Fact]
    public async Task Two_tenants_register_the_same_link_each_for_itself()
    {
        var link = NewLink();
        foreach (var tenant in new[] { Guid.NewGuid(), Guid.NewGuid() })
        {
            using var client = service.SignedInAs(tenant);
            using var response = await client.PostAsJsonAsync(Postings, Posting(link), Cancellation);
            response.StatusCode.ShouldBe(HttpStatusCode.Created);
            var postingId = (string?)(await response.Content.ReadFromJsonAsync<JsonObject>(Cancellation))!["postingId"];
            (await service.NextEventAsync(tenant, postingId!)).Body["tenantId"]!.GetValue<string>().ShouldBe(tenant.ToString());
        }
    }

    [Fact]
    public async Task An_anonymous_visitor_cannot_register_a_posting_in_the_read_only_demonstration()
    {
        using var client = service.Factory.CreateClient();

        using var response = await client.PostAsJsonAsync(Postings, Posting(NewLink()), Cancellation);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task The_postings_path_takes_only_registrations_so_the_pipeline_can_tell_it_reaches_Catalog()
    {
        // The pipeline's check after deploying (.github/workflows/ci.yml): the Funnel API, which
        // answers the rest of the host, would answer 404.
        using var client = service.Factory.CreateClient();

        using var response = await client.GetAsync(Postings, Cancellation);

        response.StatusCode.ShouldBe(HttpStatusCode.MethodNotAllowed);
    }

    [Fact]
    public async Task A_posting_that_breaks_a_rule_is_refused()
    {
        using var client = service.SignedInAs(Guid.NewGuid());

        using var manualWithScore = await client.PostAsJsonAsync(Postings, new
        {
            title = "Backend Engineer",
            company = "Fictitious Ltd",
            url = NewLink(),
            workMode = "Remote",
            origin = "Manual",
            fitScore = 90,
            fitReason = "Good",
        }, Cancellation);
        using var notALink = await client.PostAsJsonAsync(Postings, new
        {
            title = "Backend Engineer",
            company = "Fictitious Ltd",
            url = "ftp://jobs.example/a",
            workMode = "Remote",
            origin = "Manual",
        }, Cancellation);

        manualWithScore.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        notALink.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Health_checks_answer_with_MongoDB_up()
    {
        using var client = service.Factory.CreateClient();

        (await client.GetStringAsync(new Uri("/health/ready", UriKind.Relative), Cancellation)).ShouldBe("Healthy");
        (await client.GetStringAsync(new Uri("/health", UriKind.Relative), Cancellation)).ShouldBe("Healthy");
    }

    private async Task<long> CountAsync(string collection, Guid tenant)
    {
        var database = new MongoClient(service.MongoDbConnectionString).GetDatabase(CatalogDatabase.DatabaseName);
        return await database.GetCollection<BsonDocument>(collection)
            .CountDocumentsAsync(new BsonDocument("TenantId", new BsonBinaryData(tenant, GuidRepresentation.Standard)), cancellationToken: Cancellation);
    }
}
