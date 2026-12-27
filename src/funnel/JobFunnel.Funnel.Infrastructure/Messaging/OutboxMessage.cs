namespace JobFunnel.Funnel.Infrastructure.Messaging;

/// <summary>
/// One event in Funnel's outbox, written in the same transaction as the change it describes and
/// kept after it is published: the outbox is the permanent event log (ADR 0007).
/// </summary>
internal sealed class OutboxMessage
{
    public const int MaxTypeLength = 64;
    public const int MaxTraceParentLength = 55;
    public const int MaxTraceStateLength = 512;

    /// <summary>
    /// The event's id, which is also the message's id on the broker. Version 7, so it sorts by
    /// the time the event occurred.
    /// </summary>
    public Guid Id { get; init; }

    public Guid TenantId { get; init; }

    /// <summary>
    /// The event's name, such as <c>OpportunityStatusChanged</c>.
    /// </summary>
    public string Type { get; init; } = "";

    /// <summary>
    /// The event as it is published: JSON (<see cref="EventMessages"/>).
    /// </summary>
    public string Payload { get; init; } = "";

    public DateTimeOffset OccurredAt { get; init; }

    /// <summary>
    /// The W3C trace context of the request that wrote the event, so its publication continues
    /// that trace.
    /// </summary>
    public string? TraceParent { get; init; }

    public string? TraceState { get; init; }

    /// <summary>
    /// When the broker confirmed the event; empty until then.
    /// </summary>
    public DateTimeOffset? PublishedAt { get; set; }
}
