using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace JobFunnel.Reminders;

/// <summary>
/// Sends the email.
/// </summary>
internal interface IReminderMail
{
    Task SendAsync(string from, string to, ReminderEmail email, CancellationToken cancellationToken);
}

/// <summary>
/// What one run did, for the log.
/// </summary>
public sealed record ReminderOutcome(int Discarded, int Due, bool Sent);

/// <summary>
/// One run of the Reminders function (ADR 0012). It holds no rules: it signs in with the client
/// credentials grant, has Funnel process the deadlines, lists the opportunities, and emails the owner
/// the ones Funnel says are due for a follow-up, only when there is one. Any failure is thrown, so
/// the invocation fails and Lambda tries it again.
/// </summary>
internal sealed class ReminderRun(
    HttpClient http,
    ReminderConfiguration configuration,
    Func<CancellationToken, Task<string>> clientSecret,
    IReminderMail mail,
    TimeProvider time)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    public async Task<ReminderOutcome> RunAsync(CancellationToken cancellationToken)
    {
        var token = await SignInAsync(cancellationToken);

        using var deadlines = await SendAsync(HttpMethod.Post, "v1/deadlines", token, cancellationToken);
        var processed = await deadlines.Content.ReadFromJsonAsync<ProcessedDeadlines>(Json, cancellationToken);

        using var listed = await SendAsync(HttpMethod.Get, "v1/opportunities", token, cancellationToken);
        var list = await listed.Content.ReadFromJsonAsync<OpportunityList>(Json, cancellationToken)
            ?? throw new InvalidOperationException("Funnel answered an empty list.");
        var due = list.Items.Where(item => item.FollowUpDue).ToList();
        if (due.Count == 0)
        {
            return new ReminderOutcome(processed?.Discarded ?? 0, 0, Sent: false);
        }

        var email = ReminderEmail.For(due, configuration.Language, configuration.Board, time.GetUtcNow());
        await mail.SendAsync(configuration.Sender, configuration.Recipient, email, cancellationToken);
        return new ReminderOutcome(processed?.Discarded ?? 0, due.Count, Sent: true);
    }

    private async Task<string> SignInAsync(CancellationToken cancellationToken)
    {
        var secret = await clientSecret(cancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Post, configuration.TokenEndpoint)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["scope"] = configuration.Scope,
            }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{configuration.ClientId}:{secret}")));
        using var response = await http.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, "The user pool refused the client credentials", cancellationToken);
        var token = await response.Content.ReadFromJsonAsync<TokenResponse>(Json, cancellationToken);
        return token?.AccessToken is { Length: > 0 } accessToken
            ? accessToken
            : throw new InvalidOperationException("The user pool answered without an access token.");
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string token, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, new Uri(configuration.FunnelApi, path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        // Funnel's request continues the run's trace (#78).
        if (Activity.Current is { IdFormat: ActivityIdFormat.W3C, Id: { } traceParent })
        {
            request.Headers.Add("traceparent", traceParent);
        }

        var response = await http.SendAsync(request, cancellationToken);
        try
        {
            await EnsureSuccessAsync(response, $"Funnel refused {method} /{path}", cancellationToken);
            return response;
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, string what, CancellationToken cancellationToken)
    {
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            throw new HttpRequestException($"{what}: {(int)response.StatusCode} {body}", null, response.StatusCode);
        }
    }

    private sealed record TokenResponse([property: JsonPropertyName("access_token")] string? AccessToken);

    private sealed record ProcessedDeadlines(int Discarded);

    private sealed record OpportunityList(IReadOnlyList<DueOpportunity> Items);
}

/// <summary>
/// An opportunity as Funnel lists it; only what the email needs.
/// </summary>
internal sealed record DueOpportunity
{
    public required Guid Id { get; init; }

    public required string Title { get; init; }

    public required string Company { get; init; }

    public required string Status { get; init; }

    public DateTimeOffset? LastFollowUpAt { get; init; }

    public required DateTimeOffset StatusEnteredAt { get; init; }

    public bool FollowUpDue { get; init; }
}
