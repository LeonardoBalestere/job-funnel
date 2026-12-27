using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using JobFunnel.Funnel.Application.Opportunities;
using JobFunnel.Funnel.Application.Tenancy;
using JobFunnel.Funnel.Domain.Tenancy;
using JobFunnel.Funnel.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JobFunnel.Funnel.ServiceTests;

/// <summary>
/// Funnel consumes Catalog's <c>PostingCataloged</c> and puts the posting into the event's tenant's
/// funnel (Funnel rule 1), once, however often the event is delivered.
/// </summary>
[Collection(SharedBroker.Name)]
public sealed class PostingCatalogedTests(FunnelService service, MessagingTests.Broker broker)
{
    private const string RoutingKey = "catalog.posting-cataloged";

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private WebApplicationFactory<Program> Consuming => broker.Publishing(service);

    // Starts the consuming host and waits until its consumer is on the queue, so nothing is
    // published before the queue is there to receive it.
    private async Task ConsumingAsync()
    {
        _ = Consuming.Services;
        await broker.WaitForConsumerAsync("funnel.posting-cataloged");
    }

    private static JsonObject Cataloged(TenantId tenant, string origin = "AutomatedSearch", string? url = null, Guid? id = null, string? postingId = null)
    {
        var link = new Uri(url ?? Postings.NewLink());
        var manual = origin == "Manual";
        return new JsonObject
        {
            ["id"] = (id ?? Guid.CreateVersion7()).ToString(),
            ["tenantId"] = tenant.ToString(),
            ["occurredAt"] = "2026-12-27T03:00:00+00:00",
            ["postingId"] = postingId ?? Opportunities.NewPostingId(),
            ["postingVersion"] = 1,
            ["url"] = link.ToString(),
            ["title"] = "Platform Engineer",
            ["company"] = "Fictitious Ltd",
            ["location"] = "Lisbon, Portugal",
            ["workMode"] = "Remote",
            ["level"] = "Senior",
            ["international"] = true,
            ["salaryText"] = "EUR 65k",
            ["channel"] = "Example Board",
            ["origin"] = origin,
            ["fitScore"] = manual ? null : 77,
            ["fitReason"] = manual ? null : "Fictitious",
            ["publishedAt"] = "2026-12-01",
            ["terms"] = new JsonArray(".NET", "RabbitMQ"),
        };
    }

    private async Task<JsonArray> ListWhenAsync(TenantId tenant, Func<JsonArray, bool> condition)
    {
        using var client = FunnelService.SignedInAs(tenant, Consuming);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        while (true)
        {
            var list = await FunnelApi.ListAsync(client);
            if (condition(list))
            {
                return list;
            }

            await Task.Delay(100, timeout.Token);
        }
    }

    private Task<int> ProcessedAsync(TenantId tenant, string eventId) =>
        MessagingTests.Broker.CountAsync(service, tenant, $"SELECT COUNT(*) FROM funnel.ProcessedEvents WHERE Id = '{Guid.Parse(eventId)}'");

    [Theory]
    [InlineData("AutomatedSearch", "New")]
    [InlineData("EmailAlert", "New")]
    [InlineData("Manual", "ToApply")]
    public async Task A_cataloged_posting_enters_its_tenants_funnel_as_its_origin_decides(string origin, string status)
    {
        var tenant = Opportunities.NewTenant();
        var cataloged = Cataloged(tenant, origin);
        await ConsumingAsync();

        await broker.PublishAsync(RoutingKey, cataloged.ToJsonString());

        var list = await ListWhenAsync(tenant, l => l.Count == 1);
        var item = list.Single()!;
        ((string?)item["postingId"]).ShouldBe((string?)cataloged["postingId"]);
        ((string?)item["status"]).ShouldBe(status);
        ((string?)item["title"]).ShouldBe("Platform Engineer");
        (await ProcessedAsync(tenant, (string)cataloged["id"]!)).ShouldBe(1);
    }

    [Fact]
    public async Task A_redelivered_event_changes_nothing()
    {
        var tenant = Opportunities.NewTenant();
        var cataloged = Cataloged(tenant);
        await ConsumingAsync();

        await broker.PublishAsync(RoutingKey, cataloged.ToJsonString());
        await ListWhenAsync(tenant, l => l.Count == 1);
        await broker.PublishAsync(RoutingKey, cataloged.ToJsonString());
        await WaitUntilQueueIsEmptyAsync();

        var list = await ListWhenAsync(tenant, _ => true);
        list.Count.ShouldBe(1);
        (await ProcessedAsync(tenant, (string)cataloged["id"]!)).ShouldBe(1);
        // The open boards heard of the new Opportunity once, when it was created.
        Boards.ToldTo(tenant).ShouldBe([new OpportunityCreated(Guid.Parse((string)list.Single()!["id"]!), (string)cataloged["postingId"]!)]);
    }

    [Fact]
    public async Task An_event_for_a_posting_already_in_the_funnel_keeps_the_opportunity_and_is_recorded()
    {
        var tenant = Opportunities.NewTenant();
        var link = Postings.NewLink();
        await ConsumingAsync();
        using var client = FunnelService.SignedInAs(tenant, Consuming);
        var postingId = Opportunities.NewPostingId();
        var registered = await service.RegisterAsync(client, Postings.Manual(link), postingId);
        var cataloged = Cataloged(tenant, url: link, postingId: postingId);

        await broker.PublishAsync(RoutingKey, cataloged.ToJsonString());
        await WaitUntilAsync(async () => await ProcessedAsync(tenant, (string)cataloged["id"]!) == 1);

        var list = await FunnelApi.ListAsync(client);
        list.Count.ShouldBe(1);
        ((string?)list.Single()!["id"]).ShouldBe(registered);
        Boards.ToldTo(tenant).ShouldBeEmpty();
    }

    [Fact]
    public async Task An_event_reaches_only_its_own_tenant()
    {
        var tenant = Opportunities.NewTenant();
        var other = Opportunities.NewTenant();
        var cataloged = Cataloged(tenant);
        await ConsumingAsync();

        await broker.PublishAsync(RoutingKey, cataloged.ToJsonString());
        await ListWhenAsync(tenant, l => l.Count == 1);

        using var otherClient = FunnelService.SignedInAs(other, Consuming);
        (await FunnelApi.ListAsync(otherClient)).Count.ShouldBe(0);
        (await ProcessedAsync(other, (string)cataloged["id"]!)).ShouldBe(0);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("null")]
    [InlineData("{}")]
    public async Task An_unreadable_event_is_dead_lettered_and_does_not_block_the_next(string unreadable)
    {
        var tenant = Opportunities.NewTenant();
        await ConsumingAsync();
        var before = await DeadLettersAsync();

        await broker.PublishAsync(RoutingKey, unreadable);
        await broker.PublishAsync(RoutingKey, Cataloged(tenant).ToJsonString());

        var listed = await ListWhenAsync(tenant, l => l.Count == 1);
        await WaitUntilAsync(async () => await DeadLettersAsync() == before + 1);
        listed.Single()!["status"]!.GetValue<string>().ShouldBe("New");
    }

    [Fact]
    public async Task Processing_continues_the_trace_of_the_publication()
    {
        var tenant = Opportunities.NewTenant();
        var trace = ActivityTraceId.CreateRandom();
        var spans = new List<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == Infrastructure.Messaging.FunnelMessaging.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                lock (spans)
                {
                    spans.Add(activity);
                }
            },
        };
        ActivitySource.AddActivityListener(listener);
        await ConsumingAsync();

        var cataloged = Cataloged(tenant);
        await broker.PublishAsync(RoutingKey, cataloged.ToJsonString(), new Dictionary<string, object?>
        {
            ["traceparent"] = Encoding.UTF8.GetBytes($"00-{trace}-{ActivitySpanId.CreateRandom()}-01"),
        });
        await ListWhenAsync(tenant, l => l.Count == 1);

        await WaitUntilAsync(() =>
        {
            lock (spans)
            {
                return Task.FromResult(spans.Any(s => s.Kind == ActivityKind.Consumer && s.TraceId == trace));
            }
        });
        lock (spans)
        {
            // The posting's id is what its trace is found by in Grafana (deploy/README.md).
            spans.Single(s => s.Kind == ActivityKind.Consumer && s.TraceId == trace)
                .GetTagItem("job_funnel.posting_id").ShouldBe((string?)cataloged["postingId"]);
        }
    }

    [Fact]
    public async Task A_second_opportunity_refused_inside_the_consumers_transaction_leaves_the_processed_record_to_commit()
    {
        // The path RegisterPostingHandler takes when another registration wins the race: the
        // repository's insert is refused by the unique index on the posting, inside the
        // consumer's transaction, after the processed-event record was written.
        var tenant = Opportunities.NewTenant();
        var existing = Opportunities.Register(tenant);
        await service.ArrangeAsync(tenant, existing);
        var eventId = Guid.CreateVersion7();

        await using (var scope = Consuming.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<TenantScope>().Bind(tenant);
            var db = scope.ServiceProvider.GetRequiredService<FunnelDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync(Cancellation);
            await db.Database.ExecuteSqlAsync(
                $"INSERT INTO funnel.ProcessedEvents (Id, TenantId, Type, ProcessedAt) VALUES ({eventId}, {tenant.Value}, 'PostingCataloged', SYSDATETIMEOFFSET())",
                Cancellation);

            var second = Domain.Opportunities.Opportunity.Register(tenant, existing.PostingId, Opportunities.Snapshot("Another"), Opportunities.Found);
            (await scope.ServiceProvider.GetRequiredService<IOpportunityRepository>().TryAddAsync(second, Cancellation)).ShouldBeFalse();

            await transaction.CommitAsync(Cancellation);
        }

        (await ProcessedAsync(tenant, eventId.ToString())).ShouldBe(1);
        (await MessagingTests.Broker.CountAsync(service, tenant, "SELECT COUNT(*) FROM funnel.Opportunities")).ShouldBe(1);
    }

    private const string RecatalogedRoutingKey = "catalog.posting-recataloged";

    // PostingRecataloged: the posting's snapshot at a later version, with its aliases.
    private static JsonObject Recataloged(JsonObject cataloged, int version, string title, params string[] aliases)
    {
        var recataloged = cataloged.DeepClone().AsObject();
        recataloged["id"] = Guid.CreateVersion7().ToString();
        recataloged["postingVersion"] = version;
        recataloged["title"] = title;
        recataloged["aliases"] = new JsonArray([.. aliases.Select(a => JsonValue.Create(a))]);
        return recataloged;
    }

    private async Task PublishAndProcessAsync(TenantId tenant, string routingKey, JsonObject message)
    {
        var type = routingKey == RecatalogedRoutingKey ? "PostingRecataloged" : "PostingCataloged";
        await broker.PublishAsync(routingKey, message.ToJsonString(), type: type);
        await WaitUntilAsync(async () => await ProcessedAsync(tenant, (string)message["id"]!) == 1);
    }

    private static JsonObject ByPosting(JsonArray list, string postingId) =>
        list.Single(item => (string?)item!["postingId"] == postingId)!.AsObject();

    [Fact]
    public async Task A_recataloged_posting_updates_the_snapshot_only_from_a_newer_version()
    {
        var tenant = Opportunities.NewTenant();
        var cataloged = Cataloged(tenant);
        await ConsumingAsync();
        await PublishAndProcessAsync(tenant, RoutingKey, cataloged);

        await PublishAndProcessAsync(tenant, RecatalogedRoutingKey, Recataloged(cataloged, 3, "Renamed"));
        await PublishAndProcessAsync(tenant, RecatalogedRoutingKey, Recataloged(cataloged, 2, "Stale"));

        var item = (await ListWhenAsync(tenant, l => l.Count == 1)).Single()!;
        ((string?)item["title"]).ShouldBe("Renamed");
        ((string?)item["status"]).ShouldBe("New");
    }

    [Fact]
    public async Task A_merge_keeps_the_opportunity_further_along_on_the_surviving_posting_and_discards_the_other_as_Duplicate()
    {
        var tenant = Opportunities.NewTenant();
        var survivor = Cataloged(tenant);
        var alias = Cataloged(tenant);
        var survivorId = (string)survivor["postingId"]!;
        var aliasId = (string)alias["postingId"]!;
        await ConsumingAsync();
        await PublishAndProcessAsync(tenant, RoutingKey, survivor);
        await PublishAndProcessAsync(tenant, RoutingKey, alias);
        using var client = FunnelService.SignedInAs(tenant, Consuming);
        var before = await FunnelApi.ListAsync(client);
        var applied = (string)ByPosting(before, aliasId)["id"]!;
        var untouched = (string)ByPosting(before, survivorId)["id"]!;
        await FunnelApi.ChangeStatusOrFailAsync(client, applied, "Applied");

        await PublishAndProcessAsync(tenant, RecatalogedRoutingKey, Recataloged(survivor, 2, "Merged title", aliasId));

        var after = await FunnelApi.ListAsync(client);
        var kept = ByPosting(after, survivorId);
        ((string?)kept["id"]).ShouldBe(applied);
        ((string?)kept["status"]).ShouldBe("Applied");
        ((string?)kept["title"]).ShouldBe("Merged title");
        var discarded = ByPosting(after, aliasId);
        ((string?)discarded["id"]).ShouldBe(untouched);
        ((string?)discarded["status"]).ShouldBe("Discarded");
        ((string?)discarded["discardReason"]).ShouldBe("Duplicate");
        var discard = (await FunnelApi.ReadTransitionsAsync(client, untouched)).Last()!;
        ((string?)discard["actor"]).ShouldBe("System");
    }

    [Fact]
    public async Task A_merge_whose_surviving_posting_is_further_along_discards_the_aliases_opportunity()
    {
        var tenant = Opportunities.NewTenant();
        var survivor = Cataloged(tenant);
        var alias = Cataloged(tenant);
        var survivorId = (string)survivor["postingId"]!;
        var aliasId = (string)alias["postingId"]!;
        await ConsumingAsync();
        await PublishAndProcessAsync(tenant, RoutingKey, survivor);
        await PublishAndProcessAsync(tenant, RoutingKey, alias);
        using var client = FunnelService.SignedInAs(tenant, Consuming);
        var interviewing = (string)ByPosting(await FunnelApi.ListAsync(client), survivorId)["id"]!;
        await FunnelApi.ChangeStatusOrFailAsync(client, interviewing, "Interview");

        await PublishAndProcessAsync(tenant, RecatalogedRoutingKey, Recataloged(survivor, 2, "Platform Engineer", aliasId));

        var after = await FunnelApi.ListAsync(client);
        ((string?)ByPosting(after, survivorId)["id"]).ShouldBe(interviewing);
        ((string?)ByPosting(after, survivorId)["status"]).ShouldBe("Interview");
        ((string?)ByPosting(after, aliasId)["discardReason"]).ShouldBe("Duplicate");
    }

    [Fact]
    public async Task A_merge_with_one_opportunity_on_the_alias_moves_it_to_the_surviving_posting()
    {
        var tenant = Opportunities.NewTenant();
        var alias = Cataloged(tenant);
        var survivorId = Opportunities.NewPostingId();
        await ConsumingAsync();
        await PublishAndProcessAsync(tenant, RoutingKey, alias);
        var survivor = Recataloged(alias, 2, "Platform Engineer", (string)alias["postingId"]!);
        survivor["postingId"] = survivorId;

        await PublishAndProcessAsync(tenant, RecatalogedRoutingKey, survivor);

        var item = (await ListWhenAsync(tenant, l => l.Count == 1)).Single()!;
        ((string?)item["postingId"]).ShouldBe(survivorId);
        ((string?)item["status"]).ShouldBe("New");
    }

    private Task<uint> DeadLettersAsync() => broker.MessageCountAsync("funnel.posting-cataloged.dead");

    private async Task WaitUntilQueueIsEmptyAsync() =>
        await WaitUntilAsync(async () => await broker.MessageCountAsync("funnel.posting-cataloged") == 0);

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        while (!await condition())
        {
            await Task.Delay(100, timeout.Token);
        }
    }
}
