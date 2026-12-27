using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using JobFunnel.Catalog.Infrastructure.Messaging;
using JobFunnel.Messaging;
using Microsoft.Extensions.DependencyInjection;
using RabbitMQ.Client;

namespace JobFunnel.Catalog.ServiceTests;

/// <summary>
/// The owner re-publishes Catalog's outbox to Dashboard's replay queue (ADR 0007): every event goes,
/// in order, as the live one was published, and the live exchange sees none of them.
/// </summary>
public class ReplayTests(CatalogService service)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_replay_sends_the_whole_outbox_to_the_replay_queue_and_nothing_to_the_live_exchange()
    {
        var tenant = Guid.NewGuid();
        using var client = service.SignedInAs(tenant);
        var link = $"https://jobs.example/fictitious/{Guid.NewGuid():N}";
        using var response = await client.PostAsJsonAsync(
            new Uri("/v1/postings", UriKind.Relative),
            new
            {
                title = "Backend Engineer",
                company = "Fictitious Ltd",
                url = link,
                location = "Lisbon, Portugal",
                workMode = "Remote",
                level = "Senior",
                international = true,
                channel = "Example Board",
                origin = "Manual",
                publishedAt = "2026-11-30",
                terms = new[] { new { spelling = ".NET", requirementLevel = "Required" } },
            },
            Cancellation);
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var postingId = (string?)(await response.Content.ReadFromJsonAsync<JsonObject>(Cancellation))!["postingId"];
        var (live, _, _) = await service.NextEventAsync(tenant, postingId!);

        await using var channel = await service.OpenChannelAsync();
        await channel.QueueDeclareAsync(OutboxReplay.DashboardQueue, durable: true, exclusive: false, autoDelete: false, cancellationToken: Cancellation);
        await channel.QueuePurgeAsync(OutboxReplay.DashboardQueue, Cancellation);

        var replayed = await service.Factory.Services.GetRequiredService<CatalogOutboxReplay>().ReplayAsync(Cancellation);

        replayed.ShouldBeGreaterThan(0);
        var messages = new List<(IReadOnlyBasicProperties Properties, JsonObject Body)>();
        while (await channel.BasicGetAsync(OutboxReplay.DashboardQueue, autoAck: true, Cancellation) is { } delivery)
        {
            messages.Add((delivery.BasicProperties, JsonNode.Parse(Encoding.UTF8.GetString(delivery.Body.Span))!.AsObject()));
        }

        messages.Count.ShouldBe(replayed);
        var ours = messages.Single(m => (string?)m.Body["postingId"] == postingId && (string?)m.Body["tenantId"] == tenant.ToString());
        ours.Properties.MessageId.ShouldBe(live.MessageId);
        ours.Properties.Type.ShouldBe("PostingCataloged");
        ours.Properties.Persistent.ShouldBeTrue();
        messages.Select(m => m.Properties.MessageId).ShouldBeUnique();
        (await service.AnyOtherEventAsync(tenant, postingId!, live.MessageId!, TimeSpan.FromSeconds(1))).ShouldBeFalse();
    }

    [Fact]
    public async Task A_replay_refuses_to_run_before_Dashboard_declared_its_replay_queue()
    {
        await using var channel = await service.OpenChannelAsync();
        await channel.QueueDeleteAsync(OutboxReplay.DashboardQueue, cancellationToken: Cancellation);

        await Should.ThrowAsync<InvalidOperationException>(
            () => service.Factory.Services.GetRequiredService<CatalogOutboxReplay>().ReplayAsync(Cancellation));
    }
}
