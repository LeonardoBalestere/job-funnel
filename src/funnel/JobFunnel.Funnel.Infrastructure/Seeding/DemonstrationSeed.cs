using JobFunnel.Funnel.Domain.Opportunities;
using JobFunnel.Funnel.Domain.Tenancy;
using JobFunnel.Funnel.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace JobFunnel.Funnel.Infrastructure.Seeding;

/// <summary>
/// The demonstration tenant's fictitious funnel (ADR 0008): opportunities in every Status, built
/// through the aggregate so they obey the same rules as real ones. Companies, people and links are
/// invented; links use the reserved <c>example</c> domain.
/// </summary>
/// <remarks>
/// Dates are relative to the first seeding, so a new database starts with a current-looking funnel.
/// Seeding adds only the postings the tenant does not have yet, so running it again changes nothing.
/// </remarks>
internal static class DemonstrationSeed
{
    private static readonly SeededOpportunity[] Opportunities =
    [
        new("d3e0a1b2c3d4e5f6", Snapshot("Senior Backend Engineer (.NET)", "Quillfeather Labs", "quillfeather/senior-backend-engineer", "Lisbon, Portugal", WorkMode.Remote, "Senior", international: true, "EUR 70k–85k", "LinkedIn", Origin.AutomatedSearch, 88, "Matches the .NET, messaging and SQL Server requirements; asks for event-driven design experience.", [".NET", "C#", "RabbitMQ", "SQL Server", "Event-driven architecture"]),
            FoundDaysAgo: 24, Moves: [(OpportunityStatus.Applied, 21), (OpportunityStatus.Interview, 9)]),
        new("7c41e9a05b3d2f18", Snapshot("Platform Engineer", "Brightmoor Logistics", "brightmoor/platform-engineer", "São Paulo, Brazil", WorkMode.Hybrid, "Mid-level", international: false, "", "Gupy", Origin.EmailAlert, 74, "Kubernetes and Terraform match; the role leans on Go, which is not on the résumé.", ["Kubernetes", "Terraform", "AWS", "Go"]),
            FoundDaysAgo: 2),
        new("a90f3c6d1e2b4875", Snapshot("Software Engineer, Payments", "Tidewater Finance", "tidewater/software-engineer-payments", "Remote, Europe", WorkMode.Remote, "Senior", international: true, "", "Wellfound", Origin.AutomatedSearch, 81, "Payments domain and C# match; mentions PCI DSS, which is unconfirmed.", ["C#", "ASP.NET Core", "PostgreSQL", "PCI DSS"]),
            FoundDaysAgo: 1),
        new("51b8d2e7f4a03c96", Snapshot("Backend Developer", "Copperleaf Studio", "copperleaf/backend-developer", "Curitiba, Brazil", WorkMode.OnSite, "Mid-level", international: false, "BRL 12k", "Indeed", Origin.AutomatedSearch, 52, "Mostly PHP with some .NET services; on-site only.", ["PHP", ".NET", "MySQL"]),
            FoundDaysAgo: 3),
        new("e2c7a4f9d0b16835", Snapshot("Senior .NET Developer", "Halberd Systems", "halberd/senior-dotnet-developer", "Porto, Portugal", WorkMode.Hybrid, "Senior", international: true, "EUR 60k", "LinkedIn", Origin.AutomatedSearch, 84, "Strong match on .NET and Azure; asks for team leadership.", [".NET", "Azure", "Microservices", "Leadership"]),
            FoundDaysAgo: 6, Moves: [(OpportunityStatus.ToApply, 5)]),
        new("0d6b9e3a7c2f5148", Snapshot("Backend Engineer", "Larkspur Health", "larkspur/backend-engineer", "Remote, Americas", WorkMode.Remote, "Senior", international: true, "", "Referral", Origin.Manual, null, null, ["C#", "SQL Server", "HL7 FHIR"]),
            FoundDaysAgo: 4),
        new("f8a2c5e1b9d04773", Snapshot("Software Engineer III", "Northgate Mobility", "northgate/software-engineer-iii", "Remote, Brazil", WorkMode.Remote, "Senior", international: false, "", "LinkedIn", Origin.AutomatedSearch, 79, "Event sourcing and .NET match; Kafka instead of RabbitMQ.", [".NET", "Kafka", "Event sourcing", "Docker"]),
            FoundDaysAgo: 15, Moves: [(OpportunityStatus.Applied, 13)]),
        new("3e9d7b1f6a0c2584", Snapshot("Senior Software Engineer, Integrations", "Saltmarsh Retail", "saltmarsh/senior-software-engineer-integrations", "Lisbon, Portugal", WorkMode.Hybrid, "Senior", international: true, "EUR 65k–75k", "Glassdoor", Origin.AutomatedSearch, 70, "Integrations and REST APIs match; requires Portuguese residency.", ["REST", "C#", "Azure Service Bus"]),
            FoundDaysAgo: 11, Moves: [(OpportunityStatus.ToApply, 10), (OpportunityStatus.Applied, 8)]),
        new("b4f1e8c3a7d95062", Snapshot("Backend Engineer, Growth", "Emberline Media", "emberline/backend-engineer-growth", "Remote, Worldwide", WorkMode.Remote, "Mid-level", international: true, "USD 90k", "Remote OK", Origin.EmailAlert, 66, "C# and Redis match; growth experimentation is new ground.", ["C#", "Redis", "A/B testing"]),
            FoundDaysAgo: 5, Moves: [(OpportunityStatus.Applied, 4)]),
        new("6a2e0f9b4c8d1735", Snapshot("Staff Engineer", "Wrenfield Insurance", "wrenfield/staff-engineer", "Remote, Europe", WorkMode.Remote, "Staff", international: true, "", "LinkedIn", Origin.AutomatedSearch, 77, "Architecture and .NET match; staff scope is a stretch.", [".NET", "Domain-driven design", "Architecture"]),
            FoundDaysAgo: 30, Moves: [(OpportunityStatus.Applied, 27), (OpportunityStatus.Interview, 14)]),
        new("c7d3a9e5f1b20486", Snapshot("Senior Backend Engineer", "Foxglove Energy", "foxglove/senior-backend-engineer", "Remote, Europe", WorkMode.Remote, "Senior", international: true, "EUR 80k", "Wellfound", Origin.AutomatedSearch, 91, "Matches nearly every requirement: .NET, SQL Server, RabbitMQ and Kubernetes.", [".NET", "SQL Server", "RabbitMQ", "Kubernetes"]),
            FoundDaysAgo: 40, Moves: [(OpportunityStatus.Applied, 38), (OpportunityStatus.Interview, 30), (OpportunityStatus.Offer, 3)]),
        new("29e6b0d4a8f3c157", Snapshot("Lead Backend Engineer", "Ashgrove Analytics", "ashgrove/lead-backend-engineer", "Remote, Brazil", WorkMode.Remote, "Lead", international: false, "", "Referral", Origin.AutomatedSearch, 86, "Leadership and .NET match; analytics workloads on SQL Server.", [".NET", "SQL Server", "Leadership", "Observability"]),
            FoundDaysAgo: 60, Moves: [(OpportunityStatus.Applied, 58), (OpportunityStatus.Interview, 50), (OpportunityStatus.Offer, 35), (OpportunityStatus.Accepted, 32)]),
        new("8f0c4e2a6d9b3571", Snapshot("Software Engineer", "Pinecrest Travel", "pinecrest/software-engineer", "Rio de Janeiro, Brazil", WorkMode.OnSite, "Junior", international: false, "", "Indeed", Origin.AutomatedSearch, 35, "Junior level and on-site only.", ["Java", "Spring"]),
            FoundDaysAgo: 20, Discard: (DiscardReason.NotInterested, 19)),
        new("d5a8f2c6e0b39714", Snapshot("Senior C# Engineer", "Marrowbone Games", "marrowbone/senior-csharp-engineer", "Remote, Europe", WorkMode.Remote, "Senior", international: true, "", "LinkedIn", Origin.AutomatedSearch, 72, "C# matches; game engine experience is a gap.", ["C#", "Unity", "Multiplayer networking"]),
            FoundDaysAgo: 45, Moves: [(OpportunityStatus.Applied, 43), (OpportunityStatus.Interview, 36)], Discard: (DiscardReason.RejectedByCompany, 28)),
        new("1b7e3d9f5a2c0468", Snapshot("Backend Engineer", "Glimmerbrook Telecom", "glimmerbrook/backend-engineer", "Remote, Brazil", WorkMode.Remote, "Mid-level", international: false, "", "Gupy", Origin.EmailAlert, 63, "Telecom billing on .NET; the posting is vague about the stack.", [".NET", "Oracle"]),
            FoundDaysAgo: 70, Moves: [(OpportunityStatus.Applied, 68)], Discard: (DiscardReason.NoResponse, 38)),
        new("4c0a6f8e2b5d9173", Snapshot("Senior Software Engineer", "Thornbury Legal", "thornbury/senior-software-engineer", "Lisbon, Portugal", WorkMode.Hybrid, "Senior", international: true, "", "Glassdoor", Origin.AutomatedSearch, 68, "Document workflows on .NET; the posting closed before applying.", [".NET", "Elasticsearch"]),
            FoundDaysAgo: 18, Moves: [(OpportunityStatus.ToApply, 17)], Discard: (DiscardReason.PostingClosed, 12)),
    ];

    public static async Task<int> ApplyAsync(FunnelDbContext db, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var existing = await db.Opportunities.Select(o => o.PostingId).ToListAsync(cancellationToken);
        var missing = Opportunities.Where(seeded => !existing.Contains(seeded.PostingId)).Select(seeded => seeded.Build(now)).ToList();

        db.Opportunities.AddRange(missing);
        await db.SaveChangesAsync(cancellationToken);
        return missing.Count;
    }

    private static PostingSnapshot Snapshot(
        string title, string company, string path, string location, WorkMode workMode, string level, bool international,
        string salaryText, string channel, Origin origin, int? fitScore, string? fitReason, string[] terms) => new()
        {
            Title = title,
            Company = company,
            Url = new Uri($"https://jobs.example/{path}"),
            Location = location,
            WorkMode = workMode,
            Level = level,
            International = international,
            SalaryText = salaryText,
            Channel = channel,
            Origin = origin,
            FitScore = fitScore,
            FitReason = fitReason,
            PostingVersion = 1,
            Terms = terms,
        };

    private sealed record SeededOpportunity(
        string PostingId,
        PostingSnapshot Snapshot,
        int FoundDaysAgo,
        (OpportunityStatus Status, int DaysAgo)[]? Moves = null,
        (DiscardReason Reason, int DaysAgo)? Discard = null)
    {
        public Opportunity Build(DateTimeOffset now)
        {
            var opportunity = Opportunity.Register(TenantId.Demonstration, PostingId, Snapshot with { PublishedAt = DateOnly.FromDateTime(now.AddDays(-FoundDaysAgo - 1).UtcDateTime) }, now.AddDays(-FoundDaysAgo));
            foreach (var (status, daysAgo) in Moves ?? [])
            {
                opportunity.MoveForward(status, now.AddDays(-daysAgo), Actor.Owner);
            }

            if (Discard is var (reason, discardedDaysAgo))
            {
                opportunity.Discard(reason, now.AddDays(-discardedDaysAgo), reason == DiscardReason.NoResponse ? Actor.System : Actor.Owner);
            }

            return opportunity;
        }
    }
}
