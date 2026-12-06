using System.Text.Json.Nodes;

namespace JobFunnel.Funnel.ServiceTests;

/// <summary>
/// Postings as a client sends them to be registered, as JSON so a test can change or break any field.
/// </summary>
internal static class Postings
{
    /// <summary>
    /// A link no other posting has, already normalized.
    /// </summary>
    public static string NewLink() => $"https://jobs.example/fictitious/{Guid.NewGuid():N}";

    /// <summary>
    /// A posting the owner adds by hand, at <paramref name="url"/> or at a link of its own: it has
    /// no fit assessment.
    /// </summary>
    public static JsonObject Manual(string? url = null) => new()
    {
        ["title"] = "Backend Engineer, Integrations",
        ["company"] = "Fictitious Ltd",
        ["url"] = url ?? NewLink(),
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
    public static JsonObject Found(string origin, string? url = null)
    {
        var posting = Manual(url);
        posting["origin"] = origin;
        posting["fitScore"] = 82;
        posting["fitReason"] = "Matches .NET and SQL Server.";
        return posting;
    }
}
