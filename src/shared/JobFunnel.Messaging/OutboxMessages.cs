using System.Diagnostics;
using System.Text;
using RabbitMQ.Client;

namespace JobFunnel.Messaging;

/// <summary>
/// An outbox event as a message on the broker, the same whether it is published or replayed.
/// </summary>
public static class OutboxMessages
{
    /// <summary>
    /// Persistent JSON, with the event's id, type and time, the tenant, and the trace context of
    /// <paramref name="activity"/>, or else of the request that wrote the event.
    /// </summary>
    public static BasicProperties PropertiesOf(OutboxEvent pending, string serviceName, Activity? activity)
    {
        ArgumentNullException.ThrowIfNull(pending);
        var headers = new Dictionary<string, object?> { [MessageNames.TenantHeader] = pending.TenantId.ToString() };
        var traceParent = activity?.Id ?? pending.TraceParent;
        if (traceParent is not null)
        {
            headers[MessageNames.TraceParentHeader] = traceParent;
            var traceState = activity is null ? pending.TraceState : activity.TraceStateString;
            if (!string.IsNullOrEmpty(traceState))
            {
                headers[MessageNames.TraceStateHeader] = traceState;
            }
        }

        return new BasicProperties
        {
            MessageId = pending.Id.ToString(),
            Type = pending.Type,
            ContentType = "application/json",
            ContentEncoding = "utf-8",
            DeliveryMode = DeliveryModes.Persistent,
            Timestamp = new AmqpTimestamp(pending.OccurredAt.ToUnixTimeSeconds()),
            AppId = serviceName,
            Headers = headers,
        };
    }

    public static byte[] BodyOf(OutboxEvent pending)
    {
        ArgumentNullException.ThrowIfNull(pending);
        return Encoding.UTF8.GetBytes(pending.Payload);
    }
}
