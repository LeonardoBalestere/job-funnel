using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using JobFunnel.Catalog.Domain.Postings;
using JobFunnel.Catalog.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using MongoDB.Bson;
using MongoDB.Driver;

namespace JobFunnel.Catalog.ServiceTests;

/// <summary>
/// A posting's terms and Channel resolve against the owner's Taxonomy; what it does not know waits,
/// under the name it was received with, and the search agent reads the Taxonomy and proposes
/// mappings without changing it.
/// </summary>
public class TaxonomyTests(CatalogService service)
{
    private static readonly Uri Postings = new("/v1/postings", UriKind.Relative);

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private IMongoDatabase Database => new MongoClient(service.MongoDbConnectionString).GetDatabase(CatalogDatabase.DatabaseName);

    private static BsonBinaryData Tenant(Guid tenant) => new(tenant, GuidRepresentation.Standard);

    private static object Posting(string channel, params object[] terms) => new
    {
        title = "Backend Engineer",
        company = "Fictitious Ltd",
        url = $"https://jobs.example/taxonomy/{Guid.NewGuid():N}",
        workMode = "Remote",
        channel,
        origin = "Manual",
        terms,
    };

    private async Task AddTermAsync(Guid tenant, string id, string name, params string[] spellings)
    {
        var all = spellings.Prepend(name).ToList();
        await Database.GetCollection<BsonDocument>("terms").InsertOneAsync(
            new BsonDocument
            {
                ["_id"] = id,
                ["TenantId"] = Tenant(tenant),
                ["Name"] = name,
                ["Category"] = "Platform",
                ["Spellings"] = new BsonArray(all),
                ["Keys"] = new BsonArray(all.Select(s => s.ToLowerInvariant())),
                ["Coverage"] = "Have",
                ["Evidence"] = "Private evidence",
                ["UpdatedAt"] = DateTime.UtcNow,
                ["Version"] = 1,
            },
            cancellationToken: Cancellation);
    }

    private async Task AddChannelAsync(Guid tenant, string id, string name, params string[] aliases)
    {
        var all = aliases.Prepend(name).ToList();
        await Database.GetCollection<BsonDocument>("channels").InsertOneAsync(
            new BsonDocument
            {
                ["_id"] = id,
                ["TenantId"] = Tenant(tenant),
                ["Name"] = name,
                ["Aliases"] = new BsonArray(aliases),
                ["Keys"] = new BsonArray(all.Select(s => s.ToLowerInvariant())),
            },
            cancellationToken: Cancellation);
    }

    private async Task<JsonObject> RegisterAsync(Guid tenant, object posting)
    {
        using var client = service.SignedInAs(tenant);
        using var response = await client.PostAsJsonAsync(Postings, posting, Cancellation);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Cancellation));
        var postingId = (string)(await response.Content.ReadFromJsonAsync<JsonObject>(Cancellation))!["postingId"]!;
        return (await service.NextEventAsync(tenant, postingId)).Body;
    }

    private static JsonNode Structured(CallToolResult result)
    {
        result.IsError.ShouldNotBe(true, string.Join(" ", result.Content.OfType<TextContentBlock>().Select(c => c.Text)));
        return JsonNode.Parse(result.StructuredContent!.Value.GetRawText())!;
    }

    [Fact]
    public async Task Unknown_terms_and_channel_are_announced_under_the_names_received_and_none_is_classified()
    {
        var tenant = Guid.NewGuid();

        var body = await RegisterAsync(tenant, Posting("Some Board", new { spelling = "Kafka", requirementLevel = "Required" }));

        body["terms"]!.AsArray().Select(t => (string?)t).ShouldBe(["Kafka"]);
        body["classifiedTerms"]!.AsArray().ShouldBeEmpty();
        ((string?)body["channel"]).ShouldBe("Some Board");
        body["channelId"].ShouldBeNull();
    }

    [Fact]
    public async Task Known_spellings_and_channel_are_announced_by_their_canonical_names_ids_and_levels()
    {
        var tenant = Guid.NewGuid();
        await AddTermAsync(tenant, "term-dotnet", ".NET Core", "dotnet core");
        await AddChannelAsync(tenant, "channel-linkedin", "LinkedIn", "linked in");

        var body = await RegisterAsync(tenant, Posting(
            "Linked  In",
            new { spelling = "DotNet Core", requirementLevel = "Mentioned" },
            new { spelling = "dotnet   core", requirementLevel = "Required" },
            new { spelling = "Kafka", requirementLevel = "NiceToHave" }));

        body["terms"]!.AsArray().Select(t => (string?)t).ShouldBe([".NET Core", "Kafka"]);
        var classified = body["classifiedTerms"]!.AsArray().Single()!;
        ((string?)classified["termId"]).ShouldBe("term-dotnet");
        ((string?)classified["name"]).ShouldBe(".NET Core");
        ((string?)classified["requirementLevel"]).ShouldBe("Required");
        ((string?)body["channel"]).ShouldBe("LinkedIn");
        ((string?)body["channelId"]).ShouldBe("channel-linkedin");
    }

    [Fact]
    public async Task Punctuation_keeps_spellings_apart()
    {
        var tenant = Guid.NewGuid();
        await AddTermAsync(tenant, "term-csharp", "C#");

        var body = await RegisterAsync(tenant, Posting("", new { spelling = "C", requirementLevel = "Required" }));

        body["classifiedTerms"]!.AsArray().ShouldBeEmpty();
    }

    [Fact]
    public async Task The_agent_reads_its_tenants_taxonomy_without_coverage_or_evidence()
    {
        var tenant = Guid.NewGuid();
        await AddTermAsync(tenant, $"term-{tenant:N}", "ASP.NET Core", "aspnet core");
        await AddChannelAsync(tenant, $"channel-{tenant:N}", "Gupy");
        await AddTermAsync(Guid.NewGuid(), $"term-other-{tenant:N}", "Someone else's term");
        await using var agent = await service.SearchAgentAsync(tenant);

        var taxonomy = Structured(await agent.CallToolAsync("read_taxonomy", cancellationToken: Cancellation));

        var term = taxonomy["terms"]!.AsArray().Single()!;
        ((string?)term["name"]).ShouldBe("ASP.NET Core");
        term["spellings"]!.AsArray().Select(s => (string?)s).ShouldBe(["ASP.NET Core", "aspnet core"]);
        term.AsObject().ContainsKey("coverage").ShouldBeFalse();
        term.AsObject().ContainsKey("evidence").ShouldBeFalse();
        ((string?)taxonomy["channels"]!.AsArray().Single()!["name"]).ShouldBe("Gupy");
    }

    [Fact]
    public async Task A_proposal_is_recorded_once_and_never_changes_the_taxonomy()
    {
        var tenant = Guid.NewGuid();
        var termId = $"term-{tenant:N}";
        await AddTermAsync(tenant, termId, ".NET Core");
        await using var agent = await service.SearchAgentAsync(tenant);

        var outcomes = Structured(await agent.CallToolAsync(
            "suggest_mapping",
            new Dictionary<string, object?>
            {
                ["proposals"] = new object[]
                {
                    new { kind = "Term", rawValue = "dotnet core", suggestedTargetId = termId },
                    new { kind = "Term", rawValue = "DotNet  Core", suggestedNewName = "Something else" },
                    new { kind = "Term", rawValue = ".net core", suggestedNewName = "Duplicate" },
                    new { kind = "Channel", rawValue = "Some Board", suggestedTargetId = "no-such-channel" },
                    new { kind = "Channel", rawValue = "Some Board", suggestedTargetId = "x", suggestedNewName = "both" },
                    new { kind = "Channel", rawValue = "Some Board", suggestedNewName = "Some Board" },
                },
            },
            cancellationToken: Cancellation))["outcomes"]!.AsArray().Select(o => (string?)o).ToList();

        outcomes.ShouldBe(["Recorded", "AlreadySuggested", "AlreadyKnown", "Rejected", "Rejected", "Recorded"]);
        var stored = await Database.GetCollection<BsonDocument>("mapping_suggestions")
            .Find(new BsonDocument("TenantId", Tenant(tenant)))
            .SortBy(d => d["Kind"])
            .ToListAsync(Cancellation);
        stored.Select(d => (d["Kind"].AsString, d["RawValue"].AsString, d["Status"].AsString)).ShouldBe(
        [
            ("Channel", "Some Board", "Pending"),
            ("Term", "dotnet core", "Pending"),
        ]);
        stored[1]["SuggestedTargetId"].AsString.ShouldBe(termId);
        (await Database.GetCollection<BsonDocument>("terms").CountDocumentsAsync(new BsonDocument("TenantId", Tenant(tenant)), cancellationToken: Cancellation)).ShouldBe(1);
    }

    [Fact]
    public async Task More_than_fifty_proposals_are_refused()
    {
        await using var agent = await service.SearchAgentAsync(Guid.NewGuid());

        var refused = await agent.CallToolAsync(
            "suggest_mapping",
            new Dictionary<string, object?> { ["proposals"] = Enumerable.Range(0, 51).Select(i => new { kind = "Term", rawValue = $"t{i}", suggestedNewName = $"T{i}" }).ToArray() },
            cancellationToken: Cancellation);

        refused.IsError.ShouldBe(true);
    }

    [Fact]
    public async Task A_posting_stored_before_the_taxonomy_is_rewritten_once_at_start_and_stays_readable()
    {
        var tenant = Guid.NewGuid();
        var postings = Database.GetCollection<BsonDocument>("postings");
        var link = $"https://jobs.example/earlier/{Guid.NewGuid():N}";
        var postingId = NormalizedLink.TryOf(new Uri(link), out var normalized) ? normalized.PostingId : throw new InvalidOperationException(link);
        await postings.InsertOneAsync(
            new BsonDocument
            {
                ["TenantId"] = Tenant(tenant),
                ["PostingId"] = postingId,
                ["Aliases"] = new BsonArray(),
                ["Version"] = 1,
                ["Link"] = link,
                ["Title"] = "Earlier Engineer",
                ["Company"] = "Earlier Ltd",
                ["Location"] = "",
                ["WorkMode"] = "Remote",
                ["Level"] = "",
                ["International"] = false,
                ["SalaryText"] = "",
                ["Channel"] = "Example Board",
                ["Origin"] = "Manual",
                ["Terms"] = new BsonArray { ".NET", "SQL  Server" },
                ["CatalogedAt"] = DateTime.UtcNow,
                ["MatchKey"] = "earlier ltd|earlier engineer",
            },
            cancellationToken: Cancellation);
        var catalog = service.Factory.Services.GetRequiredService<CatalogDatabase>();

        // As every process does when it starts; twice, as two pods or a restart would.
        await catalog.EnsureIndexesAsync(Cancellation);
        await catalog.EnsureIndexesAsync(Cancellation);

        var stored = await postings.Find(new BsonDocument { ["TenantId"] = Tenant(tenant), ["PostingId"] = postingId }).SingleAsync(Cancellation);
        stored["Version"].AsInt32.ShouldBe(1);
        stored["ChannelKey"].AsString.ShouldBe("example board");
        stored["Terms"].AsBsonArray.Select(t => (t["Spelling"].AsString, t["Key"].AsString, t["Level"].AsString, t["TermId"].IsBsonNull)).ShouldBe(
        [
            (".NET", ".net", "Mentioned", true),
            ("SQL  Server", "sql server", "Mentioned", true),
        ]);

        // Still a posting Catalog reads and knows: registering its link again changes nothing.
        using var client = service.SignedInAs(tenant);
        using var again = await client.PostAsJsonAsync(
            Postings,
            new { title = "Earlier Engineer", company = "Earlier Ltd", url = link, workMode = "Remote", origin = "Manual" },
            Cancellation);
        again.StatusCode.ShouldBe(HttpStatusCode.OK);
    }
}
