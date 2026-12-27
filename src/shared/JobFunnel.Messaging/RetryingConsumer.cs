using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace JobFunnel.Messaging;

/// <summary>
/// Consumes a service's own durable queue, one message at a time with manual acknowledgement, and
/// retries a message that fails with increasing delay through delay queues; after the last retry,
/// or at once for an <see cref="UndeliverableMessageException"/>, the message goes to the queue's
/// dead-letter queue (docs/architecture.md, Messaging). The number of dead letters is reported as
/// the gauge <c>job_funnel_dead_letter_messages</c>, on which the owner is alerted.
/// </summary>
/// <remarks>
/// <para>
/// For a queue <c>q</c>: <c>q.retry.1</c>, <c>q.retry.2</c>, … hold a failed message for their
/// delay, then dead-letter it back to <c>q</c> through the default exchange; <c>q.dead</c> keeps
/// what will not be retried. One queue per delay, so a short delay never waits behind a long one.
/// </para>
/// <para>
/// A message is acknowledged only once its effect is committed, or once its retry is confirmed by
/// the broker, so a crash redelivers it; services make processing a message twice harmless. When
/// even the retry cannot be published, the message is put back after a pause. The client recovers a
/// lost connection and its consumer by itself; only the first connection is retried here.
/// </para>
/// </remarks>
public abstract partial class RetryingConsumer(IOptions<RabbitMqOptions> options, TimeProvider time, ILogger logger) : BackgroundService
{
    /// <summary>
    /// The header with how many times a message failed before.
    /// </summary>
    public const string AttemptsHeader = "job-funnel-attempts";

    /// <summary>
    /// The meter of the dead-letter gauge, which telemetry listens to.
    /// </summary>
    public const string MeterName = "JobFunnel.Messaging";

    public const string DeadLetterGauge = "job_funnel_dead_letter_messages";

    private static readonly Meter Meter = new(MeterName);
    private static readonly TimeSpan MaxConnectDelay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan RedeliveryPause = TimeSpan.FromSeconds(5);

    private readonly RabbitMqOptions _options = (options ?? throw new ArgumentNullException(nameof(options))).Value;
    private IConnection? _connection;
    private IChannel? _channel;
    private IChannel? _retries;
    private IChannel? _counting;
    private ObservableGauge<long>? _deadLetterGauge;
    private long _deadLetters = -1;
    private string? _deadLetterQueue;

    /// <summary>
    /// The service's queue, <c>&lt;service&gt;.&lt;event&gt;</c>.
    /// </summary>
    protected abstract string Queue { get; }

    /// <summary>
    /// The routing keys the queue is bound to on the domain events exchange.
    /// </summary>
    protected abstract IReadOnlyList<string> RoutingKeys { get; }

    /// <summary>
    /// The source of the processing spans, which the service's telemetry listens to.
    /// </summary>
    protected abstract ActivitySource ActivitySource { get; }

    /// <summary>
    /// How long a failed message waits before each retry: by default 5 seconds, 30 seconds and 5
    /// minutes, so a dependency restarting is ridden out and a lasting fault is dead-lettered within
    /// minutes. From <see cref="RabbitMqOptions.RetryDelays"/> when configured.
    /// </summary>
    protected IReadOnlyList<TimeSpan> RetryDelays =>
        _options.RetryDelays is { Count: > 0 } configured ? configured : [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(5)];

    private string DeadLetterQueue => _deadLetterQueue ??= DeadLetterQueueOf(Queue);

    public static string DeadLetterQueueOf(string queue) => $"{queue}.dead";

    public static string RetryQueueOf(string queue, int retry) => $"{queue}.retry.{retry}";

    /// <summary>
    /// Processes <paramref name="message"/>; returns once its effect is committed.
    /// </summary>
    /// <exception cref="UndeliverableMessageException">The message can never be processed.</exception>
    protected abstract Task HandleAsync(ReceivedMessage message, CancellationToken cancellationToken);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _deadLetterGauge ??= Meter.CreateObservableGauge(
            DeadLetterGauge,
            () => Interlocked.Read(ref _deadLetters) is var count and >= 0
                ? [new Measurement<long>(count, new KeyValuePair<string, object?>("queue", DeadLetterQueueOf(Queue)))]
                : Array.Empty<Measurement<long>>(),
            description: "Messages in a consuming service's dead-letter queue");

        var retryDelay = TimeSpan.FromSeconds(1);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await StartConsumingAsync(stoppingToken);
                await CountDeadLettersAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
#pragma warning disable CA1031 // The broker may be down at start; it is retried.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                LogConnectFailed(logger, exception, Queue, retryDelay);
                await DisconnectAsync();
                try
                {
                    await Task.Delay(retryDelay, time, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                retryDelay = TimeSpan.FromTicks(Math.Min(retryDelay.Ticks * 2, MaxConnectDelay.Ticks));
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
            ClientProvidedName = $"{Queue}-consumer",
        };
        _connection = await factory.CreateConnectionAsync(cancellationToken);
        _channel = await _connection.CreateChannelAsync(cancellationToken: cancellationToken);
        // Retries are published with confirms, so a message is acknowledged only once its retry is safe.
        _retries = await _connection.CreateChannelAsync(
            new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true),
            cancellationToken);
        // Its own channel: a failed count closes the channel it was made on.
        _counting = await _connection.CreateChannelAsync(cancellationToken: cancellationToken);
        var channel = _channel;

        await channel.ExchangeDeclareAsync(MessageNames.Exchange, ExchangeType.Topic, durable: true, autoDelete: false, cancellationToken: cancellationToken);
        await channel.QueueDeclareAsync(DeadLetterQueueOf(Queue), durable: true, exclusive: false, autoDelete: false, cancellationToken: cancellationToken);
        await channel.QueueDeclareAsync(Queue, durable: true, exclusive: false, autoDelete: false,
            arguments: new Dictionary<string, object?>
            {
                // Rejected messages go, through the default exchange, to the dead-letter queue.
                ["x-dead-letter-exchange"] = "",
                ["x-dead-letter-routing-key"] = DeadLetterQueueOf(Queue),
            },
            cancellationToken: cancellationToken);
        for (var retry = 1; retry <= RetryDelays.Count; retry++)
        {
            await channel.QueueDeclareAsync(RetryQueueOf(Queue, retry), durable: true, exclusive: false, autoDelete: false,
                arguments: new Dictionary<string, object?>
                {
                    // Held for the delay, then sent back to the queue through the default exchange.
                    ["x-message-ttl"] = (long)RetryDelays[retry - 1].TotalMilliseconds,
                    ["x-dead-letter-exchange"] = "",
                    ["x-dead-letter-routing-key"] = Queue,
                },
                cancellationToken: cancellationToken);
        }

        foreach (var routingKey in RoutingKeys)
        {
            await channel.QueueBindAsync(Queue, MessageNames.Exchange, routingKey, cancellationToken: cancellationToken);
        }

        await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: 1, global: false, cancellationToken);
        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += (_, delivery) => DeliverAsync(channel, delivery, cancellationToken);
        await channel.BasicConsumeAsync(Queue, autoAck: false, consumer, cancellationToken);
        LogConsuming(logger, Queue, _options.Host, _options.Port);
    }

    // Counts the dead letters for the gauge until the host stops; the client recovers the channel
    // if the connection drops, and a channel closed by a failed count is opened again.
    private async Task CountDeadLettersAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                if (_counting is not { IsOpen: true })
                {
                    _counting = await _connection!.CreateChannelAsync(cancellationToken: cancellationToken);
                }

                Interlocked.Exchange(ref _deadLetters, await _counting.MessageCountAsync(DeadLetterQueue, cancellationToken));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
#pragma warning disable CA1031 // A count missed while the connection recovers is taken next time.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                LogCountFailed(logger, exception, DeadLetterQueue);
            }

            await Task.Delay(_options.DeadLetterCountInterval, time, cancellationToken);
        }
    }

    private async Task DeliverAsync(IChannel channel, BasicDeliverEventArgs delivery, CancellationToken cancellationToken)
    {
        var message = new ReceivedMessage(delivery.BasicProperties, delivery.Body.ToArray(), PreviousAttempts(delivery.BasicProperties));

        // The processing continues the trace of the publication, and so of the request that
        // wrote the event.
        ActivityContext.TryParse(message.Header(MessageNames.TraceParentHeader), message.Header(MessageNames.TraceStateHeader), isRemote: true, out var parent);
        using var activity = ActivitySource.StartActivity($"process {Queue}", ActivityKind.Consumer, parent);
        activity?.SetTag("messaging.system", "rabbitmq");
        activity?.SetTag("messaging.operation.type", "process");
        activity?.SetTag("messaging.destination.name", Queue);
        activity?.SetTag("messaging.message.id", message.MessageId);
        activity?.SetTag("job_funnel.previous_attempts", message.PreviousAttempts);

        try
        {
            await HandleAsync(message, cancellationToken);
            await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, cancellationToken);
        }
        catch (UndeliverableMessageException exception)
        {
            DeadLettered(activity, exception, exception.Message);
            LogUndeliverable(logger, exception, message.MessageId, DeadLetterQueue);
            await channel.BasicRejectAsync(delivery.DeliveryTag, requeue: false, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Not acknowledged: the broker redelivers it to the next consumer.
        }
#pragma warning disable CA1031 // Anything else may pass: the message is retried.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            activity?.SetStatus(ActivityStatusCode.Error, exception.Message);
            activity?.AddException(exception);
            await RetryAsync(channel, delivery, message, exception, activity);
        }
    }

    // The span of a dead-lettered message says so and why, so its trace shows where the posting stopped.
    private static void DeadLettered(Activity? activity, Exception exception, string reason)
    {
        activity?.SetStatus(ActivityStatusCode.Error, reason);
        activity?.SetTag("job_funnel.dead_lettered", true);
        activity?.SetTag("job_funnel.dead_letter_reason", reason);
        activity?.AddException(exception);
    }

    private async Task RetryAsync(IChannel channel, BasicDeliverEventArgs delivery, ReceivedMessage message, Exception failure, Activity? activity)
    {
        if (message.PreviousAttempts >= RetryDelays.Count)
        {
            DeadLettered(activity, failure, $"Failed {message.PreviousAttempts + 1} times: {failure.Message}");
            LogExhausted(logger, failure, message.MessageId, message.PreviousAttempts + 1, DeadLetterQueue);
            await channel.BasicRejectAsync(delivery.DeliveryTag, requeue: false, CancellationToken.None);
            return;
        }

        var retry = message.PreviousAttempts + 1;
        try
        {
            var properties = new BasicProperties(delivery.BasicProperties)
            {
                Headers = new Dictionary<string, object?>(delivery.BasicProperties.Headers ?? new Dictionary<string, object?>())
                {
                    [AttemptsHeader] = retry,
                },
            };
            // The headers are copied, traceparent with them, so the retry continues the same trace.
            await _retries!.BasicPublishAsync("", RetryQueueOf(Queue, retry), mandatory: true, properties, delivery.Body, CancellationToken.None);
            activity?.SetTag("job_funnel.retry", retry);
            LogRetrying(logger, failure, message.MessageId, retry, RetryDelays[retry - 1]);
            await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, CancellationToken.None);
        }
#pragma warning disable CA1031 // The retry could not be published: the message is put back instead.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            LogRetryFailed(logger, exception, message.MessageId, RedeliveryPause);
            await Task.Delay(RedeliveryPause, time, CancellationToken.None);
            await channel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue: true, CancellationToken.None);
        }
    }

    private static int PreviousAttempts(IReadOnlyBasicProperties properties) =>
        properties.Headers?.TryGetValue(AttemptsHeader, out var value) == true
            ? value switch
            {
                int attempts => attempts,
                long attempts => (int)attempts,
                byte[] text when int.TryParse(System.Text.Encoding.UTF8.GetString(text), out var attempts) => attempts,
                _ => 0,
            }
            : 0;

    private async Task DisconnectAsync()
    {
        try
        {
            foreach (var channel in new[] { _counting, _retries, _channel })
            {
                if (channel is not null)
                {
                    await channel.DisposeAsync();
                }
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

        _counting = null;
        _retries = null;
        _channel = null;
        _connection = null;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Consuming {Queue} at {Host}:{Port}")]
    private static partial void LogConsuming(ILogger logger, string queue, string host, int port);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not start consuming {Queue}; retrying in {RetryDelay}")]
    private static partial void LogConnectFailed(ILogger logger, Exception exception, string queue, TimeSpan retryDelay);

    [LoggerMessage(Level = LogLevel.Error, Message = "Message {MessageId} can never be processed; dead-lettered to {DeadLetterQueue}")]
    private static partial void LogUndeliverable(ILogger logger, Exception exception, string? messageId, string deadLetterQueue);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Message {MessageId} failed; retry {Retry} in {Delay}")]
    private static partial void LogRetrying(ILogger logger, Exception exception, string? messageId, int retry, TimeSpan delay);

    [LoggerMessage(Level = LogLevel.Error, Message = "Message {MessageId} failed {Attempts} times; dead-lettered to {DeadLetterQueue}")]
    private static partial void LogExhausted(ILogger logger, Exception exception, string? messageId, int attempts, string deadLetterQueue);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The retry of message {MessageId} could not be published; redelivering it after {Pause}")]
    private static partial void LogRetryFailed(ILogger logger, Exception exception, string? messageId, TimeSpan pause);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Could not count the messages in {DeadLetterQueue}")]
    private static partial void LogCountFailed(ILogger logger, Exception exception, string deadLetterQueue);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Closing the RabbitMQ connection failed")]
    private static partial void LogDisconnectFailed(ILogger logger, Exception exception);
}
