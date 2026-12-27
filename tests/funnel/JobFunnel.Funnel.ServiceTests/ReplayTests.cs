using System.Text;
using System.Text.Json.Nodes;
using JobFunnel.Funnel.Infrastructure.Messaging;
using JobFunnel.Messaging;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using RabbitMQ.Client;
using Testcontainers.RabbitMq;

namespace JobFunnel.Funnel.ServiceTests;

/// <summary>
/// The owner re-publishes Funnel's outbox to Dashboard's replay queue (ADR 0007): every event goes,
/// as the live one was published, status changes from before the event carried the posting id
/// get it from their Opportunity, and the live exchange sees none of them.
/// </summary>
[Collection(SharedBroker.Name)]
public sealed class ReplayTests(FunnelService service, MessagingTests.Broker broker)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_replay_sends_the_outbox_to_the_replay_queue_with_the_posting_id_old_events_lack()
    {
        var tenant = Opportunities.NewTenant();
        var publishing = broker.Publishing(service);
        using var client = FunnelService.SignedInAs(tenant, publishing);
        var opportunity = await service.RegisterAsync(client);
        await using var live = await broker.ConsumeAsync();
        await FunnelApi.ChangeStatusOrFailAsync(client, opportunity, "Applied");
        var published = await live.WaitForAsync(opportunity);
        var postingId = (string?)published.Body["postingId"];
        postingId.ShouldNotBeNull();
        await WaitUntilAsync(async () => await MessagingTests.Broker.UnpublishedAsync(service, tenant) == 0);
        // As the event was written before it carried the posting id.
        await ForgetPostingIdsAsync(tenant);

        await using var connection = await new ConnectionFactory
        {
            HostName = "localhost",
            Port = broker.Port,
            UserName = RabbitMqBuilder.DefaultUsername,
            Password = RabbitMqBuilder.DefaultPassword,
        }.CreateConnectionAsync(Cancellation);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: Cancellation);
        await channel.QueueDeclareAsync(OutboxReplay.DashboardQueue, durable: true, exclusive: false, autoDelete: false, cancellationToken: Cancellation);
        await channel.QueuePurgeAsync(OutboxReplay.DashboardQueue, Cancellation);

        var replayed = await publishing.Services.GetRequiredService<FunnelOutboxReplay>().ReplayAsync(Cancellation);

        var messages = new List<(IReadOnlyBasicProperties Properties, JsonObject Body)>();
        while (await channel.BasicGetAsync(OutboxReplay.DashboardQueue, autoAck: true, Cancellation) is { } delivery)
        {
            messages.Add((delivery.BasicProperties, JsonNode.Parse(Encoding.UTF8.GetString(delivery.Body.Span))!.AsObject()));
        }

        messages.Count.ShouldBe(replayed);
        var ours = messages.Single(m => (string?)m.Body["opportunityId"] == opportunity);
        ours.Properties.MessageId.ShouldBe(published.Properties.MessageId);
        ours.Properties.Type.ShouldBe("OpportunityStatusChanged");
        ((string?)ours.Body["toStatus"]).ShouldBe("Applied");
        ((string?)ours.Body["postingId"]).ShouldBe(postingId);
        // The outbox itself is unchanged, and the live queue gets nothing again.
        (await MessagingTests.Broker.CountAsync(service, tenant, "SELECT COUNT(*) FROM funnel.Outbox WHERE JSON_VALUE(Payload, '$.postingId') IS NULL")).ShouldBe(1);
        await Should.ThrowAsync<OperationCanceledException>(() => live.WaitForAsync(opportunity, TimeSpan.FromSeconds(1)));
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

    private async Task ForgetPostingIdsAsync(Domain.Tenancy.TenantId tenant)
    {
        await using var connection = new SqlConnection(service.ConnectionString);
        await connection.OpenAsync(Cancellation);
        await using (var bind = new SqlCommand("EXEC sys.sp_set_session_context @key = N'TenantId', @value = @tenant, @read_only = 1;", connection))
        {
            bind.Parameters.AddWithValue("@tenant", tenant.Value);
            await bind.ExecuteNonQueryAsync(Cancellation);
        }

        await using var forget = new SqlCommand("UPDATE funnel.Outbox SET Payload = JSON_MODIFY(Payload, '$.postingId', NULL)", connection);
        (await forget.ExecuteNonQueryAsync(Cancellation)).ShouldBe(1);
    }
}
