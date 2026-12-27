using JobFunnel.Funnel.Domain;
using JobFunnel.Funnel.Domain.Opportunities;
using JobFunnel.Funnel.Domain.Tenancy;

namespace JobFunnel.Funnel.UnitTests.Opportunities;

/// <summary>
/// An Opportunity in Applied or Interview is due for a Follow-up once the Follow-up Period has
/// passed since the later of entering that Status and the last Follow-up (Funnel rule 6).
/// </summary>
public class FollowUpTests
{
    private const int Period = 7;

    private static readonly DateTimeOffset Found = new(2026, 11, 2, 9, 30, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Applied = Found.AddDays(1);

    private static Opportunity New() => Opportunity.Register(TenantId.Demonstration, "a1b2c3d4e5f60718", Snapshots.Any(), Found);

    private static Opportunity AppliedOpportunity()
    {
        var opportunity = New();
        opportunity.MoveForward(OpportunityStatus.Applied, Applied, Actor.Owner);
        return opportunity;
    }

    [Fact]
    public void An_applied_opportunity_falls_due_a_follow_up_period_after_applying()
    {
        var opportunity = AppliedOpportunity();

        var dueAt = opportunity.FollowUpDueAt(Period);

        dueAt.ShouldBe(Applied.AddDays(Period));
        FollowUpRule.IsDue(dueAt, Applied.AddDays(Period).AddTicks(-1)).ShouldBeFalse();
        FollowUpRule.IsDue(dueAt, Applied.AddDays(Period)).ShouldBeTrue();
    }

    [Fact]
    public void Entering_interview_restarts_the_period()
    {
        var opportunity = AppliedOpportunity();
        var interview = Applied.AddDays(10);

        opportunity.MoveForward(OpportunityStatus.Interview, interview, Actor.Owner);

        opportunity.FollowUpDueAt(Period).ShouldBe(interview.AddDays(Period));
    }

    [Theory]
    [InlineData(OpportunityStatus.Applied)]
    [InlineData(OpportunityStatus.Interview)]
    public void Recording_a_follow_up_restarts_the_period(OpportunityStatus status)
    {
        var opportunity = New();
        opportunity.MoveForward(status, Applied, Actor.Owner);
        var followedUp = Applied.AddDays(9);
        var version = opportunity.Version;

        opportunity.RecordFollowUp(followedUp);

        opportunity.LastFollowUpAt.ShouldBe(followedUp);
        opportunity.FollowUpDueAt(Period).ShouldBe(followedUp.AddDays(Period));
        opportunity.Status.ShouldBe(status);
        opportunity.Transitions.Count.ShouldBe(1);
        opportunity.Version.ShouldBe(version + 1);
    }

    [Fact]
    public void A_follow_up_before_entering_the_status_does_not_count()
    {
        var opportunity = AppliedOpportunity();
        opportunity.RecordFollowUp(Applied.AddDays(3));
        var interview = Applied.AddDays(5);

        opportunity.MoveForward(OpportunityStatus.Interview, interview, Actor.Owner);

        opportunity.FollowUpDueAt(Period).ShouldBe(interview.AddDays(Period));
    }

    [Fact]
    public void Editing_notes_does_not_restart_the_period()
    {
        var opportunity = AppliedOpportunity();

        opportunity.ReplaceNotes("Recruiter: Ana.", Applied.AddDays(5));

        opportunity.FollowUpDueAt(Period).ShouldBe(Applied.AddDays(Period));
    }

    [Theory]
    [InlineData(OpportunityStatus.New)]
    [InlineData(OpportunityStatus.ToApply)]
    [InlineData(OpportunityStatus.Offer)]
    [InlineData(OpportunityStatus.Accepted)]
    public void Only_applied_and_interview_opportunities_wait_on_the_company(OpportunityStatus status)
    {
        var opportunity = New();
        if (status != OpportunityStatus.New)
        {
            opportunity.MoveForward(status, Applied, Actor.Owner);
        }

        Should.Throw<DomainRuleException>(() => opportunity.RecordFollowUp(Applied.AddDays(1)));
        opportunity.LastFollowUpAt.ShouldBeNull();
        opportunity.FollowUpDueAt(Period).ShouldBeNull();
    }

    [Fact]
    public void A_discarded_opportunity_is_not_followed_up_nor_due()
    {
        var opportunity = AppliedOpportunity();
        opportunity.Discard(DiscardReason.RejectedByCompany, Applied.AddDays(2), Actor.Owner);

        Should.Throw<DomainRuleException>(() => opportunity.RecordFollowUp(Applied.AddDays(3)));
        opportunity.FollowUpDueAt(Period).ShouldBeNull();
    }

    [Fact]
    public void A_correction_back_to_applied_counts_from_when_it_was_applied()
    {
        var opportunity = AppliedOpportunity();
        opportunity.MoveForward(OpportunityStatus.Interview, Applied.AddDays(2), Actor.Owner);

        opportunity.Correct(OpportunityStatus.Applied, Applied.AddDays(3), Actor.Owner);

        opportunity.StatusEnteredAt.ShouldBe(Applied);
        opportunity.FollowUpDueAt(Period).ShouldBe(Applied.AddDays(Period));
    }

    [Fact]
    public void A_correction_to_a_status_only_skipped_past_counts_from_the_correction()
    {
        var opportunity = New();
        opportunity.MoveForward(OpportunityStatus.Interview, Applied, Actor.Owner);
        var corrected = Applied.AddDays(2);

        opportunity.Correct(OpportunityStatus.Applied, corrected, Actor.Owner);

        opportunity.StatusEnteredAt.ShouldBe(corrected);
        opportunity.FollowUpDueAt(Period).ShouldBe(corrected.AddDays(Period));
    }

    [Fact]
    public void Repeated_corrections_keep_counting_from_the_first_time_it_was_applied()
    {
        var opportunity = AppliedOpportunity();
        opportunity.MoveForward(OpportunityStatus.Interview, Applied.AddDays(1), Actor.Owner);
        opportunity.Correct(OpportunityStatus.Applied, Applied.AddDays(2), Actor.Owner);
        opportunity.MoveForward(OpportunityStatus.Interview, Applied.AddDays(3), Actor.Owner);

        opportunity.Correct(OpportunityStatus.Applied, Applied.AddDays(4), Actor.Owner);

        opportunity.StatusEnteredAt.ShouldBe(Applied);
    }

    [Fact]
    public void Reopening_restarts_the_period()
    {
        var opportunity = AppliedOpportunity();
        opportunity.Discard(DiscardReason.NoResponse, Applied.AddDays(30), Actor.System);
        var reopened = Applied.AddDays(31);

        opportunity.Reopen(reopened, Actor.Owner);

        opportunity.FollowUpDueAt(Period).ShouldBe(reopened.AddDays(Period));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void The_period_is_at_least_a_day(int days) =>
        Should.Throw<ArgumentOutOfRangeException>(() => AppliedOpportunity().FollowUpDueAt(days));
}
