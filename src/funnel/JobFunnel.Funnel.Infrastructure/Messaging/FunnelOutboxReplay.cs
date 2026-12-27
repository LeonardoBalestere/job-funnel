using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Dapper;
using JobFunnel.Funnel.Domain.Tenancy;
using JobFunnel.Funnel.Infrastructure.Persistence;
using JobFunnel.Messaging;
using Microsoft.Data.SqlClient;

namespace JobFunnel.Funnel.Infrastructure.Messaging;

/// <summary>
/// Re-publishes Funnel's whole outbox, in order, to Dashboard's replay queue (ADR 0007): the owner
/// runs it once, as <c>replay-outbox</c>, to build the first Timelines (deploy/README.md).
/// </summary>
/// <remarks>
/// Status changes written before the event carried the Opportunity's posting id are replayed
/// with it, read from the Opportunity, through the tenant's own session as row-level security
/// requires. The outbox itself is not changed.
/// </remarks>
public sealed class FunnelOutboxReplay(FunnelConnectionString connectionString, OutboxReplay replay)
{
    public Task<int> ReplayAsync(CancellationToken cancellationToken) =>
        replay.ReplayAsync("funnel", OutboxReplay.DashboardQueue, EventsAsync(cancellationToken), cancellationToken);

    private async IAsyncEnumerable<OutboxEvent> EventsAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        List<OutboxEvent> events;
        await using (var connection = new SqlConnection(connectionString.Value))
        {
            await connection.OpenAsync(cancellationToken);
            await OutboxPublisherSession.BindAsync(connection, cancellationToken);
            events = [.. await connection.QueryAsync<OutboxEvent>(new CommandDefinition(
                "SELECT Id, TenantId, Type, Payload, OccurredAt, TraceParent, TraceState FROM funnel.Outbox ORDER BY Id",
                cancellationToken: cancellationToken))];
        }

        var postings = new Dictionary<Guid, IReadOnlyDictionary<Guid, string>>();
        foreach (var pending in events)
        {
            if (pending.Type != EventMessages.OpportunityStatusChangedType || JsonNode.Parse(pending.Payload) is not JsonObject body || body["postingId"] is not null)
            {
                yield return pending;
                continue;
            }

            if (!postings.TryGetValue(pending.TenantId, out var ofTenant))
            {
                ofTenant = await PostingsOfAsync(pending.TenantId, cancellationToken);
                postings[pending.TenantId] = ofTenant;
            }

            if (Guid.TryParse((string?)body["opportunityId"], out var opportunity) && ofTenant.TryGetValue(opportunity, out var postingId))
            {
                body["postingId"] = postingId;
                yield return pending with { Payload = body.ToJsonString() };
            }
            else
            {
                yield return pending;
            }
        }
    }

    private async Task<IReadOnlyDictionary<Guid, string>> PostingsOfAsync(Guid tenant, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(connectionString.Value);
        await connection.OpenAsync(cancellationToken);
        await TenantSession.BindAsync(connection, new TenantId(tenant), cancellationToken);
        var rows = await connection.QueryAsync<(Guid Id, string PostingId)>(new CommandDefinition(
            "SELECT Id, PostingId FROM funnel.Opportunities", cancellationToken: cancellationToken));
        return rows.ToDictionary(row => row.Id, row => row.PostingId);
    }
}
