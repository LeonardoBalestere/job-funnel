using JobFunnel.Funnel.Domain;
using JobFunnel.Funnel.Domain.Opportunities;
using JobFunnel.Funnel.Domain.Tenancy;

namespace JobFunnel.Funnel.UnitTests.Opportunities;

public class DiscardTests
{
    private static readonly DateTimeOffset Found = new(2026, 11, 2, 9, 30, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Later = Found.AddDays(3);

    private static Opportunity AppliedOpportunity()
    {
        var opportunity = Opportunity.Register(TenantId.Demonstration, "a1b2c3d4e5f60718", Snapshots.Any(), Found);
        opportunity.MoveForward(OpportunityStatus.Applied, Found.AddDays(1), Actor.Owner);
        return opportunity;
    }

    [Fact]
    public void Discarding_records_the_reason_on_the_opportunity_and_its_transition()
    {
        var opportunity = AppliedOpportunity();

        opportunity.Discard(DiscardReason.RejectedByCompany, Later, Actor.Owner);

        opportunity.Status.ShouldBe(OpportunityStatus.Discarded);
        opportunity.DiscardReason.ShouldBe(DiscardReason.RejectedByCompany);
        var transition = opportunity.Transitions[^1];
        transition.FromStatus.ShouldBe(OpportunityStatus.Applied);
        transition.ToStatus.ShouldBe(OpportunityStatus.Discarded);
        transition.DiscardReason.ShouldBe(DiscardReason.RejectedByCompany);
        transition.OccurredAt.ShouldBe(Later);
    }

    [Fact]
    public void Discarding_requires_a_defined_reason()
    {
        var opportunity = AppliedOpportunity();

        Should.Throw<DomainRuleException>(() => opportunity.Discard((DiscardReason)99, Later, Actor.Owner));
        opportunity.Status.ShouldBe(OpportunityStatus.Applied);
    }

    [Fact]
    public void A_discarded_opportunity_cannot_be_discarded_again()
    {
        var opportunity = AppliedOpportunity();
        opportunity.Discard(DiscardReason.NoResponse, Later, Actor.System);

        Should.Throw<DomainRuleException>(() => opportunity.Discard(DiscardReason.NotInterested, Later.AddDays(1), Actor.Owner));
        opportunity.DiscardReason.ShouldBe(DiscardReason.NoResponse);
    }
}
