using System.Diagnostics;
using System.Net;
using System.Text;

namespace JobFunnel.Reminders.UnitTests;

/// <summary>
/// The function against a stand-in user pool and Funnel: it signs in, has Funnel process the
/// deadlines, and emails only the opportunities Funnel says are due, only when there is one.
/// </summary>
public sealed class ReminderRunTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 27, 8, 0, 0, TimeSpan.Zero);

    private readonly StandIn _standIn = new();
    private readonly HttpClient _http;
    private readonly RecordingMail _mail = new();

    public ReminderRunTests() => _http = new HttpClient(_standIn);

    private static ReminderConfiguration Configuration(string language = "en") => new()
    {
        FunnelApi = new Uri("https://api.example.com"),
        TokenEndpoint = new Uri("https://auth.example.com/oauth2/token"),
        ClientId = "reminders-client",
        ClientSecretParameter = "/job-funnel/reminders/client-secret",
        Scope = "job-funnel/reminders",
        Sender = "funnel@example.com",
        Recipient = "owner@example.com",
        Board = new Uri("https://site.example/funnel"),
        Language = language,
    };

    private ReminderRun Run(string language = "en") =>
        new(_http, Configuration(language), _ => Task.FromResult("s3cret"), _mail, new FixedTime(Now));

    private static string Item(string company, string title, bool due, DateTimeOffset? lastFollowUpAt = null, DateTimeOffset? statusEnteredAt = null) =>
        $$"""
        {"id":"{{Guid.NewGuid()}}","postingId":"p","status":"Applied","title":"{{title}}","company":"{{company}}",
         "lastFollowUpAt":{{(lastFollowUpAt is { } at ? $"\"{at:O}\"" : "null")}},
         "statusEnteredAt":"{{statusEnteredAt ?? Now.AddDays(-20):O}}","followUpDue":{{(due ? "true" : "false")}}}
        """;

    [Fact]
    public async Task It_signs_in_processes_the_deadlines_and_emails_the_opportunities_due()
    {
        _standIn.Items = [
            Item("Acme", "Backend Engineer", due: true, statusEnteredAt: Now.AddDays(-9)),
            Item("Globex", "Platform Engineer", due: false),
            Item("Initech", "SRE", due: true, lastFollowUpAt: Now.AddDays(-15)),
        ];
        _standIn.Discarded = 2;

        var outcome = await Run().RunAsync(TestContext.Current.CancellationToken);

        outcome.ShouldBe(new ReminderOutcome(Discarded: 2, Due: 2, Sent: true));
        _standIn.Requests.Select(r => $"{r.Method} {r.Uri.AbsolutePath}").ShouldBe(
            ["POST /oauth2/token", "POST /v1/deadlines", "GET /v1/opportunities"]);
        _standIn.Requests[0].Authorization.ShouldBe($"Basic {Convert.ToBase64String(Encoding.UTF8.GetBytes("reminders-client:s3cret"))}");
        _standIn.Requests[0].Body.ShouldBe("grant_type=client_credentials&scope=job-funnel%2Freminders");
        _standIn.Requests.Skip(1).ShouldAllBe(r => r.Authorization == "Bearer the-token");

        var (from, to, email) = _mail.Sent.ShouldHaveSingleItem();
        from.ShouldBe("funnel@example.com");
        to.ShouldBe("owner@example.com");
        email.Subject.ShouldBe("Job Funnel: 2 follow-ups due");
        // The longest without contact first.
        email.Text.ShouldContain("- Initech: SRE (15 days since the last contact)");
        email.Text.ShouldContain("- Acme: Backend Engineer (9 days since the last contact)");
        email.Text.IndexOf("Initech", StringComparison.Ordinal).ShouldBeLessThan(email.Text.IndexOf("Acme", StringComparison.Ordinal));
        email.Text.ShouldContain("https://site.example/funnel?open=");
        email.Text.ShouldNotContain("Globex");
    }

    [Fact]
    public async Task It_writes_in_the_owners_language()
    {
        _standIn.Items = [Item("Acme", "Backend Engineer", due: true, statusEnteredAt: Now.AddDays(-1))];

        await Run("pt").RunAsync(TestContext.Current.CancellationToken);

        var email = _mail.Sent.ShouldHaveSingleItem().Email;
        email.Subject.ShouldBe("Job Funnel: 1 follow-up pendente");
        email.Text.ShouldContain("Uma vaga pede follow-up:");
        email.Text.ShouldContain("- Acme: Backend Engineer (1 dia sem contato)");
    }

    [Fact]
    public async Task Nothing_due_sends_nothing()
    {
        _standIn.Items = [Item("Globex", "Platform Engineer", due: false)];

        var outcome = await Run().RunAsync(TestContext.Current.CancellationToken);

        outcome.ShouldBe(new ReminderOutcome(0, 0, Sent: false));
        _mail.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_failure_fails_the_run_so_it_is_retried_and_sends_nothing()
    {
        _standIn.FunnelStatus = HttpStatusCode.BadGateway;

        var failure = await Should.ThrowAsync<HttpRequestException>(() => Run().RunAsync(TestContext.Current.CancellationToken));

        failure.StatusCode.ShouldBe(HttpStatusCode.BadGateway);
        failure.Message.ShouldContain("POST /v1/deadlines");
        _mail.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task Refused_credentials_fail_the_run()
    {
        _standIn.TokenStatus = HttpStatusCode.BadRequest;

        await Should.ThrowAsync<HttpRequestException>(() => Run().RunAsync(TestContext.Current.CancellationToken));

        _standIn.Requests.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Funnels_requests_continue_the_runs_trace()
    {
        using var activity = new Activity("test run").SetIdFormat(ActivityIdFormat.W3C).Start();

        await Run().RunAsync(TestContext.Current.CancellationToken);

        _standIn.Requests.Skip(1).ShouldAllBe(r => r.TraceParent != null && r.TraceParent.Contains(activity.TraceId.ToString()));
    }

    [Fact]
    public void The_configuration_comes_from_the_environment()
    {
        var environment = new Dictionary<string, string>
        {
            ["FUNNEL_API_URL"] = "https://api.example.com",
            ["TOKEN_ENDPOINT"] = "https://auth.example.com/oauth2/token",
            ["CLIENT_ID"] = "id",
            ["CLIENT_SECRET_PARAMETER"] = "/secret",
            ["SCOPE"] = "job-funnel/reminders",
            ["SENDER"] = "from@example.com",
            ["RECIPIENT"] = "to@example.com",
            ["BOARD_URL"] = "https://site.example/funnel",
            ["LANGUAGE"] = "pt",
        };

        var configuration = ReminderConfiguration.FromEnvironment(name => environment.GetValueOrDefault(name));

        configuration.Language.ShouldBe("pt");
        configuration.Recipient.ShouldBe("to@example.com");
        environment.Remove("SENDER");
        Should.Throw<InvalidOperationException>(() => ReminderConfiguration.FromEnvironment(name => environment.GetValueOrDefault(name)))
            .Message.ShouldContain("SENDER");
    }

    public void Dispose()
    {
        _http.Dispose();
        _standIn.Dispose();
    }

    private sealed record Recorded(HttpMethod Method, Uri Uri, string? Authorization, string? Body, string? TraceParent);

    /// <summary>The user pool's token endpoint and Funnel's two calls.</summary>
    private sealed class StandIn : HttpMessageHandler
    {
        public List<Recorded> Requests { get; } = [];

        public IReadOnlyList<string> Items { get; set; } = [];

        public int Discarded { get; set; }

        public HttpStatusCode TokenStatus { get; set; } = HttpStatusCode.OK;

        public HttpStatusCode FunnelStatus { get; set; } = HttpStatusCode.OK;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add(new Recorded(
                request.Method,
                request.RequestUri!,
                request.Headers.Authorization?.ToString(),
                body,
                request.Headers.TryGetValues("traceparent", out var values) ? values.Single() : null));
            var (status, json) = request.RequestUri!.AbsolutePath switch
            {
                "/oauth2/token" => (TokenStatus, """{"access_token":"the-token","token_type":"Bearer","expires_in":3600}"""),
                "/v1/deadlines" => (FunnelStatus, $$"""{"discarded":{{Discarded}}}"""),
                "/v1/opportunities" => (FunnelStatus, "{\"items\":[" + string.Join(',', Items) + "],\"countsByStatus\":{}}"),
                _ => (HttpStatusCode.NotFound, "{}"),
            };
            return new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class RecordingMail : IReminderMail
    {
        public List<(string From, string To, ReminderEmail Email)> Sent { get; } = [];

        public Task SendAsync(string from, string to, ReminderEmail email, CancellationToken cancellationToken)
        {
            Sent.Add((from, to, email));
            return Task.CompletedTask;
        }
    }
}
