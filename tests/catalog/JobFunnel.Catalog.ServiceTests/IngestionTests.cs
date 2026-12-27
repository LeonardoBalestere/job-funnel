using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using JobFunnel.Catalog.Domain.Postings;
using JobFunnel.Catalog.Infrastructure.Persistence;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using MongoDB.Bson;
using MongoDB.Driver;

namespace JobFunnel.Catalog.ServiceTests;

/// <summary>
/// The search agent reaches Catalog through the MCP server (ADR 0004): signed in by the owner
/// through the user pool, with the ingestion scope, and limited to listing known ids and
/// submitting new postings.
/// </summary>
public class IngestionTests(CatalogService service)
{
    private static readonly Uri Mcp = new(CatalogService.McpResource);

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static string NewLink() => $"https://jobs.example/searched/{Guid.NewGuid():N}";

    private static Dictionary<string, object?> Posting(string link, string origin = "AutomatedSearch", string title = "Platform Engineer") => new()
    {
        ["title"] = title,
        ["company"] = "Fictitious Ltd",
        ["url"] = link,
        ["location"] = "Remote, Europe",
        ["workMode"] = "Remote",
        ["level"] = "Senior",
        ["international"] = true,
        ["channel"] = "Example Board",
        ["origin"] = origin,
        ["fitScore"] = origin == "Manual" ? null : 82,
        ["fitReason"] = origin == "Manual" ? null : "Fictitious: .NET and messaging",
        ["terms"] = new[] { new { spelling = ".NET", requirementLevel = "Required" }, new { spelling = "Kubernetes", requirementLevel = "NiceToHave" } },
    };

    private static async Task<CallToolResult> SubmitAsync(McpClient agent, params Dictionary<string, object?>[] postings) =>
        await agent.CallToolAsync("submit_postings", new Dictionary<string, object?> { ["postings"] = postings }, cancellationToken: Cancellation);

    private static JsonArray Outcomes(CallToolResult result)
    {
        result.IsError.ShouldNotBe(true, string.Join(" ", result.Content.OfType<TextContentBlock>().Select(c => c.Text)));
        return JsonNode.Parse(result.StructuredContent!.Value.GetRawText())!["outcomes"]!.AsArray();
    }

    private static string IdOf(string link) =>
        NormalizedLink.TryOf(new Uri(link), out var normalized) ? normalized.PostingId : throw new ArgumentException(link);

    private static HttpRequestMessage Initialize(string? token)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, Mcp)
        {
            Content = new StringContent(
                """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"1"}}}""",
                Encoding.UTF8,
                "application/json"),
        };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return request;
    }

    [Fact]
    public async Task Without_a_token_the_server_answers_401_and_points_at_the_user_pool()
    {
        using var client = service.Factory.CreateClient();
        using var request = Initialize(token: null);

        using var response = await client.SendAsync(request, Cancellation);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        var challenge = response.Headers.WwwAuthenticate.ToString();
        challenge.ShouldContain("Bearer", Case.Sensitive, challenge);
        challenge.ShouldContain("resource_metadata=\"http://localhost/.well-known/oauth-protected-resource/mcp\"", Case.Sensitive, challenge);

        var metadata = await client.GetFromJsonAsync<JsonObject>("/.well-known/oauth-protected-resource/mcp", Cancellation);
        ((string?)metadata!["resource"]).ShouldBe(CatalogService.McpResource);
        metadata["authorization_servers"]!.AsArray().Select(s => (string?)s).ShouldBe([IdentityProvider.Issuer]);
        metadata["scopes_supported"]!.AsArray().Select(s => (string?)s).ShouldBe([CatalogService.IngestionScope]);
    }

    [Fact]
    public async Task The_web_apps_owner_token_cannot_call_the_tools()
    {
        using var client = service.Factory.CreateClient();
        using var request = Initialize(IdentityProvider.AccessToken(scope: CatalogService.IngestionScope));

        using var response = await client.SendAsync(request, Cancellation);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        response.Headers.WwwAuthenticate.ToString().ShouldContain("resource_metadata=");
    }

    [Fact]
    public async Task A_connector_token_without_the_ingestion_scope_cannot_call_the_tools()
    {
        using var client = service.Factory.CreateClient();
        using var request = Initialize(IdentityProvider.AccessToken(clientId: CatalogService.SearchAgentClientId, scope: "openid"));

        using var response = await client.SendAsync(request, Cancellation);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task A_connector_token_of_anyone_but_the_owner_cannot_call_the_tools()
    {
        using var client = service.Factory.CreateClient();
        using var request = Initialize(IdentityProvider.AccessToken(
            subject: Guid.NewGuid(), clientId: CatalogService.SearchAgentClientId, scope: CatalogService.IngestionScope));

        using var response = await client.SendAsync(request, Cancellation);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task The_agent_sees_only_the_four_append_only_tools()
    {
        await using var agent = await service.SearchAgentAsync(Guid.NewGuid());

        var tools = await agent.ListToolsAsync(cancellationToken: Cancellation);

        tools.Select(t => t.Name).Order(StringComparer.Ordinal).ShouldBe(["list_posting_ids", "read_taxonomy", "submit_postings", "suggest_mapping"]);
    }

    [Fact]
    public async Task A_submitted_posting_is_cataloged_announced_and_listed_and_a_resubmission_changes_nothing()
    {
        var tenant = Guid.NewGuid();
        await using var agent = await service.SearchAgentAsync(tenant);
        var link = NewLink();

        var first = Outcomes(await SubmitAsync(agent, Posting(link)));

        var postingId = (string?)first.Single()!["postingId"];
        postingId.ShouldBe(IdOf(link));
        ((string?)first.Single()!["result"]).ShouldBe("Cataloged");
        var (_, routingKey, body) = await service.NextEventAsync(tenant, postingId!);
        routingKey.ShouldBe("catalog.posting-cataloged");
        ((string?)body["origin"]).ShouldBe("AutomatedSearch");
        ((int)body["fitScore"]!).ShouldBe(82);

        var again = Outcomes(await SubmitAsync(agent, Posting(link + "?utm_source=alert", title: "Changed title")));
        ((string?)again.Single()!["result"]).ShouldBe("AlreadyKnown");
        (await service.AnyOtherEventAsync(tenant, postingId!, except: (string)body["id"]!, TimeSpan.FromSeconds(1))).ShouldBeFalse();

        var listed = await agent.CallToolAsync("list_posting_ids", cancellationToken: Cancellation);
        JsonNode.Parse(listed.StructuredContent!.Value.GetRawText())!["ids"]!.AsArray().Select(i => (string?)i).ShouldBe([postingId]);
    }

    [Fact]
    public async Task A_submitted_postings_event_continues_the_trace_of_the_agents_call()
    {
        var tenant = Guid.NewGuid();
        var trace = System.Diagnostics.ActivityTraceId.CreateRandom();
        await using var agent = await service.SearchAgentAsync(tenant, traceParent: $"00-{trace}-{System.Diagnostics.ActivitySpanId.CreateRandom()}-01");

        var postingId = (string?)Outcomes(await SubmitAsync(agent, Posting(NewLink()))).Single()!["postingId"];

        // Funnel's and Dashboard's consumers continue the trace this header carries, so one trace
        // follows the posting from the agent's call through the broker.
        var (properties, _, _) = await service.NextEventAsync(tenant, postingId!);
        var traceParent = Encoding.UTF8.GetString((byte[])properties.Headers!["traceparent"]!);
        System.Diagnostics.ActivityContext.Parse(traceParent, null).TraceId.ShouldBe(trace);
    }

    [Fact]
    public async Task A_posting_whose_id_is_another_postings_alias_changes_nothing()
    {
        var tenant = Guid.NewGuid();
        var merged = NewLink();
        var collection = new MongoClient(service.MongoDbConnectionString)
            .GetDatabase(CatalogDatabase.DatabaseName).GetCollection<BsonDocument>("postings");
        await collection.InsertOneAsync(
            new BsonDocument
            {
                ["TenantId"] = new BsonBinaryData(tenant, GuidRepresentation.Standard),
                ["PostingId"] = "0123456789abcdef",
                ["Aliases"] = new BsonArray { IdOf(merged) },
            },
            cancellationToken: Cancellation);
        await using var agent = await service.SearchAgentAsync(tenant);

        var outcome = Outcomes(await SubmitAsync(agent, Posting(merged))).Single()!;

        ((string?)outcome["result"]).ShouldBe("AlreadyKnown");
        var listed = await agent.CallToolAsync("list_posting_ids", cancellationToken: Cancellation);
        JsonNode.Parse(listed.StructuredContent!.Value.GetRawText())!["ids"]!.AsArray().Select(i => (string?)i)
            .Order(StringComparer.Ordinal).ShouldBe(new[] { "0123456789abcdef", IdOf(merged) }.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_posting_that_breaks_a_rule_is_rejected_without_losing_the_others()
    {
        var tenant = Guid.NewGuid();
        await using var agent = await service.SearchAgentAsync(tenant);
        var good = NewLink();
        var noFitReason = Posting(NewLink());
        noFitReason["fitReason"] = null;

        var outcomes = Outcomes(await SubmitAsync(agent, Posting(NewLink(), origin: "Manual"), noFitReason, Posting("ftp://jobs.example/x"), Posting(good)));

        outcomes.Select(o => (string?)o!["result"]).ShouldBe(["Rejected", "Rejected", "Rejected", "Cataloged"]);
        ((string?)outcomes[0]!["reason"]).ShouldNotBeNullOrWhiteSpace();
        ((string?)outcomes[3]!["postingId"]).ShouldBe(IdOf(good));
    }

    [Fact]
    public async Task A_batch_over_the_limit_is_refused_whole()
    {
        var tenant = Guid.NewGuid();
        await using var agent = await service.SearchAgentAsync(tenant, builder => builder.UseSetting("Ingestion:BatchLimit", "2"));

        var result = await SubmitAsync(agent, Posting(NewLink()), Posting(NewLink()), Posting(NewLink()));

        result.IsError.ShouldBe(true);
        result.Content.OfType<TextContentBlock>().Single().Text.ShouldContain("at most 2");
        var listed = await agent.CallToolAsync("list_posting_ids", cancellationToken: Cancellation);
        JsonNode.Parse(listed.StructuredContent!.Value.GetRawText())!["ids"]!.AsArray().ShouldBeEmpty();
    }

    [Fact]
    public async Task Once_the_days_quota_is_used_up_a_batch_is_refused()
    {
        var tenant = Guid.NewGuid();
        await using var agent = await service.SearchAgentAsync(tenant, builder => builder.UseSetting("Ingestion:DailyQuota", "3"));

        Outcomes(await SubmitAsync(agent, Posting(NewLink()), Posting(NewLink())));
        var refused = await SubmitAsync(agent, Posting(NewLink()), Posting(NewLink()));
        var fits = await SubmitAsync(agent, Posting(NewLink()));

        refused.IsError.ShouldBe(true);
        refused.Content.OfType<TextContentBlock>().Single().Text.ShouldContain("quota");
        Outcomes(fits).Single()!["result"]!.GetValue<string>().ShouldBe("Cataloged");
        (await SubmitAsync(agent, Posting(NewLink()))).IsError.ShouldBe(true);
    }

    [Fact]
    public async Task Each_accepted_batch_and_its_postings_are_counted_for_the_no_ingestion_alert()
    {
        var tenant = Guid.NewGuid();
        await using var agent = await service.SearchAgentAsync(tenant, builder => builder.UseSetting("Ingestion:BatchLimit", "2"));
        var counted = new System.Collections.Concurrent.ConcurrentDictionary<string, long>();
        using var listener = new System.Diagnostics.Metrics.MeterListener
        {
            InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == "JobFunnel.Catalog.Ingestion")
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            },
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
        {
            var result = tags.ToArray().FirstOrDefault(tag => tag.Key == "result").Value;
            counted.AddOrUpdate($"{instrument.Name}{(result is null ? "" : $":{result}")}", value, (_, total) => total + value);
        });
        listener.Start();

        await SubmitAsync(agent, Posting(NewLink(), origin: "Manual"), Posting(NewLink()));
        await SubmitAsync(agent, Posting(NewLink()), Posting(NewLink()), Posting(NewLink()));

        counted.GetValueOrDefault("job_funnel_ingestion_batches").ShouldBe(1, "a refused batch is not ingestion");
        counted.GetValueOrDefault("job_funnel_ingested_postings:Cataloged").ShouldBe(1);
        counted.GetValueOrDefault("job_funnel_ingested_postings:Rejected").ShouldBe(1);
    }
}
