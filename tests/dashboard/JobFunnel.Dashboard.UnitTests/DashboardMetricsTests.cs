using JobFunnel.Dashboard.Domain.Metrics;
using JobFunnel.Dashboard.Domain.Timelines;

namespace JobFunnel.Dashboard.UnitTests;

/// <summary>
/// The six metrics, over Timelines built as the events build them.
/// </summary>
public class DashboardMetricsTests
{
    private static readonly Guid Tenant = Guid.Parse("0b9a3c1e-7d42-4f5a-9e61-2c8d4b7a1f03");
    private static readonly DateTimeOffset Now = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);

    private static int _postings;

    /// <summary>
    /// A Timeline found <paramref name="foundDaysAgo"/> days before now that then went through
    /// <paramref name="moves"/>, each a Status and the days before now it happened.
    /// </summary>
    private static Timeline Opportunity(
        int foundDaysAgo,
        (Status To, int DaysAgo)[]? moves = null,
        string channel = "LinkedIn",
        string origin = "AutomatedSearch",
        int? fit = 80,
        string[]? terms = null)
    {
        var id = Interlocked.Increment(ref _postings);
        var timeline = Timeline.Start(Tenant, $"posting-{id}").With(new PostingSnapshot(
            1, Now.AddDays(-foundDaysAgo), channel, origin, "Senior", International: false, fit,
            [.. (terms ?? []).Select(term => new TimelineTerm(term, "Required"))]));
        var version = 1;
        var from = timeline.CurrentStatus!.Value;
        foreach (var (to, daysAgo) in moves ?? [])
        {
            var reason = to == Status.Discarded ? "NotInterested" : null;
            timeline = timeline.With(new StatusChange(Guid.NewGuid(), ++version, Now.AddDays(-daysAgo), from, to, reason, VoidedEarlierTransitions: false));
            from = to;
        }

        return timeline;
    }

    private static Timeline Rejected(Timeline timeline, int daysAgo) =>
        timeline.With(new StatusChange(Guid.NewGuid(), timeline.OpportunityVersion + 1, Now.AddDays(-daysAgo), timeline.CurrentStatus!.Value, Status.Discarded, "RejectedByCompany", false));

    private static DashboardSummary Summarize(IReadOnlyCollection<Timeline> timelines, IReadOnlyCollection<TermCoverage>? coverage = null, int days = 30) =>
        DashboardMetrics.Summarize(timelines, coverage ?? [], Now, days);

    [Fact]
    public void Conversion_counts_who_reached_each_status_and_went_on_to_the_next()
    {
        var summary = Summarize([
            Opportunity(20),
            Opportunity(20, [(Status.ToApply, 18)]),
            Opportunity(20, [(Status.ToApply, 18), (Status.Applied, 15)]),
            Opportunity(20, [(Status.Applied, 15), (Status.Interview, 10)]),
        ]);

        var conversion = summary.Conversion.ToDictionary(c => c.Status);
        conversion[Status.New].Reached.ShouldBe(4);
        conversion[Status.New].ToNext.ShouldBe(0.75);
        conversion[Status.ToApply].Reached.ShouldBe(3);
        conversion[Status.Applied].Reached.ShouldBe(2);
        conversion[Status.Applied].ToNext.ShouldBe(0.5);
        conversion[Status.Interview].ToNext.ShouldBe(0);
        conversion[Status.Offer].ToNext.ShouldBeNull();
        conversion[Status.Accepted].Reached.ShouldBe(0);
        conversion[Status.Accepted].ToNext.ShouldBeNull();
        conversion[Status.Accepted].AverageDays.ShouldBeNull();
    }

    [Fact]
    public void A_manual_posting_starts_at_ToApply_and_never_counts_as_reaching_New()
    {
        var summary = Summarize([Opportunity(5, origin: "Manual"), Opportunity(5)]);

        summary.Conversion.Single(c => c.Status == Status.New).Reached.ShouldBe(1);
        summary.Conversion.Single(c => c.Status == Status.New).ToNext.ShouldBe(0);
        summary.Conversion.Single(c => c.Status == Status.ToApply).Reached.ShouldBe(1);
    }

    [Fact]
    public void Average_time_counts_who_left_a_status_but_not_who_skipped_it_or_is_still_in_it()
    {
        var summary = Summarize([
            // Two days in New, then skips ToApply on the way to Applied, where it stays.
            Opportunity(20, [(Status.Applied, 18)]),
            // Four days in New, three in ToApply, then discarded after six days in Applied.
            Opportunity(20, [(Status.ToApply, 16), (Status.Applied, 13), (Status.Discarded, 7)]),
        ]);

        var conversion = summary.Conversion.ToDictionary(c => c.Status);
        conversion[Status.New].AverageDays.ShouldBe(3);
        conversion[Status.ToApply].AverageDays.ShouldBe(3);
        conversion[Status.Applied].AverageDays.ShouldBe(6);
        conversion[Status.Interview].AverageDays.ShouldBeNull();
    }

    [Fact]
    public void A_corrected_transition_counts_in_no_metric()
    {
        var corrected = Opportunity(20, [(Status.Applied, 15), (Status.Interview, 10)]);
        corrected = corrected.With(new StatusChange(Guid.NewGuid(), corrected.OpportunityVersion + 1, Now.AddDays(-9), Status.Interview, Status.Applied, null, VoidedEarlierTransitions: true));

        var summary = Summarize([corrected]);

        summary.Conversion.Single(c => c.Status == Status.Interview).Reached.ShouldBe(0);
        summary.Conversion.Single(c => c.Status == Status.Applied).ToNext.ShouldBe(0);
        summary.ResponseByChannel.Single().Responses.ShouldBe(0);
        summary.Fit.AdvancedCount.ShouldBe(0);
    }

    [Fact]
    public void Response_rate_counts_only_those_applied_to_longer_ago_than_the_window()
    {
        var summary = Summarize([
            Opportunity(40, [(Status.Applied, 30), (Status.Interview, 20)]),
            Rejected(Opportunity(40, [(Status.Applied, 30)]), 25),
            Opportunity(40, [(Status.Applied, 30)]),
            Opportunity(40, [(Status.Applied, 30), (Status.Discarded, 10)]),
            Opportunity(40, [(Status.Applied, 20)], channel: "Gupy"),
            // Applied to within the window: not counted yet.
            Opportunity(20, [(Status.Applied, 10), (Status.Interview, 5)], channel: "Gupy"),
        ]);

        summary.ResponseWindowDays.ShouldBe(14);
        summary.ResponseByChannel.ShouldBe([
            new ChannelResponse("LinkedIn", 4, 2, 0.5),
            new ChannelResponse("Gupy", 1, 0, 0),
        ]);
        summary.ResponseRate.ShouldBe(0.4);
    }

    [Fact]
    public void Fit_compares_who_reached_interview_with_who_was_discarded()
    {
        var summary = Summarize([
            Opportunity(30, [(Status.Interview, 20)], fit: 90),
            Opportunity(30, [(Status.Interview, 20), (Status.Offer, 10)], fit: 80),
            Opportunity(30, [(Status.Discarded, 20)], fit: 61),
            Opportunity(30, [(Status.Discarded, 20)], fit: null),
            Opportunity(30, fit: 99),
        ]);

        summary.Fit.ShouldBe(new FitComparison(85, 2, 61, 1));
    }

    [Fact]
    public void With_nothing_to_measure_the_rates_are_empty_rather_than_zero()
    {
        var summary = Summarize([]);

        summary.ResponseRate.ShouldBeNull();
        summary.ResponseByChannel.ShouldBeEmpty();
        summary.Fit.ShouldBe(new FitComparison(null, 0, null, 0));
        summary.Conversion.ShouldAllBe(c => c.Reached == 0 && c.ToNext == null && c.AverageDays == null);
        summary.NewPerDay.Count.ShouldBe(30);
        summary.Coverage.ShouldBeEmpty();
    }

    [Fact]
    public void New_postings_are_counted_per_day_and_origin_over_the_period()
    {
        var summary = Summarize(
            [
                Opportunity(0),
                Opportunity(0, origin: "EmailAlert"),
                Opportunity(0, origin: "Manual"),
                Opportunity(6),
                Opportunity(7),
            ],
            days: 7);

        summary.PeriodDays.ShouldBe(7);
        summary.NewPerDay.Count.ShouldBe(7);
        summary.NewPerDay[0].ShouldBe(new DailyNewPostings(new DateOnly(2026, 12, 25), 1, 0, 0));
        summary.NewPerDay[^1].ShouldBe(new DailyNewPostings(new DateOnly(2026, 12, 31), 1, 1, 1));
        summary.NewPerDay.Sum(d => d.AutomatedSearch + d.EmailAlert + d.Manual).ShouldBe(4);
    }

    [Fact]
    public void Applications_are_counted_in_the_period_and_the_one_before()
    {
        var summary = Summarize(
            [
                Opportunity(20, [(Status.Applied, 3)]),
                Opportunity(20, [(Status.Applied, 6)]),
                Opportunity(20, [(Status.Applied, 10)]),
                Opportunity(30, [(Status.Applied, 20)]),
            ],
            days: 7);

        summary.Applications.ShouldBe(2);
        summary.PreviousApplications.ShouldBe(1);
    }

    [Fact]
    public void Coverage_lists_the_most_requested_known_terms_first()
    {
        var coverage = new List<TermCoverage>
        {
            new(Tenant, "dotnet", ".NET", "Platform", "Have", 1),
            new(Tenant, "kafka", "Kafka", "Messaging", "Gap", 2),
            new(Tenant, "docker", "Docker", "Platform", "Partial", 3, Removed: true),
        };
        coverage.AddRange(Enumerable.Range(0, 25).Select(i => new TermCoverage(Tenant, $"extra-{i:D2}", $"Extra {i:D2}", "", "Unconfirmed", 1)));

        var summary = Summarize(
            [
                Opportunity(5, terms: ["kafka", "dotnet", "docker", "unknown"]),
                Opportunity(5, terms: ["kafka", "docker"]),
                Opportunity(5, terms: [.. Enumerable.Range(0, 25).Select(i => $"extra-{i:D2}")]),
            ],
            coverage);

        summary.Coverage.Count.ShouldBe(20);
        summary.Coverage[0].ShouldBe(new CoveredTerm("kafka", "Kafka", "Messaging", "Gap", 2));
        summary.Coverage[1].ShouldBe(new CoveredTerm("dotnet", ".NET", "Platform", "Have", 1));
        summary.Coverage.ShouldNotContain(t => t.TermId == "docker" || t.TermId == "unknown");
        summary.Coverage[2].Name.ShouldBe("Extra 00");
    }

    [Theory]
    [InlineData(6)]
    [InlineData(91)]
    public void The_period_is_between_a_week_and_ninety_days(int days) =>
        Should.Throw<ArgumentOutOfRangeException>(() => Summarize([], days: days));
}
