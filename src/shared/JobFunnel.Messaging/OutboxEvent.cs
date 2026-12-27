namespace JobFunnel.Messaging;

/// <summary>
/// An event in a service's outbox, as the publisher sends it: its JSON body, with the trace context
/// of the request that wrote it.
/// </summary>
public sealed record OutboxEvent(
    Guid Id,
    Guid TenantId,
    string Type,
    string Payload,
    DateTimeOffset OccurredAt,
    string? TraceParent,
    string? TraceState);
