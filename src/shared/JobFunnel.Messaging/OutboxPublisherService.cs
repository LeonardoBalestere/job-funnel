using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;

namespace JobFunnel.Messaging;

/// <summary>
/// Publishes a service's outbox to the domain events exchange, oldest first, each event with a
/// publisher confirm, and has the service mark each one published once the broker has confirmed
/// it. Nothing is deleted (ADR 0007).
/// </summary>
/// <remarks>
/// Delivery is at least once: an event confirmed by the broker whose mark is lost, because the
/// process stops between the two, is published again, and consumers deduplicate by its id. While
/// the broker or the database is down, events wait in the outbox and the publisher retries with a
/// growing delay.
/// </remarks>
public abstract partial class OutboxPublisherService(IOptions<RabbitMqOptions> options, TimeProvider time, ILogger logger) : BackgroundService
{
    /// <summary>
    /// The most events one batch reads from the outbox.
    /// </summary>
    protected const int BatchSize = 50;

    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(30);

    private readonly RabbitMqOptions _options = (options ?? throw new ArgumentNullException(nameof(options))).Value;
    private IConnection? _connection;
    private IChannel? _channel;

    /// <summary>
    /// The service's name: the messages' app id, and the connection's name on the broker.
    /// </summary>
    protected abstract string ServiceName { get; }

    /// <summary>
    /// The source of the publications' spans, which the service's telemetry listens to.
    /// </summary>
    protected abstract ActivitySource ActivitySource { get; }

    protected TimeProvider Time { get; } = time;

    /// <summary>
    /// The routing key of an event of <paramref name="type"/>.
    /// </summary>
    protected abstract string RoutingKeyFor(string type);

    /// <summary>
    /// Reads at most <see cref="BatchSize"/> unpublished events, oldest first, hands each to
    /// <paramref name="publish"/>, which returns once the broker has confirmed it, and marks it
    /// published; the number of events read.
    /// </summary>
    protected abstract Task<int> PublishBatchAsync(Func<OutboxEvent, CancellationToken, Task> publish, CancellationToken cancellationToken);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var retryDelay = TimeSpan.FromSeconds(1);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var channel = await ConnectAsync(stoppingToken);
                var published = await PublishBatchAsync((pending, token) => PublishAsync(channel, pending, token), stoppingToken);
                retryDelay = TimeSpan.FromSeconds(1);
                if (published < BatchSize)
                {
                    await Task.Delay(_options.PollInterval, Time, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
#pragma warning disable CA1031 // Any failure, of the broker or of the database, is retried.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                LogPublishFailed(logger, exception, retryDelay);
                await DisconnectAsync();
                try
                {
                    await Task.Delay(retryDelay, Time, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                retryDelay = TimeSpan.FromTicks(Math.Min(retryDelay.Ticks * 2, MaxRetryDelay.Ticks));
            }
        }

        await DisconnectAsync();
    }

    private async Task<IChannel> ConnectAsync(CancellationToken cancellationToken)
    {
        if (_channel is { IsOpen: true })
        {
            return _channel;
        }

        await DisconnectAsync();
        var factory = new ConnectionFactory
        {
            HostName = _options.Host,
            Port = _options.Port,
            VirtualHost = _options.VirtualHost,
            UserName = _options.UserName,
            Password = _options.Password,
            ClientProvidedName = $"{ServiceName}-outbox-publisher",
        };
        _connection = await factory.CreateConnectionAsync(cancellationToken);
        // With tracking, each publish returns once the broker has confirmed it, and throws when it
        // refuses it.
        _channel = await _connection.CreateChannelAsync(
            new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true),
            cancellationToken);
        await _channel.ExchangeDeclareAsync(MessageNames.Exchange, ExchangeType.Topic, durable: true, autoDelete: false, cancellationToken: cancellationToken);
        LogConnected(logger, _options.Host, _options.Port);
        return _channel;
    }

    private async Task PublishAsync(IChannel channel, OutboxEvent pending, CancellationToken cancellationToken)
    {
        // The publication continues the trace of the request that wrote the event.
        ActivityContext.TryParse(pending.TraceParent, pending.TraceState, isRemote: true, out var parent);
        using var activity = ActivitySource.StartActivity($"publish {MessageNames.Exchange}", ActivityKind.Producer, parent);
        var routingKey = RoutingKeyFor(pending.Type);
        activity?.SetTag("messaging.system", "rabbitmq");
        activity?.SetTag("messaging.operation.type", "send");
        activity?.SetTag("messaging.destination.name", MessageNames.Exchange);
        activity?.SetTag("messaging.rabbitmq.destination.routing_key", routingKey);
        activity?.SetTag("messaging.message.id", pending.Id.ToString());

        var headers = new Dictionary<string, object?> { [MessageNames.TenantHeader] = pending.TenantId.ToString() };
        var traceParent = activity?.Id ?? pending.TraceParent;
        if (traceParent is not null)
        {
            headers[MessageNames.TraceParentHeader] = traceParent;
            var traceState = activity is null ? pending.TraceState : activity.TraceStateString;
            if (!string.IsNullOrEmpty(traceState))
            {
                headers[MessageNames.TraceStateHeader] = traceState;
            }
        }

        var properties = new BasicProperties
        {
            MessageId = pending.Id.ToString(),
            Type = pending.Type,
            ContentType = "application/json",
            ContentEncoding = "utf-8",
            DeliveryMode = DeliveryModes.Persistent,
            Timestamp = new AmqpTimestamp(pending.OccurredAt.ToUnixTimeSeconds()),
            AppId = ServiceName,
            Headers = headers,
        };
        await channel.BasicPublishAsync(
            MessageNames.Exchange,
            routingKey,
            mandatory: false,
            properties,
            Encoding.UTF8.GetBytes(pending.Payload),
            cancellationToken);
    }

    private async Task DisconnectAsync()
    {
        try
        {
            if (_channel is not null)
            {
                await _channel.DisposeAsync();
            }

            if (_connection is not null)
            {
                await _connection.DisposeAsync();
            }
        }
#pragma warning disable CA1031 // A connection that is already broken may fail to close.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            LogDisconnectFailed(logger, exception);
        }
        finally
        {
            _channel = null;
            _connection = null;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Connected to RabbitMQ at {Host}:{Port}")]
    private static partial void LogConnected(ILogger logger, string host, int port);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not publish the outbox; retrying in {RetryDelay}")]
    private static partial void LogPublishFailed(ILogger logger, Exception exception, TimeSpan retryDelay);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Closing the broken RabbitMQ connection failed")]
    private static partial void LogDisconnectFailed(ILogger logger, Exception exception);
}
