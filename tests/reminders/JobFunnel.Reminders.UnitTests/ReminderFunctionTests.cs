using System.Text.Json;
using Amazon.Lambda.Core;
using Amazon.SimpleEmailV2;
using Amazon.SimpleEmailV2.Model;
using Amazon.SimpleSystemsManagement;
using Amazon.SimpleSystemsManagement.Model;
using NSubstitute;

namespace JobFunnel.Reminders.UnitTests;

/// <summary>
/// The handler as Lambda calls it: it reads its settings from the environment and its client's
/// secret from Parameter Store, and sends the email through SES.
/// </summary>
public sealed class ReminderFunctionTests : IDisposable
{
    private static readonly Dictionary<string, string> Environment = new()
    {
        ["FUNNEL_API_URL"] = "https://api.example.com",
        ["TOKEN_ENDPOINT"] = "https://auth.example.com/oauth2/token",
        ["CLIENT_ID"] = "reminders-client",
        ["CLIENT_SECRET_PARAMETER"] = "/job-funnel/reminders/client-secret",
        ["SCOPE"] = "job-funnel/reminders",
        ["SENDER"] = "funnel@example.com",
        ["RECIPIENT"] = "owner@example.com",
        ["BOARD_URL"] = "https://site.example/funnel",
    };

    private readonly StandIns.StandIn _standIn = new();
    private readonly HttpClient _http;
    private readonly IAmazonSimpleSystemsManagement _parameters = Substitute.For<IAmazonSimpleSystemsManagement>();
    private readonly IAmazonSimpleEmailServiceV2 _ses = Substitute.For<IAmazonSimpleEmailServiceV2>();
    private readonly ILambdaContext _context = Substitute.For<ILambdaContext>();
    private readonly List<string> _logged = [];

    public ReminderFunctionTests()
    {
        _http = new HttpClient(_standIn);
        _parameters.GetParameterAsync(Arg.Any<GetParameterRequest>(), Arg.Any<CancellationToken>())
            .Returns(new GetParameterResponse { Parameter = new Parameter { Value = "s3cret" } });
        _context.RemainingTime.Returns(TimeSpan.FromSeconds(60));
        var logger = Substitute.For<ILambdaLogger>();
        logger.When(l => l.LogInformation(Arg.Any<string>())).Do(call => _logged.Add(call.Arg<string>()));
        _context.Logger.Returns(logger);
    }

    private ReminderFunction Function() =>
        new(name => Environment.GetValueOrDefault(name), _http, () => _parameters, () => _ses);

    [Fact]
    public async Task It_reads_its_secret_and_emails_the_owner_through_ses()
    {
        _standIn.Items = [$$"""
            {"id":"{{Guid.NewGuid()}}","title":"SRE","company":"Initech","status":"Applied",
             "statusEnteredAt":"{{DateTimeOffset.UtcNow.AddDays(-10):O}}","followUpDue":true}
            """];

        var outcome = await Function().HandleAsync(JsonDocument.Parse("{}").RootElement, _context);

        outcome.ShouldBe(new ReminderOutcome(0, 1, Sent: true));
        await _parameters.Received(1).GetParameterAsync(
            Arg.Is<GetParameterRequest>(r => r.Name == "/job-funnel/reminders/client-secret" && r.WithDecryption == true),
            Arg.Any<CancellationToken>());
        await _ses.Received(1).SendEmailAsync(
            Arg.Is<SendEmailRequest>(r =>
                r.FromEmailAddress == "funnel@example.com"
                && r.Destination.ToAddresses.Single() == "owner@example.com"
                && r.Content.Simple.Subject.Data == "Job Funnel: 1 follow-up due"
                && r.Content.Simple.Body.Text.Data.Contains("Initech: SRE", StringComparison.Ordinal)),
            Arg.Any<CancellationToken>());
        _logged.ShouldHaveSingleItem().ShouldContain("1 due, email sent: True");
        // Funnel's requests continue the run's own trace.
        _standIn.Requests.Skip(1).ShouldAllBe(r => r.TraceParent != null);
    }

    [Fact]
    public async Task Nothing_due_sends_no_email()
    {
        var outcome = await Function().HandleAsync(JsonDocument.Parse("{}").RootElement, _context);

        outcome.Sent.ShouldBeFalse();
        await _ses.DidNotReceive().SendEmailAsync(Arg.Any<SendEmailRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void Lambda_can_create_it_with_no_arguments() =>
        new ReminderFunction().ShouldNotBeNull();

    public void Dispose()
    {
        _http.Dispose();
        _standIn.Dispose();
        _parameters.Dispose();
        _ses.Dispose();
    }
}
