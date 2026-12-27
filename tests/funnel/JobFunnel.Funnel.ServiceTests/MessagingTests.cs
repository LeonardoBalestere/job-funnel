using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using JobFunnel.Funnel.Infrastructure.Messaging;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using RabbitMQ.Client;
using Testcontainers.RabbitMq;

namespace JobFunnel.Funnel.ServiceTests;

/// <summary>
/// Funnel publishes <c>OpportunityStatusChanged</c> for every Transition through its outbox, to the
/// domain events exchange, as a consumer bound to it sees it (ADR 0005, ADR 0007).
/// </summary>
public sealed class MessagingTests(FunnelService service, MessagingTests.Broker broker) : IClassFixture<MessagingTests.Broker>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_status_change_is_published_with_the_tenant_the_version_and_the_requests_trace()
    {
        var tenant = Opportunities.NewTenant();
        using var client = FunnelService.SignedInAs(tenant, broker.Publishing(service));
        var opportunity = await FunnelApi.RegisterAsync(client);
        await using var consumer = await broker.ConsumeAsync();
        var trace = ActivityTraceId.CreateRandom();

        using var request = new HttpRequestMessage(HttpMethod.Post, FunnelApi.TransitionsOf(opportunity))
        {
            Content = System.Net.Http.Json.JsonContent.Create(new { status = "Discarded", discardReason = "NotInterested", version = 1 }),
        };
        request.Headers.Add("traceparent", $"00-{trace}-{ActivitySpanId.CreateRandom()}-01");
        using var response = await client.SendAsync(request, Cancellation);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        var message = await consumer.WaitForAsync(opportunity);
        message.Properties.Type.ShouldBe("OpportunityStatusChanged");
        message.Properties.ContentType.ShouldBe("application/json");
        message.Properties.Persistent.ShouldBeTrue();
        message.RoutingKey.ShouldBe("funnel.opportunity-status-changed");
        var body = message.Body;
        ((string?)body["id"]).ShouldBe(message.Properties.MessageId);
        ((string?)body["tenantId"]).ShouldBe(tenant.ToString());
        ((string?)body["fromStatus"]).ShouldBe("ToApply");
        ((string?)body["toStatus"]).ShouldBe("Discarded");
        ((string?)body["discardReason"]).ShouldBe("NotInterested");
        ((string?)body["actor"]).ShouldBe("Owner");
        ((int)body["opportunityVersion"]!).ShouldBe(2);
        ((bool)body["voidedEarlierTransitions"]!).ShouldBeFalse();
        body["occurredAt"].ShouldNotBeNull();
        message.Header(FunnelMessaging.TenantHeader).ShouldBe(tenant.ToString());
        // The publish is a span of the request's trace.
        message.Header(FunnelMessaging.TraceParentHeader)!.ShouldStartWith($"00-{trace}-");
        (await Broker.UnpublishedAsync(service, tenant)).ShouldBe(0);
    }

    [Fact]
    public async Task An_event_written_while_the_broker_is_down_is_published_once_it_is_back()
    {
        var tenant = Opportunities.NewTenant();
        using var client = FunnelService.SignedInAs(tenant, broker.Publishing(service));
        var opportunity = await FunnelApi.RegisterAsync(client);
        await using (await broker.ConsumeAsync())
        {
            // Declares the durable queue before the broker goes away.
        }

        await broker.Container.StopAsync(Cancellation);
        try
        {
            await FunnelApi.ChangeStatusOrFailAsync(client, opportunity, "Applied");
            await Task.Delay(TimeSpan.FromSeconds(2), Cancellation);
            (await Broker.UnpublishedAsync(service, tenant)).ShouldBe(1);
        }
        finally
        {
            await broker.Container.StartAsync(Cancellation);
        }

        await using var consumer = await broker.ConsumeAsync();
        var message = await consumer.WaitForAsync(opportunity, TimeSpan.FromSeconds(60));
        ((string?)message.Body["toStatus"]).ShouldBe("Applied");
        await WaitUntilAsync(async () => await Broker.UnpublishedAsync(service, tenant) == 0);
    }

    [Fact]
    public async Task A_status_change_that_is_refused_publishes_nothing()
    {
        var tenant = Opportunities.NewTenant();
        using var client = FunnelService.SignedInAs(tenant, broker.Publishing(service));
        var opportunity = await FunnelApi.RegisterAsync(client);

        using var stale = await FunnelApi.ChangeStatusAsync(client, opportunity, "Applied", version: 7);
        stale.StatusCode.ShouldBe(HttpStatusCode.Conflict);

        (await Broker.OutboxRowsAsync(service, tenant)).ShouldBe(0);
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        while (!await condition())
        {
            await Task.Delay(100, timeout.Token);
        }
    }

    /// <summary>
    /// RabbitMQ, on a fixed port, so it can be stopped and started again at the same address.
    /// </summary>
    public sealed class Broker : IAsyncLifetime
    {
        // The image the cluster runs (deploy/charts/rabbitmq/values.yaml).
        private const string Image = "rabbitmq:4.4.2-alpine";
        private const string Queue = "funnel-service-tests";

        private readonly int _port = FreePort();
        private WebApplicationFactory<Program>? _publishing;

        public Broker() => Container = new RabbitMqBuilder(Image)
            .WithPortBinding(_port, 5672)
            .Build();

        public RabbitMqContainer Container { get; }

        public ValueTask InitializeAsync() => new(Container.StartAsync());

        /// <summary>
        /// The service as it is deployed with a broker: it publishes its outbox.
        /// </summary>
        public WebApplicationFactory<Program> Publishing(FunnelService service) =>
            _publishing ??= service.Factory.WithWebHostBuilder(builder => builder
                .UseSetting("RabbitMq:Host", "localhost")
                .UseSetting("RabbitMq:Port", _port.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .UseSetting("RabbitMq:UserName", RabbitMqBuilder.DefaultUsername)
                .UseSetting("RabbitMq:Password", RabbitMqBuilder.DefaultPassword)
                .UseSetting("RabbitMq:PollInterval", "00:00:00.100"));

        /// <summary>
        /// A consumer of every event Funnel publishes, through a durable queue of its own.
        /// </summary>
        public async Task<Consumer> ConsumeAsync()
        {
            var factory = new ConnectionFactory
            {
                HostName = "localhost",
                Port = _port,
                UserName = RabbitMqBuilder.DefaultUsername,
                Password = RabbitMqBuilder.DefaultPassword,
            };
            var connection = await factory.CreateConnectionAsync(Cancellation);
            var channel = await connection.CreateChannelAsync(cancellationToken: Cancellation);
            await channel.ExchangeDeclareAsync(EventMessages.Exchange, ExchangeType.Topic, durable: true, autoDelete: false, cancellationToken: Cancellation);
            await channel.QueueDeclareAsync(Queue, durable: true, exclusive: false, autoDelete: false, cancellationToken: Cancellation);
            await channel.QueueBindAsync(Queue, EventMessages.Exchange, "funnel.#", cancellationToken: Cancellation);
            return new Consumer(connection, channel, Queue);
        }

        public static Task<int> UnpublishedAsync(FunnelService service, Domain.Tenancy.TenantId tenant) =>
            CountAsync(service, tenant, "SELECT COUNT(*) FROM funnel.Outbox WHERE PublishedAt IS NULL");

        public static Task<int> OutboxRowsAsync(FunnelService service, Domain.Tenancy.TenantId tenant) =>
            CountAsync(service, tenant, "SELECT COUNT(*) FROM funnel.Outbox");

        public async ValueTask DisposeAsync() => await Container.DisposeAsync();

        // Through the tenant's own session, as row-level security requires.
        private static async Task<int> CountAsync(FunnelService service, Domain.Tenancy.TenantId tenant, string query)
        {
            await using var connection = new SqlConnection(service.ConnectionString);
            await connection.OpenAsync(Cancellation);
            await using (var bind = new SqlCommand("EXEC sys.sp_set_session_context @key = N'TenantId', @value = @tenant, @read_only = 1;", connection))
            {
                bind.Parameters.AddWithValue("@tenant", tenant.Value);
                await bind.ExecuteNonQueryAsync(Cancellation);
            }

            await using var count = new SqlCommand(query, connection);
            return (int)(await count.ExecuteScalarAsync(Cancellation))!;
        }

        private static int FreePort()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
    }

    public sealed class Consumer(IConnection connection, IChannel channel, string queue) : IAsyncDisposable
    {
        /// <summary>
        /// Takes messages off the queue until one is about <paramref name="opportunityId"/>; the
        /// others belong to other tests.
        /// </summary>
        public async Task<Message> WaitForAsync(string opportunityId, TimeSpan? within = null)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
            timeout.CancelAfter(within ?? TimeSpan.FromSeconds(15));
            while (true)
            {
                var delivery = await channel.BasicGetAsync(queue, autoAck: true, timeout.Token);
                if (delivery is null)
                {
                    await Task.Delay(100, timeout.Token);
                    continue;
                }

                var body = JsonNode.Parse(Encoding.UTF8.GetString(delivery.Body.Span))!.AsObject();
                if ((string?)body["opportunityId"] == opportunityId)
                {
                    return new Message(delivery.RoutingKey, delivery.BasicProperties, body);
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            await channel.DisposeAsync();
            await connection.DisposeAsync();
        }
    }

    public sealed record Message(string RoutingKey, IReadOnlyBasicProperties Properties, JsonObject Body)
    {
        public string? Header(string name) =>
            Properties.Headers?.TryGetValue(name, out var value) == true && value is byte[] bytes ? Encoding.UTF8.GetString(bytes) : null;
    }
}
