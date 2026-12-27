using System.Text;
using System.Text.Json;
using JobFunnel.Dashboard.Api.Hosting;
using JobFunnel.Dashboard.Api.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using MongoDB.Bson;
using MongoDB.Driver;
using RabbitMQ.Client;
using Testcontainers.MongoDb;
using Testcontainers.RabbitMq;
using Testcontainers.Redis;

[assembly: AssemblyFixture(typeof(JobFunnel.Dashboard.ServiceTests.DashboardService))]

namespace JobFunnel.Dashboard.ServiceTests;

/// <summary>
/// Dashboard as an outside observer sees it: events published to the domain events exchange, as
/// Catalog and Funnel publish them, go in; its Timelines and Term Coverage, in its own database,
/// come out.
/// </summary>
public sealed class DashboardService : IAsyncLifetime
{
    // The images the cluster runs (deploy/charts/mongodb/values.yaml, deploy/charts/rabbitmq/values.yaml).
    private const string MongoDbImage = "mongo:8.0.40-noble";
    private const string RabbitMqImage = "rabbitmq:4.4.2-alpine";
    private const string RedisImage = "redis:8.12.2-alpine";
    private const string Exchange = JobFunnel.Messaging.MessageNames.Exchange;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly MongoDbContainer _mongoDb = new MongoDbBuilder(MongoDbImage).Build();
    private readonly RabbitMqContainer _rabbitMq = new RabbitMqBuilder(RabbitMqImage).Build();

    // As the cluster runs it (deploy/charts/redis): a cache only, nothing saved to disk.
    // Its host port is fixed, so it stays the same when the container is stopped and started.
    private readonly RedisContainer _redis = new RedisBuilder(RedisImage)
        .WithCommand("--save", "", "--appendonly", "no")
        .WithPortBinding(FreePort(), RedisBuilder.RedisPort)
        .Build();
    private WebApplicationFactory<Program>? _factory;
    private IConnection? _broker;
    private IChannel? _publisher;

    public WebApplicationFactory<Program> Factory => _factory ?? throw new InvalidOperationException("The service has not started.");

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private IMongoDatabase Database => new MongoClient(_mongoDb.GetConnectionString()).GetDatabase(DashboardDatabase.DatabaseName);

    public async ValueTask InitializeAsync()
    {
        await Task.WhenAll(_mongoDb.StartAsync(), _rabbitMq.StartAsync(), _redis.StartAsync());
        var broker = new Uri(_rabbitMq.GetConnectionString());
#pragma warning disable CA2000 // Disposed in DisposeAsync.
        _factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder => builder
                .UseEnvironment("Testing")
                .UseSetting($"ConnectionStrings:{DashboardHosting.ConnectionStringName}", _mongoDb.GetConnectionString())
                .UseSetting("ConnectionStrings:Redis", _redis.GetConnectionString())
                // The tests read the demonstration anonymously, polling; the limit is Funnel's tests' job.
                .UseSetting("RateLimiting:Demonstration:PermitLimit", "100000")
                .UseSetting("RabbitMq:Host", broker.Host)
                .UseSetting("RabbitMq:Port", broker.Port.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .UseSetting("RabbitMq:UserName", RabbitMqBuilder.DefaultUsername)
                .UseSetting("RabbitMq:Password", RabbitMqBuilder.DefaultPassword));
#pragma warning restore CA2000
        _broker = await new ConnectionFactory
        {
            HostName = broker.Host,
            Port = broker.Port,
            UserName = RabbitMqBuilder.DefaultUsername,
            Password = RabbitMqBuilder.DefaultPassword,
        }.CreateConnectionAsync();
        _publisher = await _broker.CreateChannelAsync();
        await _publisher.ExchangeDeclareAsync(Exchange, ExchangeType.Topic, durable: true, autoDelete: false);

        // Starts the host, and with it the consumer, which declares and binds its queue.
        Factory.CreateClient().Dispose();
        await WaitUntilAsync(async () =>
        {
            try
            {
                await _publisher.QueueDeclarePassiveAsync("dashboard.events");
                await _publisher.QueueDeclarePassiveAsync(JobFunnel.Messaging.OutboxReplay.DashboardQueue);
                return true;
            }
            catch (RabbitMQ.Client.Exceptions.OperationInterruptedException)
            {
                _publisher = await _broker.CreateChannelAsync();
                return false;
            }
        });
    }

    /// <summary>
    /// Publishes <paramref name="body"/> as Catalog or Funnel publishes an event: persistent, JSON,
    /// typed, with its id as the message id, and in the trace <paramref name="traceParent"/> names.
    /// </summary>
    public async Task PublishAsync(string type, string routingKey, object body, string? traceParent = null)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(body, Json);
        var id = JsonDocument.Parse(json).RootElement.GetProperty("id").GetString();
        var headers = traceParent is null ? null : new Dictionary<string, object?> { ["traceparent"] = Encoding.UTF8.GetBytes(traceParent) };
        await _publisher!.BasicPublishAsync(
            Exchange,
            routingKey,
            mandatory: false,
            new BasicProperties { Type = type, MessageId = id, ContentType = "application/json", Persistent = true, Headers = headers },
            json,
            Cancellation);
    }

    /// <summary>
    /// Sends <paramref name="body"/> to the replay queue as a producer's replay does: straight to
    /// the queue, through the default exchange, with the event's id as the message id.
    /// </summary>
    public async Task ReplayAsync(string type, object body)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(body, Json);
        var id = JsonDocument.Parse(json).RootElement.GetProperty("id").GetString();
        await _publisher!.BasicPublishAsync(
            "",
            JobFunnel.Messaging.OutboxReplay.DashboardQueue,
            mandatory: false,
            new BasicProperties { Type = type, MessageId = id, ContentType = "application/json", Persistent = true },
            json,
            Cancellation);
    }

    public async Task<long> ReplayDeadLettersAsync() =>
        (await _publisher!.QueueDeclarePassiveAsync($"{JobFunnel.Messaging.OutboxReplay.DashboardQueue}.dead")).MessageCount;

    public Task PublishRawAsync(string type, string routingKey, string body) =>
        _publisher!.BasicPublishAsync(
            Exchange, routingKey, mandatory: false, new BasicProperties { Type = type, MessageId = Guid.NewGuid().ToString(), Persistent = true }, Encoding.UTF8.GetBytes(body), Cancellation).AsTask();

    public async Task<BsonDocument?> TimelineAsync(Guid tenant, string postingId) =>
        await Database.GetCollection<BsonDocument>("timelines").Find(new BsonDocument("_id", $"{tenant}/{postingId}")).FirstOrDefaultAsync(Cancellation);

    public async Task<BsonDocument?> TermCoverageAsync(Guid tenant, string termId) =>
        await Database.GetCollection<BsonDocument>("term_coverage").Find(new BsonDocument("_id", $"{tenant}/{termId}")).FirstOrDefaultAsync(Cancellation);

    /// <summary>
    /// The Timeline once <paramref name="ready"/> holds for it.
    /// </summary>
    public async Task<BsonDocument> TimelineWhenAsync(Guid tenant, string postingId, Func<BsonDocument, bool> ready)
    {
        BsonDocument? timeline = null;
        await WaitUntilAsync(async () => (timeline = await TimelineAsync(tenant, postingId)) is not null && ready(timeline));
        return timeline!;
    }

    public async Task<long> DeadLettersAsync()
    {
        var declared = await _publisher!.QueueDeclarePassiveAsync("dashboard.events.dead");
        return declared.MessageCount;
    }

    /// <summary>
    /// Stops Redis, as a restart or an upgrade of its pod does, and starts it again once
    /// <paramref name="whileDown"/> has run.
    /// </summary>
    public async Task WithRedisDownAsync(Func<Task> whileDown)
    {
        ArgumentNullException.ThrowIfNull(whileDown);
        await _redis.StopAsync(Cancellation);
        try
        {
            await whileDown();
        }
        finally
        {
            await _redis.StartAsync(Cancellation);
        }
    }

    public async Task<long> CachedSummariesAsync(Guid tenant)
    {
        var keys = await _redis.ExecAsync(["redis-cli", "--scan", "--pattern", $"dashboard:{tenant}:*:summary:*"], Cancellation);
        return keys.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
    }

    private static int FreePort()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        return ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
    }

    public static async Task WaitUntilAsync(Func<Task<bool>> condition, int seconds = 15)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(seconds);
        while (!await condition())
        {
            if (DateTimeOffset.UtcNow > deadline)
            {
                throw new TimeoutException("The condition did not hold in time.");
            }

            await Task.Delay(100, Cancellation);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        if (_publisher is not null)
        {
            await _publisher.DisposeAsync();
        }

        if (_broker is not null)
        {
            await _broker.DisposeAsync();
        }

        await _mongoDb.DisposeAsync();
        await _redis.DisposeAsync();
        await _rabbitMq.DisposeAsync();
    }
}
