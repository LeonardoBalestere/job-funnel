using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using JobFunnel.Catalog.Infrastructure;
using JobFunnel.Catalog.Infrastructure.Messaging;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using ModelContextProtocol.Client;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using Testcontainers.MongoDb;
using Testcontainers.RabbitMq;

[assembly: AssemblyFixture(typeof(JobFunnel.Catalog.ServiceTests.CatalogService))]

namespace JobFunnel.Catalog.ServiceTests;

/// <summary>
/// Catalog as an outside observer sees it: its HTTP API, over MongoDB as a replica set, with the
/// worker's outbox publisher running beside it and publishing to RabbitMQ, as in the cluster.
/// </summary>
public sealed class CatalogService : IAsyncLifetime
{
    // The images the cluster runs (deploy/charts/mongodb/values.yaml, deploy/charts/rabbitmq/values.yaml).
    private const string MongoDbImage = "mongo:8.0.40-noble";
    private const string RabbitMqImage = "rabbitmq:4.4.2-alpine";
    private const string Queue = "catalog-service-tests";

    private readonly MongoDbContainer _mongoDb = new MongoDbBuilder(MongoDbImage).WithReplicaSet().Build();
    private readonly RabbitMqContainer _rabbitMq = new RabbitMqBuilder(RabbitMqImage).Build();
    private WebApplicationFactory<Program>? _factory;
    private IConnection? _broker;
    private IChannel? _consumer;
    private readonly List<(IReadOnlyBasicProperties Properties, string RoutingKey, JsonObject Body)> _received = [];

    public const string PersonalSite = "https://site.example";

    /// <summary>
    /// The search agent's connector, the app client its tokens are issued to.
    /// </summary>
    public const string SearchAgentClientId = "search-agent-test-client";

    public const string IngestionScope = "job-funnel/ingest";

    public const string McpResource = "http://localhost/mcp";

    public WebApplicationFactory<Program> Factory => _factory ?? throw new InvalidOperationException("The service has not started.");

    public string MongoDbConnectionString => _mongoDb.GetConnectionString();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await Task.WhenAll(_mongoDb.StartAsync(), _rabbitMq.StartAsync());
        var broker = new Uri(_rabbitMq.GetConnectionString());

#pragma warning disable CA2000 // Disposed in DisposeAsync.
        _factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder => builder
                .UseEnvironment("Testing")
                .UseSetting($"ConnectionStrings:{DependencyInjection.ConnectionStringName}", _mongoDb.GetConnectionString())
                .UseSetting("Authentication:Authority", IdentityProvider.Issuer)
                .UseSetting("Authentication:ClientId", IdentityProvider.ClientId)
                .UseSetting("Tenancy:OwnerSubject", IdentityProvider.OwnerSubject.ToString())
                .UseSetting("Cors:AllowedOrigin", PersonalSite)
                .UseSetting("Ingestion:ClientId", SearchAgentClientId)
                .UseSetting("Ingestion:ResourceUrl", McpResource)
                .UseSetting("RabbitMq:Host", broker.Host)
                .UseSetting("RabbitMq:Port", broker.Port.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .UseSetting("RabbitMq:UserName", RabbitMqBuilder.DefaultUsername)
                .UseSetting("RabbitMq:Password", RabbitMqBuilder.DefaultPassword)
                .UseSetting("RabbitMq:PollInterval", "00:00:00.100")
                .ConfigureTestServices(services =>
                {
                    // The worker's publisher, in the same host, so a test sees a registration end
                    // on the broker.
                    services.AddCatalogOutboxPublisher(services.BuildServiceProvider().GetRequiredService<IConfiguration>());
                    // The owner's scheme and the search agent's both trust the stand-in.
                    services.PostConfigureAll<JwtBearerOptions>(options =>
                    {
                        var configuration = new OpenIdConnectConfiguration { Issuer = IdentityProvider.Issuer };
                        configuration.SigningKeys.Add(IdentityProvider.SigningKey);
                        options.Configuration = configuration;
                        options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(configuration);
                    });
                }));
#pragma warning restore CA2000

        _broker = await new ConnectionFactory
        {
            HostName = broker.Host,
            Port = broker.Port,
            UserName = RabbitMqBuilder.DefaultUsername,
            Password = RabbitMqBuilder.DefaultPassword,
        }.CreateConnectionAsync();
        _consumer = await _broker.CreateChannelAsync();
        await _consumer.ExchangeDeclareAsync(EventMessages.Exchange, ExchangeType.Topic, durable: true, autoDelete: false);
        await _consumer.QueueDeclareAsync(Queue, durable: true, exclusive: false, autoDelete: false);
        await _consumer.QueueBindAsync(Queue, EventMessages.Exchange, "catalog.#");
        var consumer = new AsyncEventingBasicConsumer(_consumer);
        consumer.ReceivedAsync += (_, delivery) =>
        {
            var body = JsonNode.Parse(Encoding.UTF8.GetString(delivery.Body.Span))!.AsObject();
            lock (_received)
            {
                _received.Add((delivery.BasicProperties, delivery.RoutingKey, body));
            }

            return Task.CompletedTask;
        };
        await _consumer.BasicConsumeAsync(Queue, autoAck: true, consumer);

        // Starts the host, and with it the publisher.
        Factory.CreateClient().Dispose();
    }

    /// <summary>
    /// A client signed in as the owner, whose tenant is <paramref name="tenant"/>, so a test's
    /// data is its own.
    /// </summary>
    public HttpClient SignedInAs(Guid tenant)
    {
#pragma warning disable CA2000 // A derived factory is disposed with the one it derives from.
        var client = Factory
            .WithWebHostBuilder(builder => builder.UseSetting("Tenancy:OwnerSubject", tenant.ToString()))
            .CreateClient();
#pragma warning restore CA2000
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", IdentityProvider.AccessToken(subject: tenant));
        return client;
    }

    /// <summary>
    /// The search agent's MCP client, signed in for the owner whose tenant is
    /// <paramref name="tenant"/>; <paramref name="configure"/> changes the host's settings, and
    /// <paramref name="traceParent"/>, when given, is the trace its requests continue.
    /// </summary>
    public async Task<McpClient> SearchAgentAsync(Guid tenant, Action<IWebHostBuilder>? configure = null, string? traceParent = null)
    {
#pragma warning disable CA2000 // The transport owns the client, and the MCP client the transport.
        var http = Factory
            .WithWebHostBuilder(builder =>
            {
                builder.UseSetting("Tenancy:OwnerSubject", tenant.ToString());
                configure?.Invoke(builder);
            })
            .CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            IdentityProvider.AccessToken(subject: tenant, clientId: SearchAgentClientId, scope: IngestionScope));
        if (traceParent is not null)
        {
            // As a traced caller sends it: every MCP request continues that trace.
            http.DefaultRequestHeaders.Add("traceparent", traceParent);
        }

        var transport = new HttpClientTransport(
            new HttpClientTransportOptions { Endpoint = new Uri(McpResource), TransportMode = HttpTransportMode.StreamableHttp },
            http,
            ownsHttpClient: true);
#pragma warning restore CA2000
        return await McpClient.CreateAsync(transport, cancellationToken: Cancellation);
    }

    /// <summary>
    /// The next <c>PostingCataloged</c> for <paramref name="postingId"/> and <paramref name="tenant"/>
    /// that the broker delivers. Each test registers its own links, so the events it waits for are
    /// its own.
    /// </summary>
    public Task<(IReadOnlyBasicProperties Properties, string RoutingKey, JsonObject Body)> NextEventAsync(Guid tenant, string postingId, TimeSpan? within = null) =>
        NextEventWhereAsync(body => (string?)body["postingId"] == postingId && (string?)body["tenantId"] == tenant.ToString(), within);

    /// <summary>
    /// The next event the broker delivers whose body satisfies <paramref name="match"/>.
    /// </summary>
    public async Task<(IReadOnlyBasicProperties Properties, string RoutingKey, JsonObject Body)> NextEventWhereAsync(Func<JsonObject, bool> match, TimeSpan? within = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        timeout.CancelAfter(within is { } limit && limit > TimeSpan.Zero ? limit : within is null ? TimeSpan.FromSeconds(15) : TimeSpan.Zero);
        while (true)
        {
            lock (_received)
            {
                var index = _received.FindIndex(e => match(e.Body));
                if (index >= 0)
                {
                    var found = _received[index];
                    _received.RemoveAt(index);
                    return found;
                }
            }

            await Task.Delay(50, timeout.Token);
        }
    }

    /// <summary>
    /// Whether a <c>PostingCataloged</c> for the posting, other than <paramref name="except"/>,
    /// arrives within <paramref name="within"/>.
    /// </summary>
    /// <remarks>
    /// Every host the tests start runs a publisher, and delivery is at least once (ADR 0007), so the
    /// same event can arrive twice; a consumer tells them apart by the event's id.
    /// </remarks>
    public async Task<bool> AnyOtherEventAsync(Guid tenant, string postingId, string except, TimeSpan within)
    {
        var deadline = DateTimeOffset.UtcNow + within;
        while (DateTimeOffset.UtcNow < deadline)
        {
            try
            {
                var (_, _, body) = await NextEventAsync(tenant, postingId, deadline - DateTimeOffset.UtcNow);
                if ((string?)body["id"] != except)
                {
                    return true;
                }
            }
            catch (OperationCanceledException) when (!Cancellation.IsCancellationRequested)
            {
                return false;
            }
        }

        return false;
    }

    /// <summary>
    /// A channel of its own on the test broker, for a test that reads a queue directly.
    /// </summary>
    public Task<IChannel> OpenChannelAsync() =>
        (_broker ?? throw new InvalidOperationException("The service has not started.")).CreateChannelAsync(cancellationToken: Cancellation);

    public async ValueTask DisposeAsync()
    {
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        if (_consumer is not null)
        {
            await _consumer.DisposeAsync();
        }

        if (_broker is not null)
        {
            await _broker.DisposeAsync();
        }

        await _mongoDb.DisposeAsync();
        await _rabbitMq.DisposeAsync();
    }
}
