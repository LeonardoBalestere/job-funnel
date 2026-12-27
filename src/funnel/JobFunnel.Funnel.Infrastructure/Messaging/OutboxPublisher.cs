using System.Diagnostics;
using System.Text;
using Dapper;
using JobFunnel.Funnel.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;

namespace JobFunnel.Funnel.Infrastructure.Messaging;

/// <summary>
/// Publishes the outbox's events to the broker's domain events exchange, oldest first, each with
/// a publisher confirm, and marks each published once the broker has confirmed it. A row is never
/// deleted (ADR 0007).
/// </summary>
/// <remarks>
/// Delivery is at least once: an event confirmed by the broker whose mark is lost, because the
/// process stops between the two, is published again, and consumers deduplicate by its id. Rows are
/// locked while they are published, and skipped by another publisher, so the two pods of a rollout
/// do not publish the same rows at the same time. While the broker is down, events wait in the
/// outbox and the publisher retries with a growing delay.
/// </remarks>
internal sealed partial class OutboxPublisher(
    FunnelConnectionString connectionString,
    IOptions<RabbitMqOptions> options,
    TimeProvider time,
    ILogger<OutboxPublisher> logger) : BackgroundService
{
    private const int BatchSize = 50;
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(30);

    private readonly RabbitMqOptions _options = options.Value;
    private IConnection? _connection;
    private IChannel? _channel;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var retryDelay = TimeSpan.FromSeconds(1);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var channel = await ConnectAsync(stoppingToken);
                var published = await PublishBatchAsync(channel, stoppingToken);
                retryDelay = TimeSpan.FromSeconds(1);
                if (published < BatchSize)
                {
                    await Task.Delay(_options.PollInterval, time, stoppingToken);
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
                    await Task.Delay(retryDelay, time, stoppingToken);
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
            ClientProvidedName = "funnel-outbox-publisher",
        };
        _connection = await factory.CreateConnectionAsync(cancellationToken);
        // With tracking, each publish returns once the broker has confirmed it, and throws when it
        // refuses it.
        _channel = await _connection.CreateChannelAsync(
            new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true),
            cancellationToken);
        await _channel.ExchangeDeclareAsync(EventMessages.Exchange, ExchangeType.Topic, durable: true, autoDelete: false, cancellationToken: cancellationToken);
        LogConnected(logger, _options.Host, _options.Port);
        return _channel;
    }

    private async Task<int> PublishBatchAsync(IChannel channel, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(connectionString.Value);
        await connection.OpenAsync(cancellationToken);
        await OutboxPublisherSession.BindAsync(connection, cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken);

        var pending = (await connection.QueryAsync<PendingEvent>(new CommandDefinition(
            $"""
            SELECT TOP (@BatchSize) Id, TenantId, Type, Payload, OccurredAt, TraceParent, TraceState
              FROM funnel.Outbox WITH (UPDLOCK, READPAST, ROWLOCK)
             WHERE PublishedAt IS NULL
             ORDER BY Id
            """,
            new { BatchSize },
            transaction,
            cancellationToken: cancellationToken))).ToList();

        foreach (var pendingEvent in pending)
        {
            await PublishAsync(channel, pendingEvent, cancellationToken);
            await connection.ExecuteAsync(new CommandDefinition(
                "UPDATE funnel.Outbox SET PublishedAt = @PublishedAt WHERE Id = @Id",
                new { PublishedAt = time.GetUtcNow(), pendingEvent.Id },
                transaction,
                cancellationToken: cancellationToken));
        }

        await transaction.CommitAsync(cancellationToken);
        return pending.Count;
    }

    private static async Task PublishAsync(IChannel channel, PendingEvent pendingEvent, CancellationToken cancellationToken)
    {
        // The publication continues the trace of the request that wrote the event.
        ActivityContext.TryParse(pendingEvent.TraceParent, pendingEvent.TraceState, isRemote: true, out var parent);
        using var activity = FunnelMessaging.ActivitySource.StartActivity($"publish {EventMessages.Exchange}", ActivityKind.Producer, parent);
        var routingKey = EventMessages.RoutingKeyFor(pendingEvent.Type);
        activity?.SetTag("messaging.system", "rabbitmq");
        activity?.SetTag("messaging.operation.type", "send");
        activity?.SetTag("messaging.destination.name", EventMessages.Exchange);
        activity?.SetTag("messaging.rabbitmq.destination.routing_key", routingKey);
        activity?.SetTag("messaging.message.id", pendingEvent.Id.ToString());

        var headers = new Dictionary<string, object?> { [FunnelMessaging.TenantHeader] = pendingEvent.TenantId.ToString() };
        var traceParent = activity?.Id ?? pendingEvent.TraceParent;
        if (traceParent is not null)
        {
            headers[FunnelMessaging.TraceParentHeader] = traceParent;
            var traceState = activity is null ? pendingEvent.TraceState : activity.TraceStateString;
            if (!string.IsNullOrEmpty(traceState))
            {
                headers[FunnelMessaging.TraceStateHeader] = traceState;
            }
        }

        var properties = new BasicProperties
        {
            MessageId = pendingEvent.Id.ToString(),
            Type = pendingEvent.Type,
            ContentType = "application/json",
            ContentEncoding = "utf-8",
            DeliveryMode = DeliveryModes.Persistent,
            Timestamp = new AmqpTimestamp(pendingEvent.OccurredAt.ToUnixTimeSeconds()),
            AppId = "funnel",
            Headers = headers,
        };
        await channel.BasicPublishAsync(
            EventMessages.Exchange,
            routingKey,
            mandatory: false,
            properties,
            Encoding.UTF8.GetBytes(pendingEvent.Payload),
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

    private sealed record PendingEvent(Guid Id, Guid TenantId, string Type, string Payload, DateTimeOffset OccurredAt, string? TraceParent, string? TraceState);
}
