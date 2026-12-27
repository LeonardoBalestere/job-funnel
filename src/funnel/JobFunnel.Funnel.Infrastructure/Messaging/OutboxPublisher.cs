using System.Diagnostics;
using Dapper;
using JobFunnel.Funnel.Infrastructure.Persistence;
using JobFunnel.Messaging;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace JobFunnel.Funnel.Infrastructure.Messaging;

/// <summary>
/// Publishes <c>funnel.Outbox</c> (<see cref="JobFunnel.Messaging.OutboxPublisherService"/>). Rows are locked
/// while they are published, and skipped by another publisher, so the two pods of a rollout do not
/// publish the same rows at the same time.
/// </summary>
internal sealed class OutboxPublisher(
    FunnelConnectionString connectionString,
    IOptions<RabbitMqOptions> options,
    TimeProvider time,
    ILogger<OutboxPublisher> logger) : JobFunnel.Messaging.OutboxPublisherService(options, time, logger)
{
    protected override string ServiceName => "funnel";

    protected override ActivitySource ActivitySource => FunnelMessaging.ActivitySource;

    protected override string RoutingKeyFor(string type) => EventMessages.RoutingKeyFor(type);

    protected override async Task<int> PublishBatchAsync(Func<OutboxEvent, CancellationToken, Task> publish, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(connectionString.Value);
        await connection.OpenAsync(cancellationToken);
        await OutboxPublisherSession.BindAsync(connection, cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken);

        var pending = (await connection.QueryAsync<OutboxEvent>(new CommandDefinition(
            $"""
            SELECT TOP (@BatchSize) Id, TenantId, Type, Payload, OccurredAt, TraceParent, TraceState
              FROM funnel.Outbox WITH (UPDLOCK, READPAST, ROWLOCK)
             WHERE PublishedAt IS NULL
             ORDER BY Id
            """,
            new { BatchSize },
            transaction,
            cancellationToken: cancellationToken))).ToList();

        foreach (var pendingEvent in pending)
        {
            await publish(pendingEvent, cancellationToken);
            await connection.ExecuteAsync(new CommandDefinition(
                "UPDATE funnel.Outbox SET PublishedAt = @PublishedAt WHERE Id = @Id",
                new { PublishedAt = Time.GetUtcNow(), pendingEvent.Id },
                transaction,
                cancellationToken: cancellationToken));
        }

        await transaction.CommitAsync(cancellationToken);
        return pending.Count;
    }
}
