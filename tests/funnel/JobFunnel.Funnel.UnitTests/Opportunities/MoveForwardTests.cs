using JobFunnel.Funnel.Domain;
using JobFunnel.Funnel.Domain.Opportunities;
using JobFunnel.Funnel.Domain.Tenancy;

namespace JobFunnel.Funnel.UnitTests.Opportunities;

public class MoveForwardTests
{
    private static readonly DateTimeOffset Found = new(2026, 11, 2, 9, 30, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Later = Found.AddDays(3);

    private static Opportunity NewOpportunity() =>
        Opportunity.Register(TenantId.Demonstration, "a1b2c3d4e5f60718", Snapshots.Any(), Found);

    [Fact]
    public void Moving_forward_may_skip_statuses_and_records_one_transition()
    {
        var opportunity = NewOpportunity();

        opportunity.MoveForward(OpportunityStatus.Interview, Later, Actor.Owner);

        opportunity.Status.ShouldBe(OpportunityStatus.Interview);
        var transition = opportunity.Transitions.ShouldHaveSingleItem();
        transition.FromStatus.ShouldBe(OpportunityStatus.New);
        transition.ToStatus.ShouldBe(OpportunityStatus.Interview);
        transition.OccurredAt.ShouldBe(Later);
        transition.Actor.ShouldBe(Actor.Owner);
        transition.DiscardReason.ShouldBeNull();
        transition.Voided.ShouldBeFalse();
        opportunity.UpdatedAt.ShouldBe(Later);
        opportunity.Version.ShouldBe(2);
    }

    [Theory]
    [InlineData(OpportunityStatus.ToApply, null)]
    [InlineData(OpportunityStatus.Applied, "2026-11-05T09:30:00+00:00")]
    [InlineData(OpportunityStatus.Offer, "2026-11-05T09:30:00+00:00")]
    public void The_application_date_is_set_on_reaching_applied_or_a_later_status(OpportunityStatus to, string? expected)
    {
        var opportunity = NewOpportunity();

        opportunity.MoveForward(to, Later, Actor.Owner);

        opportunity.AppliedAt.ShouldBe(expected is null ? null : DateTimeOffset.Parse(expected, System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void The_application_date_does_not_change_once_set()
    {
        var opportunity = NewOpportunity();
        opportunity.MoveForward(OpportunityStatus.Applied, Later, Actor.Owner);

        opportunity.MoveForward(OpportunityStatus.Interview, Later.AddDays(5), Actor.Owner);

        opportunity.AppliedAt.ShouldBe(Later);
    }

    [Fact]
    public void An_opportunity_can_be_accepted()
    {
        var opportunity = NewOpportunity();
        opportunity.MoveForward(OpportunityStatus.Offer, Later, Actor.Owner);

        opportunity.MoveForward(OpportunityStatus.Accepted, Later.AddDays(1), Actor.Owner);

        opportunity.Status.ShouldBe(OpportunityStatus.Accepted);
    }

    [Theory]
    [InlineData(OpportunityStatus.New)]
    [InlineData(OpportunityStatus.Applied)]
    public void Moving_forward_needs_a_later_status(OpportunityStatus to)
    {
        var opportunity = NewOpportunity();
        opportunity.MoveForward(OpportunityStatus.Applied, Later, Actor.Owner);

        Should.Throw<DomainRuleException>(() => opportunity.MoveForward(to, Later.AddDays(1), Actor.Owner));
        opportunity.Status.ShouldBe(OpportunityStatus.Applied);
    }

    [Fact]
    public void Moving_forward_needs_a_defined_status()
    {
        var opportunity = NewOpportunity();

        Should.Throw<DomainRuleException>(() => opportunity.MoveForward((OpportunityStatus)99, Later, Actor.Owner));
        opportunity.Transitions.ShouldBeEmpty();
    }

    [Fact]
    public void Discarded_is_not_reached_by_moving_forward()
    {
        var opportunity = NewOpportunity();

        Should.Throw<DomainRuleException>(() => opportunity.MoveForward(OpportunityStatus.Discarded, Later, Actor.Owner));
    }
}
