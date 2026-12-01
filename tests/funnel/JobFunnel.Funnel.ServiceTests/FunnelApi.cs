using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace JobFunnel.Funnel.ServiceTests;

/// <summary>
/// The Funnel API's opportunity operations, as tests call them through a client.
/// </summary>
internal static class FunnelApi
{
    public static readonly Uri OpportunitiesUri = new("/v1/opportunities", UriKind.Relative);

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public static Uri NotesOf(string opportunityId) => new($"/v1/opportunities/{opportunityId}/notes", UriKind.Relative);

    /// <summary>
    /// The opportunities of the client's tenant.
    /// </summary>
    public static async Task<JsonArray> ListAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonObject>(OpportunitiesUri, Cancellation))!["items"]!.AsArray();

    /// <summary>
    /// Registers <paramref name="posting"/>, one added by hand by default, and returns the id of
    /// the opportunity it enters the funnel as.
    /// </summary>
    public static async Task<string> RegisterAsync(HttpClient client, JsonObject? posting = null)
    {
        using var response = await client.PostAsJsonAsync(OpportunitiesUri, posting ?? Postings.Manual(), Cancellation);
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (string)(await response.Content.ReadFromJsonAsync<JsonObject>(Cancellation))!["id"]!;
    }

    public static Task<HttpResponseMessage> ReplaceNotesAsync(HttpClient client, string opportunityId, string? notes) =>
        client.PutAsJsonAsync(NotesOf(opportunityId), new JsonObject { ["notes"] = notes }, Cancellation);

    public static async Task<string?> ReadNotesAsync(HttpClient client, string opportunityId) =>
        (string?)(await client.GetFromJsonAsync<JsonObject>(NotesOf(opportunityId), Cancellation))!["notes"];
}
