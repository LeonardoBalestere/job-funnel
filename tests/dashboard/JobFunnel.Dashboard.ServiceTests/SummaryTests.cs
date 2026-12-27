using System.Net;
using System.Text.Json;

namespace JobFunnel.Dashboard.ServiceTests;

/// <summary>
/// The summary as the web app reads it: anonymous requests read the demonstration tenant, the
/// cached summary goes stale with the tenant's next event, and Redis being down or restarted costs
/// only the cache.
/// </summary>
public class SummaryTests(DashboardService service)
{
    private static readonly Guid Demonstration = Guid.Parse("d3e0f1a2-5b6c-4d7e-8f90-a1b2c3d4e5f6");

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    // A posting found 30 days ago and applied to 20 days ago, through a channel of its own, so a
    // test can tell its own Opportunity in the tenant's summary.
    private async Task PublishAppliedAsync(Guid tenant, string channel)
    {
        var postingId = Guid.NewGuid().ToString("N")[..16];
        var now = DateTimeOffset.UtcNow;
        await service.PublishAsync("PostingCataloged", "catalog.posting-cataloged", new
        {
            id = Guid.NewGuid(),
            tenantId = tenant,
            occurredAt = now.AddDays(-30),
            postingId,
            postingVersion = 1,
            channel,
            origin = "AutomatedSearch",
            level = "Senior",
            international = false,
            fitScore = 70,
            classifiedTerms = Array.Empty<object>(),
        });
        await service.PublishAsync("OpportunityStatusChanged", "funnel.opportunity-status-changed", new
        {
            id = Guid.NewGuid(),
            tenantId = tenant,
            occurredAt = now.AddDays(-20),
            opportunityId = Guid.NewGuid(),
            opportunityVersion = 2,
            fromStatus = "New",
            toStatus = "Applied",
            actor = "Owner",
            voidedEarlierTransitions = false,
            postingId,
        });
    }

    private async Task<JsonElement> SummaryAsync(string query = "")
    {
        using var client = service.Factory.CreateClient();
        using var response = await client.GetAsync(new Uri($"/v1/dashboard/summary{query}", UriKind.Relative), Cancellation);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(Cancellation)).RootElement.Clone();
    }

    private static bool HasChannel(JsonElement summary, string channel) =>
        summary.GetProperty("responseByChannel").EnumerateArray().Any(c => c.GetProperty("channel").GetString() == channel);

    private async Task WaitForChannelAsync(string channel) =>
        await DashboardService.WaitUntilAsync(async () => HasChannel(await SummaryAsync(), channel));

    [Fact]
    public async Task An_anonymous_visitor_reads_the_demonstration_tenants_metrics_only()
    {
        var demonstration = $"Demo-{Guid.NewGuid():N}";
        var owners = $"Owner-{Guid.NewGuid():N}";
        await PublishAppliedAsync(Guid.NewGuid(), owners);
        await PublishAppliedAsync(Demonstration, demonstration);

        await WaitForChannelAsync(demonstration);
        var summary = await SummaryAsync();
        HasChannel(summary, owners).ShouldBeFalse();
        summary.GetProperty("periodDays").GetInt32().ShouldBe(30);
        summary.GetProperty("newPerDay").GetArrayLength().ShouldBe(30);
        summary.GetProperty("conversion")[0].GetProperty("status").GetString().ShouldBe("New");
        summary.GetProperty("responseByChannel").EnumerateArray()
            .Single(c => c.GetProperty("channel").GetString() == demonstration)
            .GetProperty("applied").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task A_cached_summary_is_replaced_once_an_event_for_the_tenant_arrives()
    {
        var first = $"First-{Guid.NewGuid():N}";
        await PublishAppliedAsync(Demonstration, first);
        await WaitForChannelAsync(first);
        (await service.CachedSummariesAsync(Demonstration)).ShouldBeGreaterThan(0);

        var second = $"Second-{Guid.NewGuid():N}";
        await PublishAppliedAsync(Demonstration, second);

        await WaitForChannelAsync(second);
    }

    [Fact]
    public async Task Each_period_is_cached_on_its_own()
    {
        (await SummaryAsync("?days=7")).GetProperty("newPerDay").GetArrayLength().ShouldBe(7);
        (await SummaryAsync("?days=90")).GetProperty("newPerDay").GetArrayLength().ShouldBe(90);
        (await SummaryAsync("?days=7")).GetProperty("periodDays").GetInt32().ShouldBe(7);
    }

    [Theory]
    [InlineData("?days=6")]
    [InlineData("?days=91")]
    public async Task A_period_outside_a_week_to_ninety_days_is_refused(string query)
    {
        using var client = service.Factory.CreateClient();
        using var response = await client.GetAsync(new Uri($"/v1/dashboard/summary{query}", UriKind.Relative), Cancellation);
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task With_Redis_down_the_summary_is_computed_and_once_Redis_restarts_it_is_cached_again()
    {
        var whileDown = $"WhileDown-{Guid.NewGuid():N}";
        await service.WithRedisDownAsync(async () =>
        {
            await PublishAppliedAsync(Demonstration, whileDown);
            await WaitForChannelAsync(whileDown);
            await DashboardService.WaitUntilAsync(async () =>
            {
                // A request while Redis is down still answers, from MongoDB.
                await SummaryAsync();
                return true;
            });
        });

        // The restart lost the cache, and nothing else: the Timeline is still there.
        await WaitForChannelAsync(whileDown);
        var afterRestart = $"AfterRestart-{Guid.NewGuid():N}";
        await PublishAppliedAsync(Demonstration, afterRestart);
        await WaitForChannelAsync(afterRestart);
        await DashboardService.WaitUntilAsync(async () =>
        {
            await SummaryAsync();
            return await service.CachedSummariesAsync(Demonstration) > 0;
        }, seconds: 30);
    }

    [Fact]
    public async Task The_OpenAPI_document_describes_the_summary()
    {
        using var client = service.Factory.CreateClient();
        var document = JsonDocument.Parse(await client.GetStringAsync(new Uri("/openapi/v1.json", UriKind.Relative), Cancellation)).RootElement;

        document.GetProperty("paths").TryGetProperty("/v1/dashboard/summary", out _).ShouldBeTrue();
        document.GetProperty("components").GetProperty("schemas").TryGetProperty("DashboardSummary", out _).ShouldBeTrue();
    }
}
