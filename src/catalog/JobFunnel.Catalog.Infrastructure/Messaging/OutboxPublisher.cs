using System.Diagnostics;
using JobFunnel.Catalog.Infrastructure.Persistence;
using JobFunnel.Messaging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MongoDB.Driver;

namespace JobFunnel.Catalog.Infrastructure.Messaging;

/// <summary>
/// Publishes Catalog's <c>outbox</c> collection (<see cref="JobFunnel.Messaging.OutboxPublisherService"/>).
/// Runs in the worker, which has one replica, replaced rather than rolled, so no two publishers
/// read the outbox at once.
/// </summary>
internal sealed class OutboxPublisher(
    CatalogDatabase database,
    IOptions<RabbitMqOptions> options,
    TimeProvider time,
    ILogger<OutboxPublisher> logger) : JobFunnel.Messaging.OutboxPublisherService(options, time, logger)
{
    protected override string ServiceName => "catalog";

    protected override ActivitySource ActivitySource => CatalogMessaging.ActivitySource;

    protected override string RoutingKeyFor(string type) => EventMessages.RoutingKeyFor(type);

    protected override async Task<int> PublishBatchAsync(Func<OutboxEvent, CancellationToken, Task> publish, CancellationToken cancellationToken)
    {
        var pending = await database.Outbox
            .Find(m => m.PublishedAt == null)
            .SortBy(m => m.Id)
            .Limit(BatchSize)
            .ToListAsync(cancellationToken);

        foreach (var message in pending)
        {
            await publish(
                new OutboxEvent(
                    message.Id,
                    message.TenantId,
                    message.Type,
                    message.Payload,
                    new DateTimeOffset(DateTime.SpecifyKind(message.OccurredAt, DateTimeKind.Utc)),
                    message.TraceParent,
                    message.TraceState),
                cancellationToken);
            await database.Outbox.UpdateOneAsync(
                m => m.Id == message.Id,
                Builders<OutboxDocument>.Update.Set(m => m.PublishedAt, Time.GetUtcNow().UtcDateTime),
                cancellationToken: cancellationToken);
        }

        return pending.Count;
    }
}
