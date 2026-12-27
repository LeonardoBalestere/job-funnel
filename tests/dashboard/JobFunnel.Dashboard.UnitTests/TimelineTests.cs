using JobFunnel.Dashboard.Domain.Timelines;

namespace JobFunnel.Dashboard.UnitTests;

/// <summary>
/// A Timeline follows its Opportunity: Stages Reached in funnel order, skipped Statuses counted,
/// voided ones removed, and every event applied once and in version order.
/// </summary>
public class TimelineTests
{
    private static readonly Guid Tenant = Guid.Parse("0b9a3c1e-7d42-4f5a-9e61-2c8d4b7a1f03");
    private static readonly Guid Opportunity = Guid.Parse("7d4e5f6a-8b90-4c21-9d3e-1a2b3c4d5e6f");
    private static readonly DateTimeOffset Found = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private static PostingSnapshot Posting(int version = 1, string origin = "AutomatedSearch", string channel = "LinkedIn") =>
        new(version, Found.AddDays(version - 1), channel, origin, "Senior", International: true, FitScore: 80, [new TimelineTerm("term-1", "Required")]);

    private static StatusChange Change(int version, Status from, Status to, int day, string? reason = null, bool voided = false) =>
        new(Opportunity, version, Found.AddDays(day), from, to, reason, voided);

    private static Timeline Started(string origin = "AutomatedSearch") => Timeline.Start(Tenant, "5c3393ea0baea3b0").With(Posting(origin: origin));

    [Fact]
    public void A_cataloged_posting_starts_where_Funnel_starts_its_opportunity()
    {
        Started().StagesReached.ShouldBe([new StageReached(Status.New, Found)]);
        Started("Manual").StagesReached.ShouldBe([new StageReached(Status.ToApply, Found)]);
        Started().CurrentStatus.ShouldBe(Status.New);
        Started().FoundAt.ShouldBe(Found);
        Started().Terms.ShouldBe([new TimelineTerm("term-1", "Required")]);
    }

    [Fact]
    public void Moving_forward_reaches_every_skipped_status_and_records_when_it_applied()
    {
        var timeline = Started().With(Change(2, Status.New, Status.Interview, day: 3));

        timeline.StagesReached.Select(s => s.Status).ShouldBe([Status.New, Status.ToApply, Status.Applied, Status.Interview]);
        timeline.StagesReached.Skip(1).ShouldAllBe(s => s.At == Found.AddDays(3));
        timeline.AppliedAt.ShouldBe(Found.AddDays(3));
        timeline.CurrentStatus.ShouldBe(Status.Interview);
        timeline.OpportunityId.ShouldBe(Opportunity);
    }

    [Fact]
    public void A_correction_removes_the_voided_stages_and_clears_the_application_before_Applied()
    {
        var timeline = Started()
            .With(Change(2, Status.New, Status.Applied, day: 1))
            .With(Change(3, Status.Applied, Status.ToApply, day: 2, voided: true));

        timeline.StagesReached.Select(s => s.Status).ShouldBe([Status.New, Status.ToApply]);
        timeline.AppliedAt.ShouldBeNull();
        timeline.CurrentStatus.ShouldBe(Status.ToApply);
    }

    [Fact]
    public void A_discard_keeps_the_stages_and_a_reopening_returns_without_the_reason()
    {
        var discarded = Started()
            .With(Change(2, Status.New, Status.Applied, day: 1))
            .With(Change(3, Status.Applied, Status.Discarded, day: 30, reason: "NoResponse"));

        discarded.CurrentStatus.ShouldBe(Status.Discarded);
        discarded.DiscardReason.ShouldBe("NoResponse");
        discarded.StagesReached.Select(s => s.Status).ShouldBe([Status.New, Status.ToApply, Status.Applied]);

        var reopened = discarded.With(Change(4, Status.Discarded, Status.Applied, day: 31));
        reopened.CurrentStatus.ShouldBe(Status.Applied);
        reopened.DiscardReason.ShouldBeNull();
        reopened.StagesReached.ShouldBe(discarded.StagesReached);
    }

    [Fact]
    public void An_event_already_applied_or_older_changes_nothing()
    {
        var timeline = Started().With(Change(2, Status.New, Status.Applied, day: 1));

        timeline.With(Change(2, Status.New, Status.Applied, day: 1)).ShouldBeSameAs(timeline);
        timeline.With(Change(1, Status.New, Status.ToApply, day: 1)).ShouldBeSameAs(timeline);
        timeline.With(Posting(version: 1)).ShouldBeSameAs(timeline);
    }

    [Fact]
    public void A_recataloged_posting_updates_its_attributes_but_not_the_funnel()
    {
        var timeline = Started().With(Change(2, Status.New, Status.Applied, day: 1)).With(Posting(version: 2, channel: "Gupy"));

        timeline.Channel.ShouldBe("Gupy");
        timeline.PostingVersion.ShouldBe(2);
        timeline.FoundAt.ShouldBe(Found);
        timeline.StagesReached.Select(s => s.Status).ShouldBe([Status.New, Status.ToApply, Status.Applied]);
    }

    [Fact]
    public void A_status_change_that_arrives_before_its_posting_is_kept_and_the_posting_fills_in_after()
    {
        var timeline = Timeline.Start(Tenant, "5c3393ea0baea3b0")
            .With(Change(1, Status.New, Status.Applied, day: 1))
            .With(Posting());

        timeline.StagesReached.Select(s => s.Status).ShouldBe([Status.New, Status.ToApply, Status.Applied]);
        timeline.CurrentStatus.ShouldBe(Status.Applied);
        timeline.Channel.ShouldBe("LinkedIn");
    }
}
