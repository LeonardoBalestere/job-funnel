using JobFunnel.Funnel.Domain.Opportunities;
using JobFunnel.Funnel.Domain.Tenancy;

namespace JobFunnel.Funnel.UnitTests.Opportunities;

/// <summary>
/// The system discards an Opportunity with reason NoResponse after the No-response Period in
/// Applied without a Transition; the owner can reopen it (Funnel rule 7).
/// </summary>
public class NoResponseTests
{
    private const int Period = 30;

    private static readonly DateTimeOffset Found = new(2026, 11, 2, 9, 30, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Applied = Found.AddDays(1);

    private static Opportunity AppliedOpportunity()
    {
        var opportunity = Opportunity.Register(TenantId.Demonstration, "a1b2c3d4e5f60718", Snapshots.Any(), Found);
        opportunity.MoveForward(OpportunityStatus.Applied, Applied, Actor.Owner);
        return opportunity;
    }

    [Fact]
    public void An_applied_opportunity_is_discarded_by_the_system_once_the_period_runs_out()
    {
        var opportunity = AppliedOpportunity();
        var deadline = Applied.AddDays(Period);

        var discarded = opportunity.DiscardIfNoResponse(Period, deadline);

        discarded.ShouldBeTrue();
        opportunity.Status.ShouldBe(OpportunityStatus.Discarded);
        opportunity.DiscardReason.ShouldBe(DiscardReason.NoResponse);
        var discard = opportunity.Transitions[^1];
        (discard.FromStatus, discard.ToStatus, discard.Actor, discard.OccurredAt).ShouldBe(
            (OpportunityStatus.Applied, OpportunityStatus.Discarded, Actor.System, deadline));
    }

    [Fact]
    public void Before_the_period_runs_out_nothing_changes()
    {
        var opportunity = AppliedOpportunity();
        var version = opportunity.Version;

        opportunity.DiscardIfNoResponse(Period, Applied.AddDays(Period).AddTicks(-1)).ShouldBeFalse();

        opportunity.Status.ShouldBe(OpportunityStatus.Applied);
        opportunity.Version.ShouldBe(version);
    }

    [Fact]
    public void The_period_counts_from_the_latest_transition()
    {
        var opportunity = AppliedOpportunity();
        opportunity.MoveForward(OpportunityStatus.Interview, Applied.AddDays(20), Actor.Owner);
        var corrected = Applied.AddDays(25);
        opportunity.Correct(OpportunityStatus.Applied, corrected, Actor.Owner);

        opportunity.NoResponseDeadline(Period).ShouldBe(corrected.AddDays(Period));
        opportunity.DiscardIfNoResponse(Period, Applied.AddDays(Period + 1)).ShouldBeFalse();
    }

    [Fact]
    public void A_follow_up_does_not_postpone_the_deadline()
    {
        var opportunity = AppliedOpportunity();
        opportunity.RecordFollowUp(Applied.AddDays(Period - 1));

        opportunity.DiscardIfNoResponse(Period, Applied.AddDays(Period)).ShouldBeTrue();
    }

    [Theory]
    [InlineData(OpportunityStatus.ToApply)]
    [InlineData(OpportunityStatus.Interview)]
    [InlineData(OpportunityStatus.Offer)]
    public void Only_applied_opportunities_run_out_of_the_period(OpportunityStatus status)
    {
        var opportunity = Opportunity.Register(TenantId.Demonstration, "a1b2c3d4e5f60718", Snapshots.Any(), Found);
        opportunity.MoveForward(status, Applied, Actor.Owner);

        opportunity.NoResponseDeadline(Period).ShouldBeNull();
        opportunity.DiscardIfNoResponse(Period, Applied.AddDays(Period * 10)).ShouldBeFalse();
        opportunity.Status.ShouldBe(status);
    }

    [Fact]
    public void A_discarded_opportunity_is_not_discarded_again()
    {
        var opportunity = AppliedOpportunity();
        opportunity.DiscardIfNoResponse(Period, Applied.AddDays(Period));

        opportunity.DiscardIfNoResponse(Period, Applied.AddDays(Period * 2)).ShouldBeFalse();
        opportunity.Transitions.Count.ShouldBe(2);
    }

    [Fact]
    public void A_system_discard_is_reopened_to_applied_and_the_period_starts_over()
    {
        var opportunity = AppliedOpportunity();
        opportunity.DiscardIfNoResponse(Period, Applied.AddDays(Period));
        var reopened = Applied.AddDays(Period + 2);

        opportunity.ChangeStatus(OpportunityStatus.Applied, discardReason: null, reopened, Actor.Owner);

        opportunity.Status.ShouldBe(OpportunityStatus.Applied);
        opportunity.DiscardReason.ShouldBeNull();
        opportunity.NoResponseDeadline(Period).ShouldBe(reopened.AddDays(Period));
    }
}
