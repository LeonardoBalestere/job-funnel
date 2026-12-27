using System.Runtime.CompilerServices;
using JobFunnel.Catalog.Infrastructure.Persistence;
using JobFunnel.Messaging;
using MongoDB.Driver;

namespace JobFunnel.Catalog.Infrastructure.Messaging;

/// <summary>
/// Re-publishes Catalog's whole outbox, in order, to Dashboard's replay queue (ADR 0007): the owner
/// runs it once, as <c>replay-outbox</c> in the worker, to build the first Timelines
/// (deploy/README.md). The outbox itself is not changed.
/// </summary>
public sealed class CatalogOutboxReplay(CatalogDatabase database, OutboxReplay replay)
{
    public Task<int> ReplayAsync(CancellationToken cancellationToken) =>
        replay.ReplayAsync("catalog", OutboxReplay.DashboardQueue, EventsAsync(cancellationToken), cancellationToken);

    private async IAsyncEnumerable<OutboxEvent> EventsAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var cursor = await database.Outbox.Find(FilterDefinition<OutboxDocument>.Empty).SortBy(m => m.Id).ToCursorAsync(cancellationToken);
        while (await cursor.MoveNextAsync(cancellationToken))
        {
            foreach (var message in cursor.Current)
            {
                yield return message.ToEvent();
            }
        }
    }
}
