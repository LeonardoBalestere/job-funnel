using JobFunnel.Funnel.Domain.Opportunities;
using JobFunnel.Funnel.Domain.Tenancy;

namespace JobFunnel.Funnel.UnitTests.Opportunities;

public class NotesTests
{
    private static readonly DateTimeOffset Found = new(2026, 11, 2, 9, 30, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Applied = Found.AddDays(1);
    private static readonly DateTimeOffset Later = Found.AddDays(3);

    private static Opportunity AppliedOpportunity()
    {
        var opportunity = Opportunity.Register(TenantId.Demonstration, "a1b2c3d4e5f60718", Snapshots.Any(), Found);
        opportunity.MoveForward(OpportunityStatus.Applied, Applied, Actor.Owner);
        return opportunity;
    }

    [Fact]
    public void Replacing_the_notes_keeps_only_the_new_text()
    {
        var opportunity = AppliedOpportunity();
        opportunity.ReplaceNotes("Recruiter: Ana. Salary agreed at 80k.", Later);

        opportunity.ReplaceNotes("Second round on Friday.", Later.AddDays(1));

        opportunity.Notes.ShouldBe("Second round on Friday.");
    }

    [Fact]
    public void Editing_the_notes_records_no_transition_and_leaves_the_status_alone()
    {
        var opportunity = AppliedOpportunity();

        opportunity.ReplaceNotes("Recruiter: Ana.", Later);

        opportunity.Transitions.ShouldHaveSingleItem().ToStatus.ShouldBe(OpportunityStatus.Applied);
        opportunity.Status.ShouldBe(OpportunityStatus.Applied);
        opportunity.AppliedAt.ShouldBe(Applied);
    }

    [Fact]
    public void Editing_the_notes_is_a_change_of_the_opportunity()
    {
        var opportunity = AppliedOpportunity();

        opportunity.ReplaceNotes("Recruiter: Ana.", Later);

        opportunity.UpdatedAt.ShouldBe(Later);
        opportunity.Version.ShouldBe(3);
    }

    [Fact]
    public void Notes_can_be_cleared_but_not_set_to_null()
    {
        var opportunity = AppliedOpportunity();
        opportunity.ReplaceNotes("Recruiter: Ana.", Later);

        opportunity.ReplaceNotes("", Later.AddDays(1));

        opportunity.Notes.ShouldBeEmpty();
        Should.Throw<ArgumentNullException>(() => opportunity.ReplaceNotes(null!, Later.AddDays(2)));
    }
}
