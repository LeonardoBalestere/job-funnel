using JobFunnel.Funnel.Domain.Opportunities;
using JobFunnel.Funnel.Domain.Tenancy;

namespace JobFunnel.Funnel.UnitTests.Opportunities;

/// <summary>
/// Funnel rules 8 and 9: a snapshot changes only for a newer posting version, and of merged
/// postings' Opportunities the one further along survives.
/// </summary>
public class MergeTests
{
    private static readonly DateTimeOffset Found = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private static Opportunity Registered(string postingId, DateTimeOffset? at = null) =>
        Opportunity.Register(TenantId.Demonstration, postingId, Snapshots.Any(), at ?? Found);

    [Fact]
    public void The_snapshot_changes_only_for_a_newer_posting_version()
    {
        var opportunity = Registered("a1b2c3d4e5f60718");
        var version = opportunity.Version;

        opportunity.UpdateSnapshot(Snapshots.Any() with { Title = "Same version", PostingVersion = 1 }, Found.AddDays(1)).ShouldBeFalse();
        opportunity.UpdateSnapshot(Snapshots.Any() with { Title = "Renamed", PostingVersion = 2 }, Found.AddDays(1)).ShouldBeTrue();

        opportunity.Snapshot.Title.ShouldBe("Renamed");
        opportunity.Version.ShouldBe(version + 1);
    }

    [Fact]
    public void The_opportunity_that_reached_further_survives_even_if_discarded_after()
    {
        var rejected = Registered("0000000000000001");
        rejected.MoveForward(OpportunityStatus.Interview, Found.AddDays(1), Actor.Owner);
        rejected.Discard(DiscardReason.RejectedByCompany, Found.AddDays(2), Actor.Owner);
        var applied = Registered("0000000000000002");
        applied.MoveForward(OpportunityStatus.Applied, Found.AddDays(1), Actor.Owner);

        Opportunity.FurthestAlong([applied, rejected]).ShouldBe(rejected);
    }

    [Fact]
    public void On_a_tie_one_in_progress_then_the_oldest_survives()
    {
        var discarded = Registered("0000000000000001");
        discarded.Discard(DiscardReason.NotInterested, Found.AddDays(1), Actor.Owner);
        var older = Registered("0000000000000002");
        var newer = Registered("0000000000000003", Found.AddHours(1));

        Opportunity.FurthestAlong([newer, discarded, older]).ShouldBe(older);
    }

    [Fact]
    public void Following_the_posting_to_another_id_is_a_change()
    {
        var opportunity = Registered("0000000000000001");
        var version = opportunity.Version;

        opportunity.ReassignPosting("0000000000000001", Found);
        opportunity.Version.ShouldBe(version);
        opportunity.ReassignPosting("0000000000000002", Found);

        opportunity.PostingId.ShouldBe("0000000000000002");
        opportunity.Version.ShouldBe(version + 1);
    }
}
