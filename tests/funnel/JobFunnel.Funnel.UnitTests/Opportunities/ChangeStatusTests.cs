using JobFunnel.Funnel.Domain;
using JobFunnel.Funnel.Domain.Opportunities;
using JobFunnel.Funnel.Domain.Tenancy;

namespace JobFunnel.Funnel.UnitTests.Opportunities;

/// <summary>
/// The owner changes an Opportunity's Status in one gesture: a later Status, or Discarded with a
/// Discard Reason.
/// </summary>
public class ChangeStatusTests
{
    private static readonly DateTimeOffset Found = new(2026, 11, 2, 9, 30, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Later = Found.AddDays(3);

    private static Opportunity NewOpportunity() =>
        Opportunity.Register(TenantId.Demonstration, "a1b2c3d4e5f60718", Snapshots.Any(), Found);

    [Fact]
    public void Changing_to_a_later_status_moves_the_opportunity_forward()
    {
        var opportunity = NewOpportunity();

        opportunity.ChangeStatus(OpportunityStatus.Offer, discardReason: null, Later, Actor.Owner);

        opportunity.Status.ShouldBe(OpportunityStatus.Offer);
        opportunity.DiscardReason.ShouldBeNull();
        opportunity.AppliedAt.ShouldBe(Later);
        var transition = opportunity.Transitions.ShouldHaveSingleItem();
        transition.FromStatus.ShouldBe(OpportunityStatus.New);
        transition.ToStatus.ShouldBe(OpportunityStatus.Offer);
    }

    [Fact]
    public void Changing_to_discarded_with_a_reason_discards_the_opportunity()
    {
        var opportunity = NewOpportunity();

        opportunity.ChangeStatus(OpportunityStatus.Discarded, DiscardReason.NotInterested, Later, Actor.Owner);

        opportunity.Status.ShouldBe(OpportunityStatus.Discarded);
        opportunity.DiscardReason.ShouldBe(DiscardReason.NotInterested);
        opportunity.AppliedAt.ShouldBeNull();
        opportunity.Transitions.ShouldHaveSingleItem().DiscardReason.ShouldBe(DiscardReason.NotInterested);
    }

    [Fact]
    public void Changing_to_discarded_requires_a_reason()
    {
        var opportunity = NewOpportunity();

        Should.Throw<DomainRuleException>(() => opportunity.ChangeStatus(OpportunityStatus.Discarded, discardReason: null, Later, Actor.Owner));
        opportunity.Status.ShouldBe(OpportunityStatus.New);
        opportunity.Transitions.ShouldBeEmpty();
    }

    [Fact]
    public void A_discard_reason_is_given_only_when_discarding()
    {
        var opportunity = NewOpportunity();

        Should.Throw<DomainRuleException>(() => opportunity.ChangeStatus(OpportunityStatus.Applied, DiscardReason.Duplicate, Later, Actor.Owner));
        opportunity.Status.ShouldBe(OpportunityStatus.New);
        opportunity.DiscardReason.ShouldBeNull();
        opportunity.Transitions.ShouldBeEmpty();
    }

    [Fact]
    public void A_discarded_opportunity_does_not_move_forward()
    {
        var opportunity = NewOpportunity();
        opportunity.ChangeStatus(OpportunityStatus.Discarded, DiscardReason.PostingClosed, Later, Actor.Owner);

        Should.Throw<DomainRuleException>(() => opportunity.ChangeStatus(OpportunityStatus.Accepted, discardReason: null, Later.AddDays(1), Actor.Owner));
        opportunity.Status.ShouldBe(OpportunityStatus.Discarded);
        opportunity.DiscardReason.ShouldBe(DiscardReason.PostingClosed);
    }

    [Fact]
    public void Each_change_is_recorded_in_order_with_its_actor()
    {
        var opportunity = NewOpportunity();

        opportunity.ChangeStatus(OpportunityStatus.Applied, discardReason: null, Later, Actor.Owner);
        opportunity.ChangeStatus(OpportunityStatus.Discarded, DiscardReason.NoResponse, Later.AddDays(30), Actor.System);

        opportunity.Transitions.Select(t => (t.FromStatus, t.ToStatus, t.OccurredAt, t.Actor)).ShouldBe(
        [
            (OpportunityStatus.New, OpportunityStatus.Applied, Later, Actor.Owner),
            (OpportunityStatus.Applied, OpportunityStatus.Discarded, Later.AddDays(30), Actor.System),
        ]);
        opportunity.AppliedAt.ShouldBe(Later);
        opportunity.Version.ShouldBe(3);
    }

    [Fact]
    public void A_change_to_an_undefined_status_is_refused()
    {
        var opportunity = NewOpportunity();
        opportunity.ChangeStatus(OpportunityStatus.Discarded, DiscardReason.NotInterested, Later, Actor.Owner);

        Should.Throw<DomainRuleException>(() => opportunity.ChangeStatus((OpportunityStatus)99, discardReason: null, Later.AddDays(1), Actor.Owner));
        Should.Throw<DomainRuleException>(() => opportunity.ChangeStatus((OpportunityStatus)(-1), discardReason: null, Later.AddDays(1), Actor.Owner));
        opportunity.Status.ShouldBe(OpportunityStatus.Discarded);
        opportunity.Transitions.ShouldHaveSingleItem();
    }
}
