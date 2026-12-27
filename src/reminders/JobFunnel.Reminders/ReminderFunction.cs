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
/// The Lambda handler, <c>JobFunnel.Reminders::JobFunnel.Reminders.ReminderFunction::HandleAsync</c>, which
/// EventBridge Scheduler invokes on the owner's schedule. Its input is ignored.
/// </summary>
public sealed class ReminderFunction
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private static readonly Lazy<AmazonSimpleSystemsManagementClient> Parameters = new(() => new AmazonSimpleSystemsManagementClient());
    private static readonly Lazy<AmazonSimpleEmailServiceV2Client> Email = new(() => new AmazonSimpleEmailServiceV2Client());

#pragma warning disable CA1822 // The Lambda runtime creates the class and calls the method on it.
    public async Task<ReminderOutcome> HandleAsync(JsonElement input, ILambdaContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var configuration = ReminderConfiguration.FromEnvironment(Environment.GetEnvironmentVariable);
        using var cancellation = new CancellationTokenSource(context.RemainingTime - TimeSpan.FromSeconds(2));

        // The run's own trace, which Funnel's requests continue.
        using var activity = new Activity("reminders run").SetIdFormat(ActivityIdFormat.W3C).Start();
        var run = new ReminderRun(Http, configuration, ReadSecretAsync(configuration), new SesMail(Email.Value), TimeProvider.System);
        var outcome = await run.RunAsync(cancellation.Token);
        context.Logger.LogInformation(
            $"Reminders run {activity.TraceId}: {outcome.Discarded} discarded for no response, {outcome.Due} due, email sent: {outcome.Sent}");
        return outcome;
    }
#pragma warning restore CA1822

    private static Func<CancellationToken, Task<string>> ReadSecretAsync(ReminderConfiguration configuration) =>
        async cancellationToken => (await Parameters.Value.GetParameterAsync(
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
