using JobFunnel.Funnel.Domain.Opportunities;
using JobFunnel.Funnel.Domain.Tenancy;

namespace JobFunnel.Funnel.UnitTests.Opportunities;

/// <summary>
/// Every Transition raises an <see cref="OpportunityStatusChanged"/>, which the outbox publishes.
/// </summary>
public class StatusChangedEventTests
{
    private static readonly DateTimeOffset Found = new(2026, 11, 2, 9, 30, 0, TimeSpan.Zero);
    private static readonly TenantId Tenant = new(Guid.Parse("0b9a3c1e-7d42-4f5a-9e61-2c8d4b7a1f03"));

    private static Opportunity NewOpportunity() =>
        Opportunity.Register(Tenant, "a1b2c3d4e5f60718", Snapshots.Any(), Found);

    [Fact]
    public void A_registered_opportunity_has_no_status_change_to_publish()
    {
        NewOpportunity().StatusChanges.ShouldBeEmpty();
    }

    [Fact]
    public void Each_transition_raises_an_event_with_the_tenant_the_time_and_the_version_after_it()
    {
        var opportunity = NewOpportunity();

        opportunity.ChangeStatus(OpportunityStatus.ToApply, discardReason: null, Found.AddDays(1), Actor.Owner);
        opportunity.ChangeStatus(OpportunityStatus.Discarded, DiscardReason.NotInterested, Found.AddDays(2), Actor.Owner);

        var (moved, discarded) = (opportunity.StatusChanges[0], opportunity.StatusChanges[1]);
        moved.TenantId.ShouldBe(Tenant);
        moved.OpportunityId.ShouldBe(opportunity.Id);
        moved.TransitionId.ShouldBe(opportunity.Transitions[0].Id);
        (moved.FromStatus, moved.ToStatus, moved.DiscardReason).ShouldBe((OpportunityStatus.New, OpportunityStatus.ToApply, (DiscardReason?)null));
        moved.OccurredAt.ShouldBe(Found.AddDays(1));
        moved.OpportunityVersion.ShouldBe(2);
        moved.Actor.ShouldBe(Actor.Owner);
        moved.VoidedEarlierTransitions.ShouldBeFalse();
        (discarded.ToStatus, discarded.DiscardReason, discarded.OpportunityVersion).ShouldBe((OpportunityStatus.Discarded, (DiscardReason?)DiscardReason.NotInterested, 3));
        discarded.Id.ShouldNotBe(moved.Id);
    }

    [Fact]
    public void A_correction_that_voids_transitions_says_so()
    {
        var opportunity = NewOpportunity();
        opportunity.ChangeStatus(OpportunityStatus.Applied, discardReason: null, Found.AddDays(1), Actor.Owner);

        opportunity.ChangeStatus(OpportunityStatus.ToApply, discardReason: null, Found.AddDays(2), Actor.Owner);

        opportunity.StatusChanges[^1].VoidedEarlierTransitions.ShouldBeTrue();
        opportunity.StatusChanges[^1].FromStatus.ShouldBe(OpportunityStatus.Applied);
    }

    [Fact]
    public void Taking_the_status_changes_hands_them_over_once()
    {
        var opportunity = NewOpportunity();
        opportunity.ChangeStatus(OpportunityStatus.ToApply, discardReason: null, Found.AddDays(1), Actor.Owner);

        opportunity.TakeStatusChanges().Count.ShouldBe(1);

        opportunity.StatusChanges.ShouldBeEmpty();
    }
}
