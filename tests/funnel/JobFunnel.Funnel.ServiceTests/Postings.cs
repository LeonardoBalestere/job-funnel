using System.Text.Json.Nodes;

namespace JobFunnel.Funnel.ServiceTests;

/// <summary>
/// Postings as a client sends them to be registered, as JSON so a test can change or break any field.
/// </summary>
internal static class Postings
{
    public static readonly Uri Register = new("/v1/opportunities", UriKind.Relative);

    /// <summary>
    /// A posting the owner adds by hand: it has no fit assessment.
    /// </summary>
    public static JsonObject Manual(string? postingId = null) => new()
    {
        ["postingId"] = postingId ?? Opportunities.NewPostingId(),
        ["title"] = "Backend Engineer, Integrations",
        ["company"] = "Fictitious Ltd",
        ["url"] = "https://jobs.example/fictitious/backend-engineer-integrations",
        ["location"] = "Porto, Portugal",
        ["workMode"] = "Hybrid",
        ["level"] = "Senior",
        ["international"] = true,
        ["salaryText"] = "EUR 70k",
        ["channel"] = "Referral",
        ["origin"] = "Manual",
        ["publishedAt"] = "2026-11-20",
        ["terms"] = new JsonArray(".NET", "SQL Server"),
        ["postingVersion"] = 1,
    };

    /// <summary>
    /// A posting the search found, with its fit assessment.
    /// </summary>
    public static JsonObject Found(string origin, string? postingId = null)
    {
        var posting = Manual(postingId);
        posting["origin"] = origin;
        posting["fitScore"] = 82;
        posting["fitReason"] = "Matches .NET and SQL Server.";
        return posting;
    }

    public static Uri NotesOf(string opportunityId) => new($"/v1/opportunities/{opportunityId}/notes", UriKind.Relative);
}
