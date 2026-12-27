using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using JobFunnel.Messaging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Testcontainers.RabbitMq;

namespace JobFunnel.Funnel.ServiceTests;

/// <summary>
/// A consuming service's failed messages are retried with increasing delay through delay queues,
/// then dead-lettered, and its dead letters are counted for the alert (docs/architecture.md,
/// Messaging). The consumer here fails on purpose, as often as each test says.
/// </summary>
[Collection(SharedBroker.Name)]
public sealed class RetryTests(MessagingTests.Broker broker)
{
    private static readonly TimeSpan[] Delays = [TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(900)];

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private sealed class FailingConsumer(string queue, Func<ReceivedMessage, int, Task> handle, IOptions<RabbitMqOptions> options)
        : RetryingConsumer(options, TimeProvider.System, NullLogger.Instance)
    {
        public const string SourceName = "JobFunnel.Funnel.ServiceTests.Retries";
        private static readonly ActivitySource Source = new(SourceName);
        private int _deliveries;

        public ConcurrentQueue<(DateTimeOffset At, int PreviousAttempts)> Deliveries { get; } = new();

        protected override string Queue => queue;

        protected override IReadOnlyList<string> RoutingKeys => [queue];

        protected override ActivitySource ActivitySource => Source;

        protected override Task HandleAsync(ReceivedMessage message, CancellationToken cancellationToken)
        {
            Deliveries.Enqueue((DateTimeOffset.UtcNow, message.PreviousAttempts));
            return handle(message, Interlocked.Increment(ref _deliveries));
        }
    }

    private async Task<FailingConsumer> StartAsync(string queue, Func<ReceivedMessage, int, Task> handle)
    {
        var consumer = new FailingConsumer(queue, handle, Options.Create(new RabbitMqOptions
        {
            Host = "localhost",
            Port = broker.Port,
            UserName = RabbitMqBuilder.DefaultUsername,
            Password = RabbitMqBuilder.DefaultPassword,
            RetryDelays = Delays,
            DeadLetterCountInterval = TimeSpan.FromMilliseconds(100),
        }));
        await consumer.StartAsync(Cancellation);
        await broker.WaitForConsumerAsync(queue);
        return consumer;
    }

    private static string NewQueue() => $"tests.retries-{Guid.NewGuid():N}";

    private static async Task WaitUntilAsync(Func<Task<bool>> condition, TimeSpan? within = null)
    {
        var deadline = DateTimeOffset.UtcNow + (within ?? TimeSpan.FromSeconds(15));
        while (!await condition())
        {
            DateTimeOffset.UtcNow.ShouldBeLessThan(deadline, "the condition never held");
            await Task.Delay(50, Cancellation);
        }
    }

    [Fact]
    public async Task A_message_that_keeps_failing_is_retried_with_increasing_delay_then_dead_lettered()
    {
        var queue = NewQueue();
        using var consumer = await StartAsync(queue, (_, _) => throw new InvalidOperationException("Failing on purpose"));

        await broker.PublishAsync(queue, "{}");

        await WaitUntilAsync(async () => await broker.MessageCountAsync(RetryingConsumer.DeadLetterQueueOf(queue)) == 1);
        var deliveries = consumer.Deliveries.ToArray();
        deliveries.Select(d => d.PreviousAttempts).ShouldBe([0, 1, 2]);
        var firstWait = deliveries[1].At - deliveries[0].At;
        var secondWait = deliveries[2].At - deliveries[1].At;
        firstWait.ShouldBeGreaterThanOrEqualTo(Delays[0] - TimeSpan.FromMilliseconds(50));
        secondWait.ShouldBeGreaterThanOrEqualTo(Delays[1] - TimeSpan.FromMilliseconds(50));
        secondWait.ShouldBeGreaterThan(firstWait);
        (await broker.MessageCountAsync(queue)).ShouldBe(0u);
        await consumer.StopAsync(Cancellation);
    }

    [Fact]
    public async Task A_retried_message_keeps_its_trace_and_its_dead_lettering_says_why()
    {
        var queue = NewQueue();
        var trace = ActivityTraceId.CreateRandom();
        var spans = new ConcurrentQueue<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == FailingConsumer.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                if (activity.TraceId == trace)
                {
                    spans.Enqueue(activity);
                }
            },
        };
        ActivitySource.AddActivityListener(listener);
        using var consumer = await StartAsync(queue, (_, _) => throw new InvalidOperationException("Failing on purpose"));

        await broker.PublishAsync(queue, "{}", new Dictionary<string, object?>
        {
            [MessageNames.TraceParentHeader] = System.Text.Encoding.UTF8.GetBytes($"00-{trace}-{ActivitySpanId.CreateRandom()}-01"),
        });

        await WaitUntilAsync(() => Task.FromResult(spans.Count == 3));
        var attempts = spans.OrderBy(s => s.StartTimeUtc).ToArray();
        attempts.Select(s => s.GetTagItem("job_funnel.retry")).ShouldBe([1, 2, null]);
        attempts.ShouldAllBe(s => s.Status == ActivityStatusCode.Error);
        attempts[^1].GetTagItem("job_funnel.dead_lettered").ShouldBe(true);
        attempts[^1].GetTagItem("job_funnel.dead_letter_reason").ShouldBe("Failed 3 times: Failing on purpose");
        attempts[^1].Events.ShouldContain(e => e.Name == "exception");
        await consumer.StopAsync(Cancellation);
    }

    [Fact]
    public async Task An_undeliverable_messages_span_says_why_it_was_dead_lettered()
    {
        var queue = NewQueue();
        var trace = ActivityTraceId.CreateRandom();
        var spans = new ConcurrentQueue<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == FailingConsumer.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                if (activity.TraceId == trace)
                {
                    spans.Enqueue(activity);
                }
            },
        };
        ActivitySource.AddActivityListener(listener);
        using var consumer = await StartAsync(queue, (_, _) => throw new UndeliverableMessageException("Unreadable on purpose"));

        await broker.PublishAsync(queue, "{}", new Dictionary<string, object?>
        {
            [MessageNames.TraceParentHeader] = System.Text.Encoding.UTF8.GetBytes($"00-{trace}-{ActivitySpanId.CreateRandom()}-01"),
        });

        await WaitUntilAsync(() => Task.FromResult(!spans.IsEmpty));
        var span = spans.Single();
        span.GetTagItem("job_funnel.dead_lettered").ShouldBe(true);
        span.GetTagItem("job_funnel.dead_letter_reason").ShouldBe("Unreadable on purpose");
        await consumer.StopAsync(Cancellation);
    }

    [Fact]
    public async Task A_message_that_fails_then_passes_is_processed_once_and_not_dead_lettered()
    {
        var queue = NewQueue();
        using var consumer = await StartAsync(queue, (_, delivery) =>
            delivery == 1 ? throw new TimeoutException("Failing once on purpose") : Task.CompletedTask);

        await broker.PublishAsync(queue, "{}");

        await WaitUntilAsync(() => Task.FromResult(consumer.Deliveries.Count == 2));
        await Task.Delay(Delays[1] * 2, Cancellation);
        consumer.Deliveries.Count.ShouldBe(2);
        (await broker.MessageCountAsync(RetryingConsumer.DeadLetterQueueOf(queue))).ShouldBe(0u);
        await consumer.StopAsync(Cancellation);
    }

    [Fact]
    public async Task An_undeliverable_message_is_dead_lettered_at_once()
    {
        var queue = NewQueue();
        using var consumer = await StartAsync(queue, (_, _) => throw new UndeliverableMessageException("Unreadable on purpose"));

        await broker.PublishAsync(queue, "{}", new Dictionary<string, object?> { [MessageNames.TenantHeader] = "tenant" });

        await WaitUntilAsync(async () => await broker.MessageCountAsync(RetryingConsumer.DeadLetterQueueOf(queue)) == 1);
        consumer.Deliveries.Count.ShouldBe(1);
        await consumer.StopAsync(Cancellation);
    }

    [Fact]
    public async Task Dead_letters_are_re_driven_to_the_queue_by_a_shovel_as_deploy_README_says()
    {
        var queue = NewQueue();
        var deadLetterQueue = RetryingConsumer.DeadLetterQueueOf(queue);
        var broken = true;
        using var consumer = await StartAsync(queue, (_, _) =>
            Volatile.Read(ref broken) ? throw new UndeliverableMessageException("Failing until fixed") : Task.CompletedTask);
        await broker.PublishAsync(queue, "{}");
        await WaitUntilAsync(async () => await broker.MessageCountAsync(deadLetterQueue) == 1);
        Volatile.Write(ref broken, false);

        // The chart enables the shovel plugin; the test's broker is the bare image.
        (await broker.Container.ExecAsync(["rabbitmq-plugins", "enable", "rabbitmq_shovel"], Cancellation)).ExitCode.ShouldBe(0);
        var shovel = $$"""{"src-uri":"amqp://","src-queue":"{{deadLetterQueue}}","dest-uri":"amqp://","dest-queue":"{{queue}}","src-delete-after":"queue-length"}""";
        var redrive = await broker.Container.ExecAsync(["rabbitmqctl", "set_parameter", "shovel", $"redrive-{queue}", shovel], Cancellation);
        redrive.ExitCode.ShouldBe(0, redrive.Stdout + redrive.Stderr);

        await WaitUntilAsync(() => Task.FromResult(consumer.Deliveries.Count == 2));
        (await broker.MessageCountAsync(deadLetterQueue)).ShouldBe(0u);
        await consumer.StopAsync(Cancellation);
    }

    [Fact]
    public async Task The_dead_letters_are_reported_for_the_alert()
    {
        var queue = NewQueue();
        var deadLetterQueue = RetryingConsumer.DeadLetterQueueOf(queue);
        using var consumer = await StartAsync(queue, (_, _) => throw new UndeliverableMessageException("Unreadable on purpose"));
        await broker.PublishAsync(queue, "{}");
        await broker.PublishAsync(queue, "{}");
        await WaitUntilAsync(async () => await broker.MessageCountAsync(deadLetterQueue) == 2);

        await WaitUntilAsync(() => Task.FromResult(DeadLetters(deadLetterQueue) == 2));
        await consumer.StopAsync(Cancellation);
    }

    [Theory]
    [InlineData("long")]
    [InlineData("text")]
    public async Task The_attempts_a_message_carries_count_whichever_type_its_header_arrives_as(string type)
    {
        var queue = NewQueue();
        using var consumer = await StartAsync(queue, (_, _) => throw new InvalidOperationException("Failing on purpose"));
        object attempts = type == "long" ? (long)Delays.Length : System.Text.Encoding.UTF8.GetBytes($"{Delays.Length}");

        await broker.PublishAsync(queue, "{}", new Dictionary<string, object?> { [RetryingConsumer.AttemptsHeader] = attempts });

        // It has used up its retries already, so its first failure here dead-letters it.
        await WaitUntilAsync(async () => await broker.MessageCountAsync(RetryingConsumer.DeadLetterQueueOf(queue)) == 1);
        consumer.Deliveries.Select(d => d.PreviousAttempts).ShouldBe([Delays.Length]);
        await consumer.StopAsync(Cancellation);
    }

    [Fact]
    public async Task A_consumer_whose_broker_is_down_keeps_trying_and_stops_when_asked()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var closedPort = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        using var consumer = new FailingConsumer(NewQueue(), (_, _) => Task.CompletedTask, Options.Create(new RabbitMqOptions
        {
            Host = "localhost",
            Port = closedPort,
            UserName = RabbitMqBuilder.DefaultUsername,
            Password = RabbitMqBuilder.DefaultPassword,
        }));

        await consumer.StartAsync(Cancellation);
        await Task.Delay(TimeSpan.FromMilliseconds(1500), Cancellation);
        var stopping = consumer.StopAsync(Cancellation);

        (await Task.WhenAny(stopping, Task.Delay(TimeSpan.FromSeconds(10), Cancellation))).ShouldBe(stopping, "it stops while waiting to reconnect");
        consumer.Deliveries.ShouldBeEmpty();
    }

    private static long? DeadLetters(string deadLetterQueue)
    {
        long? reported = null;
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == RetryingConsumer.MeterName && instrument.Name == RetryingConsumer.DeadLetterGauge)
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            },
        };
        listener.SetMeasurementEventCallback<long>((_, value, tags, _) =>
        {
            foreach (var tag in tags)
            {
                if (tag.Key == "queue" && (string?)tag.Value == deadLetterQueue)
                {
                    reported = value;
                }
            }
        });
        listener.Start();
        listener.RecordObservableInstruments();
        return reported;
    }
}
