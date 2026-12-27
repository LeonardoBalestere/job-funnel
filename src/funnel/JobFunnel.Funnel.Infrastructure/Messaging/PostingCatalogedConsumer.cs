using System.Diagnostics;
using System.Text;
using System.Text.Json;
using JobFunnel.Funnel.Domain;
using JobFunnel.Messaging;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace JobFunnel.Funnel.Infrastructure.Messaging;

/// <summary>
/// Consumes Catalog's <c>PostingCataloged</c> and <c>PostingRecataloged</c> from Funnel's own durable queue, one event at a time
/// with manual acknowledgement, and puts each posting into its tenant's funnel
/// (<see cref="PostingCatalogedProcessor"/>). Funnel rule 1: this is how an Opportunity is created.
/// </summary>
/// <remarks>
/// An event is acknowledged only once its effect is committed, so a crash redelivers it, and the
/// processed-event record makes the redelivery harmless. An event that can never be processed,
/// unreadable or breaking a domain rule, goes to the dead-letter queue rather than blocking the
/// queue; any other failure, such as SQL Server restarting, puts it back after a pause. The client
/// recovers a lost connection and its consumer by itself; only the first connection is retried
/// here.
/// </remarks>
internal sealed partial class PostingCatalogedConsumer(
    PostingCatalogedProcessor processor,
    IOptions<RabbitMqOptions> options,
    TimeProvider time,
    ILogger<PostingCatalogedConsumer> logger) : BackgroundService
{
    public const string Queue = "funnel.posting-cataloged";
    public const string DeadLetterQueue = "funnel.posting-cataloged.dead";
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan RedeliveryPause = TimeSpan.FromSeconds(5);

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
                await StartConsumingAsync(stoppingToken);
                await Task.Delay(Timeout.Infinite, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
#pragma warning disable CA1031 // The broker may be down at start; it is retried.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                LogConnectFailed(logger, exception, retryDelay);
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

    private async Task StartConsumingAsync(CancellationToken cancellationToken)
    {
        var factory = new ConnectionFactory
        {
            HostName = _options.Host,
            Port = _options.Port,
            VirtualHost = _options.VirtualHost,
            UserName = _options.UserName,
            Password = _options.Password,
            ClientProvidedName = "funnel-posting-cataloged-consumer",
        };
        _connection = await factory.CreateConnectionAsync(cancellationToken);
        _channel = await _connection.CreateChannelAsync(cancellationToken: cancellationToken);
        var channel = _channel;

        await channel.ExchangeDeclareAsync(EventMessages.Exchange, ExchangeType.Topic, durable: true, autoDelete: false, cancellationToken: cancellationToken);
        await channel.QueueDeclareAsync(DeadLetterQueue, durable: true, exclusive: false, autoDelete: false, cancellationToken: cancellationToken);
        await channel.QueueDeclareAsync(Queue, durable: true, exclusive: false, autoDelete: false,
            arguments: new Dictionary<string, object?>
            {
                // Rejected events go, through the default exchange, to the dead-letter queue.
                ["x-dead-letter-exchange"] = "",
                ["x-dead-letter-routing-key"] = DeadLetterQueue,
            },
            cancellationToken: cancellationToken);
        await channel.QueueBindAsync(Queue, EventMessages.Exchange, PostingCatalogedEvent.RoutingKey, cancellationToken: cancellationToken);
        // The same queue takes PostingRecataloged, so a merge is never applied before the
        // PostingCataloged events published before it.
        await channel.QueueBindAsync(Queue, EventMessages.Exchange, PostingCatalogedEvent.RecatalogedRoutingKey, cancellationToken: cancellationToken);
        await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: 1, global: false, cancellationToken);

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += (_, delivery) => HandleAsync(channel, delivery, cancellationToken);
        await channel.BasicConsumeAsync(Queue, autoAck: false, consumer, cancellationToken);
        LogConsuming(logger, Queue, _options.Host, _options.Port);
    }

    private async Task HandleAsync(IChannel channel, BasicDeliverEventArgs delivery, CancellationToken cancellationToken)
    {
        // The processing continues the trace of the publication, and so of the request that
        // registered the posting in Catalog.
        ActivityContext.TryParse(Header(delivery, FunnelMessaging.TraceParentHeader), Header(delivery, FunnelMessaging.TraceStateHeader), isRemote: true, out var parent);
        using var activity = FunnelMessaging.ActivitySource.StartActivity($"process {Queue}", ActivityKind.Consumer, parent);
        activity?.SetTag("messaging.system", "rabbitmq");
        activity?.SetTag("messaging.operation.type", "process");
        activity?.SetTag("messaging.destination.name", Queue);
        activity?.SetTag("messaging.message.id", delivery.BasicProperties.MessageId);

        PostingCatalogedEvent? cataloged;
        try
        {
            cataloged = JsonSerializer.Deserialize<PostingCatalogedEvent>(delivery.Body.Span, EventMessages.JsonOptions);
        }
        catch (JsonException exception)
        {
            LogUnreadable(logger, exception, delivery.BasicProperties.MessageId);
            await channel.BasicRejectAsync(delivery.DeliveryTag, requeue: false, cancellationToken);
            return;
        }

        if (cataloged is null || cataloged.Id == Guid.Empty || cataloged.TenantId == Guid.Empty || string.IsNullOrWhiteSpace(cataloged.PostingId))
        {
            LogUnreadable(logger, null, delivery.BasicProperties.MessageId);
            await channel.BasicRejectAsync(delivery.DeliveryTag, requeue: false, cancellationToken);
            return;
        }

        try
        {
            var recataloged = delivery.RoutingKey == PostingCatalogedEvent.RecatalogedRoutingKey;
            var outcome = await processor.ProcessAsync(cataloged, recataloged, cancellationToken);
            activity?.SetTag("job_funnel.outcome", outcome.ToString());
            LogProcessed(logger, cataloged.Id, cataloged.PostingId, outcome);
            await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, cancellationToken);
        }
        catch (DomainRuleException exception)
        {
            LogRefused(logger, exception, cataloged.Id, cataloged.PostingId);
            await channel.BasicRejectAsync(delivery.DeliveryTag, requeue: false, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Not acknowledged: the broker redelivers it to the next consumer.
        }
#pragma warning disable CA1031 // Anything else is taken as transient: the event is tried again.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            activity?.SetStatus(ActivityStatusCode.Error, exception.Message);
            LogRetrying(logger, exception, cataloged.Id, RedeliveryPause);
            await Task.Delay(RedeliveryPause, time, CancellationToken.None);
            await channel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue: true, CancellationToken.None);
        }
    }

    private static string? Header(BasicDeliverEventArgs delivery, string name) =>
        delivery.BasicProperties.Headers?.TryGetValue(name, out var value) == true && value is byte[] bytes
            ? Encoding.UTF8.GetString(bytes)
            : null;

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
#pragma warning disable CA1031 // A broken connection may fail to close; it is dropped anyway.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            LogDisconnectFailed(logger, exception);
        }

        _channel = null;
        _connection = null;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Consuming {Queue} at {Host}:{Port}")]
    private static partial void LogConsuming(ILogger logger, string queue, string host, int port);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not start consuming; retrying in {RetryDelay}")]
    private static partial void LogConnectFailed(ILogger logger, Exception exception, TimeSpan retryDelay);

    [LoggerMessage(Level = LogLevel.Information, Message = "Processed event {EventId} for posting {PostingId}: {Outcome}")]
    private static partial void LogProcessed(ILogger logger, Guid eventId, string postingId, PostingCatalogedOutcome outcome);

    [LoggerMessage(Level = LogLevel.Error, Message = "Message {MessageId} is not a readable PostingCataloged; dead-lettered")]
    private static partial void LogUnreadable(ILogger logger, Exception? exception, string? messageId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Event {EventId} for posting {PostingId} breaks a domain rule; dead-lettered")]
    private static partial void LogRefused(ILogger logger, Exception exception, Guid eventId, string postingId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Event {EventId} failed; redelivering it after {Pause}")]
    private static partial void LogRetrying(ILogger logger, Exception exception, Guid eventId, TimeSpan pause);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Closing the RabbitMQ connection failed")]
    private static partial void LogDisconnectFailed(ILogger logger, Exception exception);
}
