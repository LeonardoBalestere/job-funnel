using JobFunnel.Catalog.Domain;
using JobFunnel.Catalog.Domain.Duplicates;
using JobFunnel.Catalog.Domain.Postings;
using JobFunnel.Catalog.Domain.Taxonomy;
using JobFunnel.Catalog.Domain.Tenancy;

namespace JobFunnel.Catalog.UnitTests.Duplicates;

/// <summary>
/// Catalog rules 3 and 4: a match under another link waits for the owner, and a merge leaves one
/// posting with the other as its Alias.
/// </summary>
public class DuplicateCandidateTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 27, 9, 0, 0, TimeSpan.Zero);
    private static readonly TenantId Tenant = new(Guid.Parse("0b9a3c1e-7d42-4f5a-9e61-2c8d4b7a1f03"));

    private static JobPosting Posting(string link, string title = "Backend Engineer", string company = "Fictitious Ltd", TenantId? tenant = null) =>
        JobPosting.Catalog(tenant ?? Tenant, new Uri(link), new JobPostingDetails
        {
            Title = title,
            Company = company,
            WorkMode = WorkMode.Remote,
            Origin = Origin.Manual,
        }, TaxonomyMatches.None, At);

    [Theory]
    [InlineData("Backend Engineer", "backend engineer")]
    [InlineData("Engenheiro de Software (Sênior)", "engenheiro de software - senior")]
    [InlineData("  Backend\tEngineer ", "Backend-Engineer")]
    public void Titles_that_differ_in_case_accents_punctuation_or_spacing_match(string one, string other) =>
        PostingMatch.KeyOf("Acme", one).ShouldBe(PostingMatch.KeyOf("ACME", other));

    [Fact]
    public void Different_words_do_not_match()
    {
        PostingMatch.KeyOf("Acme", "Backend Engineer").ShouldNotBe(PostingMatch.KeyOf("Acme", "Backend Engineer II"));
        PostingMatch.KeyOf("Acme", "Backend Engineer").ShouldNotBe(PostingMatch.KeyOf("Acme Ltd", "Backend Engineer"));
        PostingMatch.KeyOf("Acme Backend", "Engineer").ShouldNotBe(PostingMatch.KeyOf("Acme", "Backend Engineer"));
    }

    [Fact]
    public void A_match_under_another_link_is_a_pending_candidate_pairing_the_existing_posting_with_the_new()
    {
        var existing = Posting("https://jobs.example/a");
        var newcomer = Posting("https://jobs.example/b", title: "backend engineer");

        var candidate = DuplicateCandidate.Detect(existing, newcomer, At).ShouldNotBeNull();

        candidate.ExistingPostingId.ShouldBe(existing.Id);
        candidate.NewPostingId.ShouldBe(newcomer.Id);
        candidate.Status.ShouldBe(DuplicateStatus.Pending);
        candidate.TenantId.ShouldBe(Tenant);
    }

    [Fact]
    public void The_same_posting_another_title_or_another_tenant_is_no_candidate()
    {
        var existing = Posting("https://jobs.example/a");

        DuplicateCandidate.Detect(existing, Posting("https://jobs.example/a#x"), At).ShouldBeNull();
        DuplicateCandidate.Detect(existing, Posting("https://jobs.example/b", title: "Frontend Engineer"), At).ShouldBeNull();
        DuplicateCandidate.Detect(existing, Posting("https://jobs.example/b", tenant: new TenantId(Guid.NewGuid())), At).ShouldBeNull();
    }

    [Fact]
    public void A_candidate_is_decided_once()
    {
        var candidate = DuplicateCandidate.Detect(Posting("https://jobs.example/a"), Posting("https://jobs.example/b"), At)!;

        candidate.MarkDistinct(At.AddHours(1));

        candidate.Status.ShouldBe(DuplicateStatus.Distinct);
        candidate.DecidedAt.ShouldBe(At.AddHours(1));
        Should.Throw<DomainRuleException>(() => candidate.Merge(At.AddHours(2)));
    }

    [Fact]
    public void Absorbing_a_duplicate_takes_its_id_and_aliases_and_announces_the_next_version()
    {
        var survivor = Posting("https://jobs.example/a");
        var duplicate = JobPosting.Restore(Tenant, "fedcba9876543210", ["0000000000000001"], new Uri("https://jobs.example/b"), survivor.Details, survivor.Classification, 3, At);

        var recataloged = survivor.Absorb(duplicate, At.AddHours(1));

        survivor.Aliases.ShouldBe(["fedcba9876543210", "0000000000000001"]);
        survivor.Version.ShouldBe(2);
        recataloged.PostingId.ShouldBe(survivor.Id);
        recataloged.PostingVersion.ShouldBe(2);
        recataloged.Aliases.ShouldBe(["fedcba9876543210", "0000000000000001"]);
        recataloged.Link.ShouldBe(survivor.Link);
        Should.Throw<DomainRuleException>(() => survivor.Absorb(duplicate, At.AddHours(2)));
        Should.Throw<DomainRuleException>(() => survivor.Absorb(survivor, At.AddHours(2)));
    }
}
