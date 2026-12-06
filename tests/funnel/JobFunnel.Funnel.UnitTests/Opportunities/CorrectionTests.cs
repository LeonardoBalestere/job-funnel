using JobFunnel.Funnel.Domain;
using JobFunnel.Funnel.Domain.Opportunities;
using JobFunnel.Funnel.Domain.Tenancy;

namespace JobFunnel.Funnel.UnitTests.Opportunities;

/// <summary>
/// The owner fixes a wrong click by moving an Opportunity back to an earlier Status: a Correction,
/// which voids the Transitions it undoes (Funnel rule 3).
/// </summary>
public class CorrectionTests
{
    private static readonly DateTimeOffset Found = new(2026, 11, 2, 9, 30, 0, TimeSpan.Zero);

    private static Opportunity NewOpportunity() =>
        Opportunity.Register(TenantId.Demonstration, "a1b2c3d4e5f60718", Snapshots.Any(), Found);

    [Fact]
    public void Moving_back_voids_the_transitions_it_undoes_and_records_the_correction()
    {
        var opportunity = NewOpportunity();
        opportunity.ChangeStatus(OpportunityStatus.ToApply, discardReason: null, Found.AddDays(1), Actor.Owner);
        opportunity.ChangeStatus(OpportunityStatus.Applied, discardReason: null, Found.AddDays(2), Actor.Owner);
        opportunity.ChangeStatus(OpportunityStatus.Offer, discardReason: null, Found.AddDays(3), Actor.Owner);

        opportunity.ChangeStatus(OpportunityStatus.Applied, discardReason: null, Found.AddDays(4), Actor.Owner);

        opportunity.Status.ShouldBe(OpportunityStatus.Applied);
        opportunity.Transitions.Select(t => (t.FromStatus, t.ToStatus, t.Voided)).ShouldBe(
        [
            (OpportunityStatus.New, OpportunityStatus.ToApply, false),
            (OpportunityStatus.ToApply, OpportunityStatus.Applied, false),
            (OpportunityStatus.Applied, OpportunityStatus.Offer, true),
            (OpportunityStatus.Offer, OpportunityStatus.Applied, false),
        ]);
        opportunity.Version.ShouldBe(5);
    }

    [Fact]
    public void Moving_back_over_a_skip_voids_the_transition_that_skipped()
    {
        var opportunity = NewOpportunity();
        opportunity.ChangeStatus(OpportunityStatus.Interview, discardReason: null, Found.AddDays(1), Actor.Owner);

        opportunity.ChangeStatus(OpportunityStatus.Applied, discardReason: null, Found.AddDays(2), Actor.Owner);

        opportunity.Status.ShouldBe(OpportunityStatus.Applied);
        opportunity.Transitions.Select(t => (t.FromStatus, t.ToStatus, t.Voided)).ShouldBe(
        [
            (OpportunityStatus.New, OpportunityStatus.Interview, true),
            (OpportunityStatus.Interview, OpportunityStatus.Applied, false),
        ]);
        opportunity.AppliedAt.ShouldBe(Found.AddDays(1));
    }

    [Fact]
    public void A_correction_to_before_applied_clears_the_application_date_until_it_is_applied_again()
    {
        var opportunity = NewOpportunity();
        opportunity.ChangeStatus(OpportunityStatus.Applied, discardReason: null, Found.AddDays(1), Actor.Owner);

        opportunity.ChangeStatus(OpportunityStatus.ToApply, discardReason: null, Found.AddDays(2), Actor.Owner);

        opportunity.AppliedAt.ShouldBeNull();
        opportunity.Transitions.Select(t => (t.FromStatus, t.ToStatus, t.Voided)).ShouldBe(
        [
            (OpportunityStatus.New, OpportunityStatus.Applied, true),
            (OpportunityStatus.Applied, OpportunityStatus.ToApply, false),
        ]);

        opportunity.ChangeStatus(OpportunityStatus.Applied, discardReason: null, Found.AddDays(5), Actor.Owner);

        opportunity.AppliedAt.ShouldBe(Found.AddDays(5));
    }

    [Fact]
    public void A_correction_stops_at_an_earlier_correction()
    {
        var opportunity = NewOpportunity();
        opportunity.ChangeStatus(OpportunityStatus.Offer, discardReason: null, Found.AddDays(1), Actor.Owner);
        opportunity.ChangeStatus(OpportunityStatus.ToApply, discardReason: null, Found.AddDays(2), Actor.Owner);
        opportunity.ChangeStatus(OpportunityStatus.Interview, discardReason: null, Found.AddDays(3), Actor.Owner);

        opportunity.ChangeStatus(OpportunityStatus.Applied, discardReason: null, Found.AddDays(4), Actor.Owner);

        opportunity.Transitions.Select(t => (t.FromStatus, t.ToStatus, t.Voided)).ShouldBe(
        [
            (OpportunityStatus.New, OpportunityStatus.Offer, true),
            (OpportunityStatus.Offer, OpportunityStatus.ToApply, false),
            (OpportunityStatus.ToApply, OpportunityStatus.Interview, true),
            (OpportunityStatus.Interview, OpportunityStatus.Applied, false),
        ]);
        opportunity.AppliedAt.ShouldBe(Found.AddDays(3));
    }

    [Fact]
    public void A_correction_voids_a_discard_and_reopening_made_past_the_status_it_returns_to()
    {
        var opportunity = NewOpportunity();
        opportunity.ChangeStatus(OpportunityStatus.Applied, discardReason: null, Found.AddDays(1), Actor.Owner);
        opportunity.ChangeStatus(OpportunityStatus.Discarded, DiscardReason.NoResponse, Found.AddDays(31), Actor.System);
        opportunity.ChangeStatus(OpportunityStatus.Applied, discardReason: null, Found.AddDays(32), Actor.Owner);

        opportunity.ChangeStatus(OpportunityStatus.ToApply, discardReason: null, Found.AddDays(33), Actor.Owner);

        opportunity.Status.ShouldBe(OpportunityStatus.ToApply);
        opportunity.Transitions.Select(t => (t.FromStatus, t.ToStatus, t.Voided)).ShouldBe(
        [
            (OpportunityStatus.New, OpportunityStatus.Applied, true),
            (OpportunityStatus.Applied, OpportunityStatus.Discarded, true),
            (OpportunityStatus.Discarded, OpportunityStatus.Applied, true),
            (OpportunityStatus.Applied, OpportunityStatus.ToApply, false),
        ]);
    }

    [Fact]
    public void A_change_to_the_current_status_is_neither_a_move_nor_a_correction()
    {
        var opportunity = NewOpportunity();
        opportunity.ChangeStatus(OpportunityStatus.Applied, discardReason: null, Found.AddDays(1), Actor.Owner);

        Should.Throw<DomainRuleException>(() => opportunity.ChangeStatus(OpportunityStatus.Applied, discardReason: null, Found.AddDays(2), Actor.Owner));
        opportunity.Transitions.ShouldHaveSingleItem().Voided.ShouldBeFalse();
    }

    [Fact]
    public void A_discarded_opportunity_is_not_corrected()
    {
        var opportunity = NewOpportunity();
        opportunity.ChangeStatus(OpportunityStatus.Interview, discardReason: null, Found.AddDays(1), Actor.Owner);
        opportunity.ChangeStatus(OpportunityStatus.Discarded, DiscardReason.RejectedByCompany, Found.AddDays(2), Actor.Owner);

        Should.Throw<DomainRuleException>(() => opportunity.ChangeStatus(OpportunityStatus.Applied, discardReason: null, Found.AddDays(3), Actor.Owner));
        Should.Throw<DomainRuleException>(() => opportunity.Correct(OpportunityStatus.Applied, Found.AddDays(3), Actor.Owner));
        opportunity.Status.ShouldBe(OpportunityStatus.Discarded);
        opportunity.Transitions.ShouldAllBe(t => !t.Voided);
    }
}
