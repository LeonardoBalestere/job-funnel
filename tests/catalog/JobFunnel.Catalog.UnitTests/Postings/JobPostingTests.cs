using JobFunnel.Catalog.Domain;
using JobFunnel.Catalog.Domain.Postings;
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
        Terms = [".NET"],
    };

    [Fact]
    public void A_posting_takes_the_id_and_the_link_its_normalized_link_gives_it()
    {
        var posting = JobPosting.Catalog(Tenant, new Uri("http://Jobs.Example:80/fictitious/backend-engineer#apply"), Details(), Found);

        posting.Id.ShouldBe("5c3393ea0baea3b0");
        posting.Link.ShouldBe(new Uri("https://jobs.example/fictitious/backend-engineer"));
        posting.TenantId.ShouldBe(Tenant);
        posting.Version.ShouldBe(1);
    }

    [Fact]
    public void Cataloging_announces_the_whole_posting_for_its_tenant()
    {
        var posting = JobPosting.Catalog(Tenant, new Uri("https://jobs.example/fictitious/backend-engineer"), Details(), Found);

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
            Tenant, new Uri("https://jobs.example/a"), Details(Origin.Manual) with { FitScore = 80, FitReason = "Good" }, Found));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(101)]
    public void A_fit_score_is_from_0_to_100(int score)
    {
        Should.Throw<DomainRuleException>(() => JobPosting.Catalog(
            Tenant, new Uri("https://jobs.example/a"), Details() with { FitScore = score }, Found));
    }

    [Fact]
    public void A_posting_has_a_title_and_a_company()
    {
        Should.Throw<DomainRuleException>(() => JobPosting.Catalog(Tenant, new Uri("https://jobs.example/a"), Details() with { Title = " " }, Found));
        Should.Throw<DomainRuleException>(() => JobPosting.Catalog(Tenant, new Uri("https://jobs.example/a"), Details() with { Company = "" }, Found));
    }

    [Fact]
    public void A_posting_has_an_http_or_https_link()
    {
        Should.Throw<DomainRuleException>(() => JobPosting.Catalog(Tenant, new Uri("ftp://jobs.example/a"), Details(), Found));
    }
}
