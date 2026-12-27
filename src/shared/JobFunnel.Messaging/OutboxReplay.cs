using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace JobFunnel.Messaging;

/// <summary>
/// Re-publishes a producer's whole outbox, its permanent event log (ADR 0007), in order, to one
/// consumer's replay queue through the default exchange, so no live queue sees it. Each event goes
/// with a publisher confirm and is refused if the queue does not exist; the consumer applies it as
/// it would the live one, so replaying twice changes nothing.
/// </summary>
public sealed partial class OutboxReplay(IOptions<RabbitMqOptions> options, ILogger<OutboxReplay> logger)
{
    /// <summary>
    /// Dashboard's replay queue, which it consumes as its live one (docs/architecture.md).
    /// </summary>
    public const string DashboardQueue = "dashboard.replay";

    private readonly RabbitMqOptions _options = (options ?? throw new ArgumentNullException(nameof(options))).Value;

    /// <summary>
    /// The number of events replayed.
    /// </summary>
    public async Task<int> ReplayAsync(string serviceName, string queue, IAsyncEnumerable<OutboxEvent> events, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(events);
        var factory = new ConnectionFactory
        {
            HostName = _options.Host,
            Port = _options.Port,
            VirtualHost = _options.VirtualHost,
            UserName = _options.UserName,
            Password = _options.Password,
            ClientProvidedName = $"{serviceName}-outbox-replay",
        };
        await using var connection = await factory.CreateConnectionAsync(cancellationToken);
        await using var channel = await connection.CreateChannelAsync(
            new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true),
            cancellationToken);
        try
        {
            await channel.QueueDeclarePassiveAsync(queue, cancellationToken);
        }
        catch (OperationInterruptedException exception)
        {
            throw new InvalidOperationException($"The queue {queue} does not exist: its consumer declares it when it starts.", exception);
        }

        var replayed = 0;
        await foreach (var pending in events.WithCancellation(cancellationToken))
        {
            await channel.BasicPublishAsync("", queue, mandatory: true, OutboxMessages.PropertiesOf(pending, serviceName, activity: null), OutboxMessages.BodyOf(pending), cancellationToken);
            if (++replayed % 500 == 0)
            {
                LogProgress(logger, replayed, queue);
            }
        }

        LogReplayed(logger, replayed, queue);
        return replayed;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Replayed {Count} events to {Queue} so far")]
    private static partial void LogProgress(ILogger logger, int count, string queue);

    [LoggerMessage(Level = LogLevel.Information, Message = "Replayed {Count} events to {Queue}")]
    private static partial void LogReplayed(ILogger logger, int count, string queue);
}
