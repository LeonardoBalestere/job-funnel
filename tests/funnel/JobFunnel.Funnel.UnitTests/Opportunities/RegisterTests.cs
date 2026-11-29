using JobFunnel.Funnel.Domain.Opportunities;
using JobFunnel.Funnel.Domain.Tenancy;

namespace JobFunnel.Funnel.UnitTests.Opportunities;

public class RegisterTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 2, 9, 30, 0, TimeSpan.Zero);
    private static readonly TenantId Tenant = new(Guid.Parse("6f1c2a34-0000-4000-8000-000000000001"));

    [Theory]
    [InlineData(Origin.AutomatedSearch, OpportunityStatus.New)]
    [InlineData(Origin.EmailAlert, OpportunityStatus.New)]
    [InlineData(Origin.Manual, OpportunityStatus.ToApply)]
    public void An_opportunity_starts_as_new_when_found_automatically_and_as_to_apply_when_added_by_hand(
        Origin origin, OpportunityStatus expected)
    {
        var opportunity = Opportunity.Register(Tenant, "a1b2c3d4e5f60718", Snapshots.Any() with { Origin = origin }, Now);

        opportunity.Status.ShouldBe(expected);
        opportunity.TenantId.ShouldBe(Tenant);
        opportunity.PostingId.ShouldBe("a1b2c3d4e5f60718");
        opportunity.CreatedAt.ShouldBe(Now);
        opportunity.Transitions.ShouldBeEmpty();
        opportunity.DiscardReason.ShouldBeNull();
        opportunity.AppliedAt.ShouldBeNull();
    }
}
