using System.Diagnostics;
using System.Text.Json;
using Amazon.Lambda.Core;
using Amazon.Lambda.Serialization.SystemTextJson;
using Amazon.SimpleEmailV2;
using Amazon.SimpleEmailV2.Model;
using Amazon.SimpleSystemsManagement;
using Amazon.SimpleSystemsManagement.Model;

[assembly: LambdaSerializer(typeof(DefaultLambdaJsonSerializer))]

namespace JobFunnel.Reminders;

/// <summary>
/// The Lambda handler, <c>JobFunnel.Reminders::JobFunnel.Reminders.ReminderFunction::HandleAsync</c>,
/// which EventBridge Scheduler invokes on the owner's schedule. Its input is ignored.
/// </summary>
public sealed class ReminderFunction
{
    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromSeconds(30) };

    private readonly Func<string, string?> _environment;
    private readonly HttpClient _http;
    private readonly Lazy<IAmazonSimpleSystemsManagement> _parameters;
    private readonly Lazy<IAmazonSimpleEmailServiceV2> _email;

    /// <summary>
    /// The one the Lambda runtime creates, once per execution environment.
    /// </summary>
    public ReminderFunction()
        : this(Environment.GetEnvironmentVariable, SharedHttp, () => new AmazonSimpleSystemsManagementClient(), () => new AmazonSimpleEmailServiceV2Client())
    {
    }

    internal ReminderFunction(
        Func<string, string?> environment,
        HttpClient http,
        Func<IAmazonSimpleSystemsManagement> parameters,
        Func<IAmazonSimpleEmailServiceV2> email)
    {
        _environment = environment;
        _http = http;
        _parameters = new Lazy<IAmazonSimpleSystemsManagement>(parameters);
        _email = new Lazy<IAmazonSimpleEmailServiceV2>(email);
    }

    public async Task<ReminderOutcome> HandleAsync(JsonElement input, ILambdaContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var configuration = ReminderConfiguration.FromEnvironment(_environment);
        using var cancellation = new CancellationTokenSource(context.RemainingTime - TimeSpan.FromSeconds(2));

        // The run's own trace, which Funnel's requests continue.
        using var activity = new Activity("reminders run").SetIdFormat(ActivityIdFormat.W3C).Start();
        var run = new ReminderRun(_http, configuration, ReadSecretAsync(configuration), new SesMail(_email.Value), TimeProvider.System);
        var outcome = await run.RunAsync(cancellation.Token);
        context.Logger.LogInformation(
            $"Reminders run {activity.TraceId}: {outcome.Discarded} discarded for no response, {outcome.Due} due, email sent: {outcome.Sent}");
        return outcome;
    }

    private Func<CancellationToken, Task<string>> ReadSecretAsync(ReminderConfiguration configuration) =>
        async cancellationToken => (await _parameters.Value.GetParameterAsync(
            new GetParameterRequest { Name = configuration.ClientSecretParameter, WithDecryption = true },
            cancellationToken)).Parameter.Value;

    private sealed class SesMail(IAmazonSimpleEmailServiceV2 ses) : IReminderMail
    {
        public Task SendAsync(string from, string to, ReminderEmail email, CancellationToken cancellationToken) =>
            ses.SendEmailAsync(
                new SendEmailRequest
                {
                    FromEmailAddress = from,
                    Destination = new Destination { ToAddresses = [to] },
                    Content = new EmailContent
                    {
                        Simple = new Message
                        {
                            Subject = new Content { Data = email.Subject, Charset = "UTF-8" },
                            Body = new Body { Text = new Content { Data = email.Text, Charset = "UTF-8" } },
                        },
                    },
                },
                cancellationToken);
    }
}
