using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace JobFunnel.Import;

/// <summary>
/// The owner's side of the API host: Catalog's registration and Funnel's opportunities, called
/// with the owner's access token, as the web app calls them.
/// </summary>
internal sealed class JobFunnelApi(HttpClient http)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Every Opportunity of the owner's tenant, by its posting's id.
    /// </summary>
    public async Task<Dictionary<string, OpportunityState>> OpportunitiesAsync(CancellationToken cancellationToken)
    {
        var list = await GetAsync("/v1/opportunities", "Funnel refused the list of opportunities", cancellationToken);
        var opportunities = new Dictionary<string, OpportunityState>(StringComparer.Ordinal);
        foreach (var item in list["items"]!.AsArray())
        {
            var id = item!["id"]!.GetValue<Guid>();
            opportunities[item["postingId"]!.GetValue<string>()] = new OpportunityState(
                id,
                item["status"]!.GetValue<string>(),
                item["discardReason"]?.GetValue<string>(),
                item["version"]!.GetValue<int>(),
                Notes: "");
        }

        return opportunities;
    }

    public async Task<string> NotesAsync(Guid opportunity, CancellationToken cancellationToken) =>
        (await GetAsync($"/v1/opportunities/{opportunity}/notes", "Funnel refused the notes", cancellationToken))["notes"]?.GetValue<string>() ?? "";

    private async Task<JsonObject> GetAsync(string path, string what, CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync(path, cancellationToken);
        await EnsureAsync(response, what, cancellationToken);
        return await response.Content.ReadFromJsonAsync<JsonObject>(Json, cancellationToken)
            ?? throw new InvalidOperationException($"{what}: an empty answer.");
    }

    /// <summary>
    /// Registers the posting in Catalog; its id, as Catalog derived it.
    /// </summary>
    public async Task<string> RegisterAsync(ImportedPosting posting, CancellationToken cancellationToken)
    {
        using var response = await http.PostAsJsonAsync(
            "/v1/postings",
            new
            {
                posting.Title,
                posting.Company,
                posting.Url,
                posting.Location,
                posting.WorkMode,
                posting.Level,
                posting.International,
                posting.SalaryText,
                posting.Channel,
                posting.Origin,
                posting.FitScore,
                posting.FitReason,
                posting.PublishedAt,
                // The prototype did not tell required terms from the rest: each is only mentioned.
                Terms = posting.Terms?.Select(spelling => new { Spelling = spelling, RequirementLevel = "Mentioned" }).ToList(),
            },
            Json,
            cancellationToken);
        await EnsureAsync(response, "Catalog refused the posting", cancellationToken);
        return (await response.Content.ReadFromJsonAsync<JsonObject>(Json, cancellationToken))!["postingId"]!.GetValue<string>();
    }

    public async Task ChangeStatusAsync(OpportunityState opportunity, string status, string? discardReason, CancellationToken cancellationToken)
    {
        using var response = await http.PostAsJsonAsync(
            $"/v1/opportunities/{opportunity.Id}/transitions",
            new { status, discardReason, version = opportunity.Version },
            Json,
            cancellationToken);
        await EnsureAsync(response, $"Funnel refused the change to {status}", cancellationToken);
    }

    public async Task ReplaceNotesAsync(Guid opportunity, string notes, CancellationToken cancellationToken)
    {
        using var response = await http.PutAsJsonAsync($"/v1/opportunities/{opportunity}/notes", new { notes }, Json, cancellationToken);
        await EnsureAsync(response, "Funnel refused the notes", cancellationToken);
    }

    private static async Task EnsureAsync(HttpResponseMessage response, string what, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            throw new InvalidOperationException($"{what}: {(int)response.StatusCode}. Is the token the owner's, and current?");
        }

        throw new InvalidOperationException($"{what}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync(cancellationToken)}");
    }
}
