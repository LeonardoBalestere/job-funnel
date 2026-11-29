using JobFunnel.Funnel.Domain.Opportunities;
using JobFunnel.Funnel.Domain.Tenancy;

namespace JobFunnel.Funnel.ServiceTests;

/// <summary>
/// Opportunities for tests to arrange, each under a tenant of its own.
/// </summary>
internal static class Opportunities
{
    public static readonly DateTimeOffset Found = new(2026, 10, 1, 9, 0, 0, TimeSpan.Zero);

    public static TenantId NewTenant() => new(Guid.NewGuid());

    public static string NewPostingId() => Guid.NewGuid().ToString("N")[..16];

    public static PostingSnapshot Snapshot(string title = "Backend Engineer") => new()
    {
        Title = title,
        Company = "Fictitious Ltd",
        Url = new Uri("https://jobs.example/fictitious/backend-engineer"),
        Location = "Lisbon, Portugal",
        WorkMode = WorkMode.Remote,
        Level = "Senior",
        Channel = "Example Board",
        Origin = Origin.AutomatedSearch,
        FitScore = 70,
        FitReason = "Fictitious",
        PostingVersion = 1,
        Terms = [".NET"],
    };

    public static Opportunity Register(TenantId tenant, PostingSnapshot? snapshot = null, DateTimeOffset? at = null) =>
        Opportunity.Register(tenant, NewPostingId(), snapshot ?? Snapshot(), at ?? Found);
}
