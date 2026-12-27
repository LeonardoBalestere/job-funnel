using JobFunnel.Dashboard.Domain.Timelines;

namespace JobFunnel.Dashboard.Domain.Metrics;

/// <summary>
/// The six metrics of the job search (docs/domain-model.md, Metrics), over one tenant's Timelines
/// and Term Coverage. Voided transitions are already out of the Timelines, so they count in none.
/// </summary>
public sealed record DashboardSummary(
    DateTimeOffset ComputedAt,
    int PeriodDays,
    int Applications,
    int PreviousApplications,
    int ResponseWindowDays,
    double? ResponseRate,
    IReadOnlyList<StatusConversion> Conversion,
    IReadOnlyList<ChannelResponse> ResponseByChannel,
    FitComparison Fit,
    IReadOnlyList<DailyNewPostings> NewPerDay,
    IReadOnlyList<CoveredTerm> Coverage);

/// <summary>
/// How many Opportunities reached <paramref name="Status"/>, the fraction of those that reached
/// the next one, and the mean days spent in it by those that left it. The last Status has neither.
/// </summary>
public sealed record StatusConversion(Status Status, int Reached, double? ToNext, double? AverageDays);

/// <summary>
/// The Opportunities applied to through a Channel longer ago than the Response Window, and how many
/// of them were a Response.
/// </summary>
public sealed record ChannelResponse(string Channel, int Applied, int Responses, double Rate);

/// <summary>
/// The mean Fit Score of the Opportunities that reached Interview, against that of the discarded
/// ones; null where none has a score.
/// </summary>
public sealed record FitComparison(double? Advanced, int AdvancedCount, double? Discarded, int DiscardedCount);

/// <summary>
/// The postings found on one day (UTC), by origin.
/// </summary>
public sealed record DailyNewPostings(DateOnly Date, int AutomatedSearch, int EmailAlert, int Manual);

/// <summary>
/// One of the Terms the postings ask for most, with its Coverage and how many postings ask for it.
/// </summary>
public sealed record CoveredTerm(string TermId, string Name, string Category, string Coverage, int Postings);

/// <summary>
/// Computes the <see cref="DashboardSummary"/>.
/// </summary>
public static class DashboardMetrics
{
    public const int ResponseWindowDays = 14;
    public const int CoveredTermCount = 20;
    public const int MinimumPeriodDays = 7;
    public const int MaximumPeriodDays = 90;

    // The funnel's order, as the conversion reads it; Discarded is outside it.
    private static readonly Status[] FunnelOrder = [Status.New, Status.ToApply, Status.Applied, Status.Interview, Status.Offer, Status.Accepted];

    /// <summary>
    /// The summary at <paramref name="now"/>; the applications and new postings cover the last
    /// <paramref name="periodDays"/> days, today included.
    /// </summary>
    public static DashboardSummary Summarize(
        IReadOnlyCollection<Timeline> timelines, IReadOnlyCollection<TermCoverage> coverage, DateTimeOffset now, int periodDays)
    {
        ArgumentNullException.ThrowIfNull(timelines);
        ArgumentNullException.ThrowIfNull(coverage);
        ArgumentOutOfRangeException.ThrowIfLessThan(periodDays, MinimumPeriodDays);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(periodDays, MaximumPeriodDays);

        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var periodStart = new DateTimeOffset(today.AddDays(1 - periodDays).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var previousStart = periodStart.AddDays(-periodDays);
        var responses = ResponsesByChannel(timelines, now);
        var applied = responses.Sum(c => c.Applied);

        return new DashboardSummary(
            now,
            periodDays,
            timelines.Count(t => t.AppliedAt >= periodStart && t.AppliedAt <= now),
            timelines.Count(t => t.AppliedAt >= previousStart && t.AppliedAt < periodStart),
            ResponseWindowDays,
            applied == 0 ? null : Round((double)responses.Sum(c => c.Responses) / applied, 3),
            Conversion(timelines),
            responses,
            Fit(timelines),
            NewPerDay(timelines, today, periodDays),
            Covered(timelines, coverage));
    }

    private static List<StatusConversion> Conversion(IReadOnlyCollection<Timeline> timelines)
    {
        var conversion = new List<StatusConversion>(FunnelOrder.Length);
        for (var i = 0; i < FunnelOrder.Length; i++)
        {
            var status = FunnelOrder[i];
            var reached = timelines.Where(t => Reached(t, status)).ToList();
            double? toNext = null;
            double? averageDays = null;
            if (i < FunnelOrder.Length - 1)
            {
                var next = FunnelOrder[i + 1];
                toNext = reached.Count == 0 ? null : Round((double)reached.Count(t => Reached(t, next)) / reached.Count, 3);
                var days = reached.Select(t => DaysIn(t, status)).OfType<double>().ToList();
                averageDays = days.Count == 0 ? null : Round(days.Average(), 1);
            }

            conversion.Add(new StatusConversion(status, reached.Count, toNext, averageDays));
        }

        return conversion;
    }

    // The days between entering the Status and leaving it, for a next Stage or a discard; null while
    // the Opportunity is still in it, and for a Status skipped on the way forward, which it entered
    // and left at the same moment.
    private static double? DaysIn(Timeline timeline, Status status)
    {
        var stages = timeline.StagesReached;
        var index = stages.ToList().FindIndex(s => s.Status == status);
        DateTimeOffset? left = index + 1 < stages.Count
            ? stages[index + 1].At
            : timeline.CurrentStatus == Status.Discarded ? timeline.DiscardedAt : null;
        if (left is not { } at || at <= stages[index].At)
        {
            return null;
        }

        return (at - stages[index].At).TotalDays;
    }

    private static List<ChannelResponse> ResponsesByChannel(IReadOnlyCollection<Timeline> timelines, DateTimeOffset now)
    {
        var windowEnd = now.AddDays(-ResponseWindowDays);
        return [.. timelines
            .Where(t => t.AppliedAt is { } at && at <= windowEnd)
            .GroupBy(t => t.Channel, StringComparer.Ordinal)
            .Select(channel =>
            {
                var applied = channel.Count();
                var responses = channel.Count(IsResponse);
                return new ChannelResponse(channel.Key, applied, responses, Round((double)responses / applied, 3));
            })
            .OrderByDescending(c => c.Rate)
            .ThenByDescending(c => c.Applied)
            .ThenBy(c => c.Channel, StringComparer.Ordinal)];
    }

    // A Response: an applied Opportunity that reached Interview or Offer, or was rejected by the
    // company.
    private static bool IsResponse(Timeline timeline) =>
        Reached(timeline, Status.Interview)
        || (timeline.CurrentStatus == Status.Discarded && string.Equals(timeline.DiscardReason, "RejectedByCompany", StringComparison.Ordinal));

    private static FitComparison Fit(IReadOnlyCollection<Timeline> timelines)
    {
        var advanced = timelines.Where(t => Reached(t, Status.Interview) && t.FitScore is not null).Select(t => (double)t.FitScore!.Value).ToList();
        var discarded = timelines.Where(t => t.CurrentStatus == Status.Discarded && t.FitScore is not null).Select(t => (double)t.FitScore!.Value).ToList();
        return new FitComparison(
            advanced.Count == 0 ? null : Round(advanced.Average(), 1),
            advanced.Count,
            discarded.Count == 0 ? null : Round(discarded.Average(), 1),
            discarded.Count);
    }

    private static List<DailyNewPostings> NewPerDay(IReadOnlyCollection<Timeline> timelines, DateOnly today, int periodDays)
    {
        var found = timelines
            .Where(t => t.FoundAt is not null)
            .GroupBy(t => DateOnly.FromDateTime(t.FoundAt!.Value.UtcDateTime))
            .ToDictionary(day => day.Key, day => day.ToList());
        return [.. Enumerable.Range(0, periodDays).Select(offset =>
        {
            var date = today.AddDays(offset + 1 - periodDays);
            var day = found.GetValueOrDefault(date) ?? [];
            return new DailyNewPostings(
                date,
                day.Count(t => t.Origin == "AutomatedSearch"),
                day.Count(t => t.Origin == "EmailAlert"),
                day.Count(t => t.Origin == "Manual"));
        })];
    }

    private static List<CoveredTerm> Covered(IReadOnlyCollection<Timeline> timelines, IReadOnlyCollection<TermCoverage> coverage)
    {
        var known = coverage.Where(c => !c.Removed).ToDictionary(c => c.TermId, StringComparer.Ordinal);
        return [.. timelines
            .SelectMany(t => t.Terms.Select(term => term.TermId).Distinct(StringComparer.Ordinal))
            .Where(known.ContainsKey)
            .GroupBy(termId => termId, StringComparer.Ordinal)
            .Select(term => (Coverage: known[term.Key], Postings: term.Count()))
            .OrderByDescending(term => term.Postings)
            .ThenBy(term => term.Coverage.Name, StringComparer.Ordinal)
            .Take(CoveredTermCount)
            .Select(term => new CoveredTerm(term.Coverage.TermId, term.Coverage.Name, term.Coverage.Category, term.Coverage.Coverage, term.Postings))];
    }

    private static bool Reached(Timeline timeline, Status status) =>
        timeline.StagesReached.Any(stage => stage.Status == status);

    private static double Round(double value, int digits) => Math.Round(value, digits, MidpointRounding.AwayFromZero);
}
