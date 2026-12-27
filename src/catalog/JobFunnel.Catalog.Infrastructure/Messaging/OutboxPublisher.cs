using System.Diagnostics;
using System.Text;
using JobFunnel.Catalog.Infrastructure.Persistence;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MongoDB.Driver;
using RabbitMQ.Client;

namespace JobFunnel.Catalog.Infrastructure.Messaging;

/// <summary>
/// Publishes the outbox's events to the domain events exchange, oldest first, each with a
/// publisher confirm, and marks each published once the broker has confirmed it. Nothing is
/// deleted (ADR 0007). Runs in the worker, which has one replica, replaced rather than rolled.
/// </summary>
/// <remarks>
/// Delivery is at least once: an event confirmed by the broker whose mark is lost is published
/// again, and consumers deduplicate by its id. While the broker is down, events wait in the outbox
/// and the publisher retries with a growing delay.
/// </remarks>
internal sealed partial class OutboxPublisher(
    CatalogDatabase database,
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
            ClientProvidedName = "catalog-outbox-publisher",
        };
        _connection = await factory.CreateConnectionAsync(cancellationToken);
        _channel = await _connection.CreateChannelAsync(
            new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true),
            cancellationToken);
        await _channel.ExchangeDeclareAsync(EventMessages.Exchange, ExchangeType.Topic, durable: true, autoDelete: false, cancellationToken: cancellationToken);
        LogConnected(logger, _options.Host, _options.Port);
        return _channel;
    }

    private async Task<int> PublishBatchAsync(IChannel channel, CancellationToken cancellationToken)
    {
        var pending = await database.Outbox
            .Find(m => m.PublishedAt == null)
            .SortBy(m => m.Id)
            .Limit(BatchSize)
            .ToListAsync(cancellationToken);

        foreach (var message in pending)
        {
            await PublishAsync(channel, message, cancellationToken);
            await database.Outbox.UpdateOneAsync(
                m => m.Id == message.Id,
                Builders<OutboxDocument>.Update.Set(m => m.PublishedAt, time.GetUtcNow().UtcDateTime),
                cancellationToken: cancellationToken);
        }

        return pending.Count;
    }

    private static async Task PublishAsync(IChannel channel, OutboxDocument message, CancellationToken cancellationToken)
    {
        // The publication continues the trace of the request that wrote the event.
        ActivityContext.TryParse(message.TraceParent, message.TraceState, isRemote: true, out var parent);
        using var activity = CatalogMessaging.ActivitySource.StartActivity($"publish {EventMessages.Exchange}", ActivityKind.Producer, parent);
        var routingKey = EventMessages.RoutingKeyFor(message.Type);
        activity?.SetTag("messaging.system", "rabbitmq");
        activity?.SetTag("messaging.operation.type", "send");
        activity?.SetTag("messaging.destination.name", EventMessages.Exchange);
        activity?.SetTag("messaging.rabbitmq.destination.routing_key", routingKey);
        activity?.SetTag("messaging.message.id", message.Id.ToString());

        var headers = new Dictionary<string, object?> { [CatalogMessaging.TenantHeader] = message.TenantId.ToString() };
        var traceParent = activity?.Id ?? message.TraceParent;
        if (traceParent is not null)
        {
            headers[CatalogMessaging.TraceParentHeader] = traceParent;
            var traceState = activity is null ? message.TraceState : activity.TraceStateString;
            if (!string.IsNullOrEmpty(traceState))
            {
                headers[CatalogMessaging.TraceStateHeader] = traceState;
            }
        }

        var properties = new BasicProperties
        {
            MessageId = message.Id.ToString(),
            Type = message.Type,
            ContentType = "application/json",
            ContentEncoding = "utf-8",
            DeliveryMode = DeliveryModes.Persistent,
            Timestamp = new AmqpTimestamp(new DateTimeOffset(DateTime.SpecifyKind(message.OccurredAt, DateTimeKind.Utc)).ToUnixTimeSeconds()),
            AppId = "catalog",
            Headers = headers,
        };
        await channel.BasicPublishAsync(EventMessages.Exchange, routingKey, mandatory: false, properties, Encoding.UTF8.GetBytes(message.Payload), cancellationToken);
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
