using JobFunnel.Catalog.Domain;
using JobFunnel.Catalog.Domain.Postings;
using JobFunnel.Catalog.Domain.Taxonomy;
using JobFunnel.Catalog.Domain.Tenancy;

namespace JobFunnel.Catalog.UnitTests.Postings;

/// <summary>
/// A Job Posting is cataloged under the id its link gives it, and announced with the whole posting.
/// </summary>
public class JobPostingTests
{
    private static readonly DateTimeOffset Found = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly TenantId Tenant = new(Guid.Parse("0b9a3c1e-7d42-4f5a-9e61-2c8d4b7a1f03"));

    private static JobPostingDetails Details(Origin origin = Origin.AutomatedSearch) => new()
    {
        Title = "Backend Engineer",
        Company = "Fictitious Ltd",
        WorkMode = WorkMode.Remote,
        Origin = origin,
        FitScore = origin == Origin.Manual ? null : 70,
        FitReason = origin == Origin.Manual ? null : "Fictitious",
        Terms = [new PostingTerm(".NET", RequirementLevel.Required)],
    };

    [Fact]
    public void A_posting_takes_the_id_and_the_link_its_normalized_link_gives_it()
    {
        var posting = JobPosting.Catalog(Tenant, new Uri("http://Jobs.Example:80/fictitious/backend-engineer#apply"), Details(), TaxonomyMatches.None, Found);

        posting.Id.ShouldBe("5c3393ea0baea3b0");
        posting.Link.ShouldBe(new Uri("https://jobs.example/fictitious/backend-engineer"));
        posting.TenantId.ShouldBe(Tenant);
        posting.Version.ShouldBe(1);
    }

    [Fact]
    public void Cataloging_announces_the_whole_posting_for_its_tenant()
    {
        var posting = JobPosting.Catalog(Tenant, new Uri("https://jobs.example/fictitious/backend-engineer"), Details(), TaxonomyMatches.None, Found);

        var cataloged = posting.Cataloged.ShouldNotBeNull();
        cataloged.TenantId.ShouldBe(Tenant);
        cataloged.PostingId.ShouldBe(posting.Id);
        cataloged.PostingVersion.ShouldBe(1);
        cataloged.OccurredAt.ShouldBe(Found);
        cataloged.Link.ShouldBe(posting.Link);
        cataloged.Posting.ShouldBe(posting.Details);
    }

    [Fact]
    public void A_posting_added_by_hand_has_no_fit_assessment()
    {
        Should.Throw<DomainRuleException>(() => JobPosting.Catalog(
            Tenant, new Uri("https://jobs.example/a"), Details(Origin.Manual) with { FitScore = 80, FitReason = "Good" }, TaxonomyMatches.None, Found));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(101)]
    public void A_fit_score_is_from_0_to_100(int score)
    {
        Should.Throw<DomainRuleException>(() => JobPosting.Catalog(
            Tenant, new Uri("https://jobs.example/a"), Details() with { FitScore = score }, TaxonomyMatches.None, Found));
    }

    [Fact]
    public void A_posting_has_a_title_and_a_company()
    {
        Should.Throw<DomainRuleException>(() => JobPosting.Catalog(Tenant, new Uri("https://jobs.example/a"), Details() with { Title = " " }, TaxonomyMatches.None, Found));
        Should.Throw<DomainRuleException>(() => JobPosting.Catalog(Tenant, new Uri("https://jobs.example/a"), Details() with { Company = "" }, TaxonomyMatches.None, Found));
    }

    [Fact]
    public void A_posting_has_an_http_or_https_link()
    {
        Should.Throw<DomainRuleException>(() => JobPosting.Catalog(Tenant, new Uri("ftp://jobs.example/a"), Details(), TaxonomyMatches.None, Found));
    }

    [Fact]
    public void A_known_spelling_resolves_to_its_term_and_an_unknown_one_stays_pending_under_its_own_name()
    {
        var matches = new TaxonomyMatches(
            new Dictionary<string, TaxonomyEntry> { ["dotnet core"] = new("term-1", ".NET Core") },
            new Dictionary<string, TaxonomyEntry> { ["linkedin"] = new("channel-1", "LinkedIn") });
        var details = Details() with
        {
            Channel = "linkedIn",
            Terms = [new PostingTerm("DotNet  Core", RequirementLevel.Required), new PostingTerm("Kafka", RequirementLevel.NiceToHave)],
        };

        var posting = JobPosting.Catalog(Tenant, new Uri("https://jobs.example/a"), details, matches, Found);

        posting.Classification.Terms.ShouldBe(
        [
            new ClassifiedTerm("DotNet  Core", RequirementLevel.Required, "term-1", ".NET Core"),
            new ClassifiedTerm("Kafka", RequirementLevel.NiceToHave, null, "Kafka"),
        ]);
        posting.Classification.ChannelId.ShouldBe("channel-1");
        posting.Classification.ChannelName.ShouldBe("LinkedIn");
        posting.Cataloged!.Classification.ShouldBe(posting.Classification);
    }

    [Fact]
    public void A_pending_channel_keeps_the_name_it_was_received_with()
    {
        var posting = JobPosting.Catalog(Tenant, new Uri("https://jobs.example/a"), Details() with { Channel = "Some Board" }, TaxonomyMatches.None, Found);

        posting.Classification.ChannelId.ShouldBeNull();
        posting.Classification.ChannelName.ShouldBe("Some Board");
    }

    [Theory]
    [InlineData("C#", "c#")]
    [InlineData(" .NET   Core ", ".net core")]
    [InlineData("Sênior", "sênior")]
    public void A_spelling_key_ignores_case_and_repeated_spaces(string spelling, string key) =>
        Spelling.KeyOf(spelling).ShouldBe(key);

    [Fact]
    public void Punctuation_tells_spellings_apart()
    {
        Spelling.KeyOf("C#").ShouldNotBe(Spelling.KeyOf("C"));
        Spelling.KeyOf("C++").ShouldNotBe(Spelling.KeyOf("C"));
    }

    [Fact]
    public void A_posting_states_each_term_once()
    {
        var details = Details() with { Terms = [new PostingTerm("Kafka", RequirementLevel.Required), new PostingTerm("kafka", RequirementLevel.Mentioned)] };

        Should.Throw<DomainRuleException>(() => JobPosting.Catalog(Tenant, new Uri("https://jobs.example/a"), details, TaxonomyMatches.None, Found));
    }

    [Fact]
    public void Recataloging_announces_the_next_version_only_when_the_posting_resolves_differently()
    {
        var details = Details() with { Terms = [new PostingTerm("dotnet core", RequirementLevel.Required)] };
        var posting = JobPosting.Catalog(Tenant, new Uri("https://jobs.example/a"), details, TaxonomyMatches.None, Found);

        posting.Recatalog(TaxonomyMatches.None, Found.AddDays(1)).ShouldBeNull();
        posting.Version.ShouldBe(1);

        var known = new TaxonomyMatches(new Dictionary<string, TaxonomyEntry> { ["dotnet core"] = new("term-1", ".NET Core") }, new Dictionary<string, TaxonomyEntry>());
        var recataloged = posting.Recatalog(known, Found.AddDays(1)).ShouldNotBeNull();

        posting.Version.ShouldBe(2);
        recataloged.PostingVersion.ShouldBe(2);
        recataloged.Classification.TermNames.ShouldBe([".NET Core"]);
        posting.Recatalog(known, Found.AddDays(2)).ShouldBeNull();
    }
}
