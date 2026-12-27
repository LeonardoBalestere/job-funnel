using System.Collections.Concurrent;
using JobFunnel.Funnel.Application.Opportunities;
using JobFunnel.Funnel.Domain.Tenancy;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

namespace JobFunnel.Funnel.ServiceTests;

/// <summary>
/// Open boards for the tests: a board connected to the hub as a browser connects, and a record of
/// what every consuming host told the boards. Several hosts consume the same queue in these tests,
/// so which one processes an event is not known; the record is shared by all of them.
/// </summary>
internal static class Boards
{
    private static readonly ConcurrentQueue<(TenantId Tenant, OpportunityCreated Created)> Told = new();

    /// <summary>
    /// What the boards of <paramref name="tenant"/> were told, by any host.
    /// </summary>
    public static IReadOnlyList<OpportunityCreated> ToldTo(TenantId tenant) =>
        [.. Told.Where(t => t.Tenant == tenant).Select(t => t.Created)];

    /// <summary>
    /// Keeps the host's feed and records what it is told.
    /// </summary>
    public static void Record(IServiceCollection services)
    {
        var feed = services.Last(d => d.ServiceType == typeof(IOpportunityFeed));
        services.AddSingleton<IOpportunityFeed>(provider =>
            new RecordingFeed((IOpportunityFeed)(feed.ImplementationInstance
                ?? feed.ImplementationFactory?.Invoke(provider)
                ?? ActivatorUtilities.CreateInstance(provider, feed.ImplementationType!))));
    }

    /// <summary>
    /// A board connected to <paramref name="factory"/>'s hub over a WebSocket, with
    /// <paramref name="token"/> in the query string as a browser sends it, or anonymously.
    /// </summary>
    public static async Task<Board> OpenAsync(WebApplicationFactory<Program> factory, string? token = null)
    {
        var server = factory.Server;
        var address = new Uri(server.BaseAddress, token is null ? "v1/live" : $"v1/live?access_token={Uri.EscapeDataString(token)}");
#pragma warning disable CA2000 // The board disposes its connection.
        var connection = new HubConnectionBuilder()
            .WithUrl(address, options =>
            {
                options.SkipNegotiation = true;
                options.Transports = Microsoft.AspNetCore.Http.Connections.HttpTransportType.WebSockets;
                options.WebSocketFactory = (context, cancellationToken) =>
                    new ValueTask<System.Net.WebSockets.WebSocket>(server.CreateWebSocketClient().ConnectAsync(context.Uri, cancellationToken));
            })
            .Build();
#pragma warning restore CA2000
        var board = new Board(connection);
        try
        {
            await connection.StartAsync(TestContext.Current.CancellationToken);
        }
        catch
        {
            await board.DisposeAsync();
            throw;
        }

        return board;
    }

    private sealed class RecordingFeed(IOpportunityFeed inner) : IOpportunityFeed
    {
        public Task OpportunityCreatedAsync(TenantId tenant, OpportunityCreated created, CancellationToken cancellationToken)
        {
            Told.Enqueue((tenant, created));
            return inner.OpportunityCreatedAsync(tenant, created, cancellationToken);
        }
    }

    /// <summary>
    /// One open board and what it heard.
    /// </summary>
    public sealed class Board : IAsyncDisposable
    {
        private readonly HubConnection _connection;
        private readonly ConcurrentQueue<OpportunityCreated> _heard = new();
        private readonly SemaphoreSlim _arrived = new(0);

        public Board(HubConnection connection)
        {
            _connection = connection;
            _connection.On<OpportunityCreated>("OpportunityCreated", created =>
            {
                _heard.Enqueue(created);
                _arrived.Release();
            });
        }

        public IReadOnlyList<OpportunityCreated> Heard => [.. _heard];

        /// <summary>
        /// Waits until the board is in its tenant's group, by sending <paramref name="probe"/>
        /// until it hears one, then forgets what it heard. The hub adds a connection to its group
        /// after the client's start has returned, so a message sent at once could miss it.
        /// </summary>
        public async Task JoinedAsync(Func<Task> probe)
        {
            ArgumentNullException.ThrowIfNull(probe);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            do
            {
                await probe();
            }
            while (!await _arrived.WaitAsync(TimeSpan.FromMilliseconds(100), timeout.Token));

            // Probes still on their way arrive within moments; drop them with the first.
            await Task.Delay(200, timeout.Token);
            while (_arrived.CurrentCount > 0)
            {
                await _arrived.WaitAsync(timeout.Token);
            }

            _heard.Clear();
        }

        /// <summary>
        /// Waits for the next message, up to ten seconds.
        /// </summary>
        public async Task<bool> HearsAsync() =>
            await _arrived.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        public async ValueTask DisposeAsync()
        {
            await _connection.DisposeAsync();
            _arrived.Dispose();
        }
    }
}
