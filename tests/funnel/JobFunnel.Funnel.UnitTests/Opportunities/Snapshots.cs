using JobFunnel.Funnel.Domain.Opportunities;

namespace JobFunnel.Funnel.UnitTests.Opportunities;

internal static class Snapshots
{
    public static PostingSnapshot Any() => new()
    {
        Title = "Backend Engineer",
        Company = "Fictitious Ltd",
        Url = new Uri("https://jobs.example/backend-engineer"),
        Location = "Lisbon",
        WorkMode = WorkMode.Remote,
        Level = "Senior",
        International = true,
        SalaryText = "",
        Channel = "Example Board",
        Origin = Origin.AutomatedSearch,
        FitScore = 80,
        FitReason = "Strong match on .NET and messaging",
        PublishedAt = new DateOnly(2026, 11, 1),
        PostingVersion = 1,
        Terms = [".NET", "RabbitMQ"],
    };
}
