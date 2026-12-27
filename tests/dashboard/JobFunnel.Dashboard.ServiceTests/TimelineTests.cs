using System.Collections.Concurrent;
using System.Diagnostics;
using MongoDB.Bson;

namespace JobFunnel.Dashboard.ServiceTests;

/// <summary>
/// Dashboard keeps one Timeline per Opportunity from Catalog's and Funnel's events, and the Term
/// Coverage from Catalog's, each event applied once whatever the order or the redeliveries.
/// </summary>
public class TimelineTests(DashboardService service)
{
    private static readonly DateTimeOffset Found = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private static object Cataloged(Guid tenant, string postingId, int version = 1, string channel = "LinkedIn") => new
    {
        id = Guid.NewGuid(),
        tenantId = tenant,
        occurredAt = Found.AddDays(version - 1),
        postingId,
        postingVersion = version,
        url = $"https://jobs.example/{postingId}",
        title = "Backend Engineer",
        company = "Fictitious Ltd",
        location = "",
        workMode = "Remote",
        level = "Senior",
        international = true,
        salaryText = "",
        channel,
        origin = "AutomatedSearch",
        fitScore = 82,
        fitReason = "Fictitious",
        terms = new[] { ".NET Core", "Kafka" },
        channelId = (string?)null,
        classifiedTerms = new[] { new { termId = "term-dotnet", name = ".NET Core", requirementLevel = "Required" } },
    };

    private static object StatusChanged(Guid tenant, string postingId, Guid opportunity, int version, string from, string to, int day, string? reason = null, bool voided = false) => new
    {
        id = Guid.NewGuid(),
        tenantId = tenant,
        occurredAt = Found.AddDays(day),
        opportunityId = opportunity,
        opportunityVersion = version,
        transitionId = Guid.NewGuid(),
        fromStatus = from,
        toStatus = to,
        discardReason = reason,
        actor = "Owner",
        voidedEarlierTransitions = voided,
        postingId,
    };

    private static string NewPostingId() => Guid.NewGuid().ToString("N")[..16];

    private static List<string> Stages(BsonDocument timeline) => [.. timeline["StagesReached"].AsBsonArray.Select(s => s["Status"].AsString)];

    [Fact]
    public async Task Applying_a_posting_continues_the_trace_it_was_published_in()
    {
        var tenant = Guid.NewGuid();
        var postingId = NewPostingId();
        var trace = ActivityTraceId.CreateRandom();
        var spans = new ConcurrentQueue<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == JobFunnel.Dashboard.Api.Messaging.DashboardMessaging.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                if (activity.TraceId == trace)
                {
                    spans.Enqueue(activity);
                }
            },
        };
        ActivitySource.AddActivityListener(listener);

        await service.PublishAsync("PostingCataloged", "catalog.posting-cataloged", Cataloged(tenant, postingId), $"00-{trace}-{ActivitySpanId.CreateRandom()}-01");

        await DashboardService.WaitUntilAsync(() => Task.FromResult(!spans.IsEmpty));
        var span = spans.Single();
        span.Kind.ShouldBe(ActivityKind.Consumer);
        // The posting's id is what its trace is found by in Grafana (deploy/README.md).
        span.GetTagItem("job_funnel.posting_id").ShouldBe(postingId);
    }

    [Fact]
    public async Task A_posting_and_its_opportunitys_changes_make_its_timeline()
    {
        var tenant = Guid.NewGuid();
        var postingId = NewPostingId();
        var opportunity = Guid.NewGuid();

        await service.PublishAsync("PostingCataloged", "catalog.posting-cataloged", Cataloged(tenant, postingId));
        await service.PublishAsync("OpportunityStatusChanged", "funnel.opportunity-status-changed", StatusChanged(tenant, postingId, opportunity, 2, "New", "Interview", day: 3));

        var timeline = await service.TimelineWhenAsync(tenant, postingId, t => t["OpportunityVersion"].AsInt32 == 2);
        Stages(timeline).ShouldBe(["New", "ToApply", "Applied", "Interview"]);
        timeline["CurrentStatus"].AsString.ShouldBe("Interview");
        timeline["Channel"].AsString.ShouldBe("LinkedIn");
        timeline["FitScore"].AsInt32.ShouldBe(82);
        timeline["Terms"].AsBsonArray.Single()["TermId"].AsString.ShouldBe("term-dotnet");
        timeline["AppliedAt"].ToUniversalTime().ShouldBe(Found.AddDays(3).UtcDateTime);
    }

    [Fact]
    public async Task A_redelivered_or_late_event_changes_nothing_and_a_correction_voids_stages()
    {
        var tenant = Guid.NewGuid();
        var postingId = NewPostingId();
        var opportunity = Guid.NewGuid();
        var applied = StatusChanged(tenant, postingId, opportunity, 2, "New", "Applied", day: 1);

        await service.PublishAsync("PostingCataloged", "catalog.posting-cataloged", Cataloged(tenant, postingId));
        await service.PublishAsync("OpportunityStatusChanged", "funnel.opportunity-status-changed", applied);
        await service.PublishAsync("OpportunityStatusChanged", "funnel.opportunity-status-changed", StatusChanged(tenant, postingId, opportunity, 3, "Applied", "ToApply", day: 2, voided: true));
        await service.PublishAsync("OpportunityStatusChanged", "funnel.opportunity-status-changed", applied);
        await service.PublishAsync("PostingCataloged", "catalog.posting-cataloged", Cataloged(tenant, postingId, channel: "Changed"));
        await service.PublishAsync("PostingRecataloged", "catalog.posting-recataloged", Cataloged(tenant, postingId, version: 2, channel: "Gupy"));

        var timeline = await service.TimelineWhenAsync(tenant, postingId, t => t["OpportunityVersion"].AsInt32 == 3 && t["PostingVersion"].AsInt32 == 2);
        await Task.Delay(500, TestContext.Current.CancellationToken);
        timeline = (await service.TimelineAsync(tenant, postingId))!;
        Stages(timeline).ShouldBe(["New", "ToApply"]);
        timeline["CurrentStatus"].AsString.ShouldBe("ToApply");
        timeline["AppliedAt"].IsBsonNull.ShouldBeTrue();
        timeline["Channel"].AsString.ShouldBe("Gupy");
    }

    [Fact]
    public async Task Term_coverage_follows_the_newest_taxonomy_change_and_a_merged_term_is_removed()
    {
        var tenant = Guid.NewGuid();
        object Changed(int version, string coverage, string? mergedInto = null) => new
        {
            id = Guid.NewGuid(),
            tenantId = tenant,
            occurredAt = Found.AddDays(version),
            termId = "term-docker",
            termVersion = version,
            name = "Docker",
            category = "Platform",
            coverage,
            mergedIntoTermId = mergedInto,
        };

        await service.PublishAsync("TaxonomyChanged", "catalog.taxonomy-changed", Changed(2, "Partial"));
        await service.PublishAsync("TaxonomyChanged", "catalog.taxonomy-changed", Changed(1, "Unconfirmed"));
        await DashboardService.WaitUntilAsync(async () => (await service.TermCoverageAsync(tenant, "term-docker")) is { } t && t["TermVersion"].AsInt32 == 2);
        await Task.Delay(500, TestContext.Current.CancellationToken);
        (await service.TermCoverageAsync(tenant, "term-docker"))!["Coverage"].AsString.ShouldBe("Partial");

        await service.PublishAsync("TaxonomyChanged", "catalog.taxonomy-changed", Changed(3, "Partial", mergedInto: "term-containers"));
        await DashboardService.WaitUntilAsync(async () => (await service.TermCoverageAsync(tenant, "term-docker"))!["Removed"].AsBoolean);
    }

    [Fact]
    public async Task An_unreadable_event_is_dead_lettered_and_the_rest_go_on()
    {
        var before = await service.DeadLettersAsync();
        var tenant = Guid.NewGuid();
        var postingId = NewPostingId();

        await service.PublishRawAsync("PostingCataloged", "catalog.posting-cataloged", "not json");
        await service.PublishAsync("PostingCataloged", "catalog.posting-cataloged", Cataloged(tenant, postingId));

        await service.TimelineWhenAsync(tenant, postingId, _ => true);
        await DashboardService.WaitUntilAsync(async () => await service.DeadLettersAsync() == before + 1);
    }

    [Fact]
    public async Task A_status_change_from_before_events_carried_the_posting_id_is_skipped_without_a_dead_letter()
    {
        var before = await service.DeadLettersAsync();
        var tenant = Guid.NewGuid();
        var postingId = NewPostingId();

        await service.PublishRawAsync(
            "OpportunityStatusChanged",
            "funnel.opportunity-status-changed",
            $$"""{"id":"{{Guid.NewGuid()}}","tenantId":"{{tenant}}","occurredAt":"2026-12-01T09:00:00Z","opportunityId":"{{Guid.NewGuid()}}","opportunityVersion":2,"fromStatus":"New","toStatus":"Applied","actor":"Owner","voidedEarlierTransitions":false}""");
        await service.PublishAsync("PostingCataloged", "catalog.posting-cataloged", Cataloged(tenant, postingId));

        await service.TimelineWhenAsync(tenant, postingId, _ => true);
        (await service.DeadLettersAsync()).ShouldBe(before);
    }

    [Fact]
    public async Task Replaying_the_producers_outboxes_twice_gives_the_same_timelines()
    {
        var tenant = Guid.NewGuid();
        var postingId = NewPostingId();
        var opportunity = Guid.NewGuid();
        var history = new (string Type, object Body)[]
        {
            ("PostingCataloged", Cataloged(tenant, postingId)),
            ("OpportunityStatusChanged", StatusChanged(tenant, postingId, opportunity, 2, "New", "Applied", day: 1)),
            ("FollowUpScheduled", new { id = Guid.NewGuid(), tenantId = tenant, opportunityId = opportunity }),
            ("OpportunityStatusChanged", StatusChanged(tenant, postingId, opportunity, 3, "Applied", "Interview", day: 4)),
        };

        foreach (var (type, body) in history)
        {
            await service.ReplayAsync(type, body);
        }

        var first = await service.TimelineWhenAsync(tenant, postingId, t => t["OpportunityVersion"].AsInt32 == 3);
        foreach (var (type, body) in history)
        {
            await service.ReplayAsync(type, body);
        }

        // A posting replayed last tells the second replay was consumed: the queue is in order.
        var marker = NewPostingId();
        await service.ReplayAsync("PostingCataloged", Cataloged(tenant, marker));
        await service.TimelineWhenAsync(tenant, marker, _ => true);

        (await service.TimelineAsync(tenant, postingId)).ShouldBe(first);
        Stages(first).ShouldBe(["New", "ToApply", "Applied", "Interview"]);
        // An event Dashboard does not consume is passed over, not dead-lettered.
        (await service.ReplayDeadLettersAsync()).ShouldBe(0);
    }
}
