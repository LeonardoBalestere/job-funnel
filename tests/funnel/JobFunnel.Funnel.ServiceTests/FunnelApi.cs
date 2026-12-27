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

    public static readonly Uri ReminderSettingsUri = new("/v1/reminder-settings", UriKind.Relative);

    public static readonly Uri DeadlinesUri = new("/v1/deadlines", UriKind.Relative);

    public static Task<HttpResponseMessage> ProcessDeadlinesAsync(HttpClient client) =>
        client.PostAsync(DeadlinesUri, content: null, Cancellation);

    public static Uri FollowUpsOf(string opportunityId) => new($"/v1/opportunities/{opportunityId}/follow-ups", UriKind.Relative);

    public static Task<HttpResponseMessage> RecordFollowUpAsync(HttpClient client, string opportunityId) =>
        client.PostAsync(FollowUpsOf(opportunityId), content: null, Cancellation);

    public static Task<HttpResponseMessage> ReplaceReminderSettingsAsync(HttpClient client, JsonObject settings) =>
        client.PutAsJsonAsync(ReminderSettingsUri, settings, Cancellation);

    public static async Task<JsonObject> ReadReminderSettingsAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonObject>(ReminderSettingsUri, Cancellation))!;

    public static Uri TransitionsOf(string opportunityId) => new($"/v1/opportunities/{opportunityId}/transitions", UriKind.Relative);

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

    /// <summary>
    /// The opportunity <paramref name="opportunityId"/> as the client's tenant lists it.
    /// </summary>
    public static async Task<JsonObject> FindAsync(HttpClient client, string opportunityId) =>
        (await ListAsync(client)).Single(item => (string?)item!["id"] == opportunityId)!.AsObject();

    /// <summary>
    /// Asks to change the opportunity's status to <paramref name="status"/>, as the client last
    /// saw it at <paramref name="version"/>.
    /// </summary>
    public static Task<HttpResponseMessage> ChangeStatusAsync(HttpClient client, string opportunityId, string status, int version, string? discardReason = null) =>
        client.PostAsJsonAsync(
            TransitionsOf(opportunityId),
            new JsonObject { ["status"] = status, ["discardReason"] = discardReason, ["version"] = version },
            Cancellation);

    /// <summary>
    /// Changes the opportunity's status from the version the list shows, and returns the
    /// opportunity as the response describes it.
    /// </summary>
    public static async Task<JsonObject> ChangeStatusOrFailAsync(HttpClient client, string opportunityId, string status, string? discardReason = null)
    {
        var version = (int)(await FindAsync(client, opportunityId))["version"]!;
        using var response = await ChangeStatusAsync(client, opportunityId, status, version, discardReason);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<JsonObject>(Cancellation))!;
    }

    /// <summary>
    /// The opportunity's transitions, in the order they happened.
    /// </summary>
    public static async Task<JsonArray> ReadTransitionsAsync(HttpClient client, string opportunityId) =>
        (await client.GetFromJsonAsync<JsonObject>(TransitionsOf(opportunityId), Cancellation))!["items"]!.AsArray();
}
