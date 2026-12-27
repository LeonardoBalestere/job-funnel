namespace JobFunnel.Funnel.Infrastructure.Messaging;

/// <summary>
/// An event Funnel has consumed, written in the same transaction as the event's effect, so a
/// redelivered event is recognised by its id and changes nothing (docs/architecture.md).
/// </summary>
internal sealed class ProcessedEvent
{
    public const int MaxTypeLength = 64;

    /// <summary>
    /// The event's id, as its producer gave it.
    /// </summary>
    public Guid Id { get; init; }

    public Guid TenantId { get; init; }

    /// <summary>
    /// The event's name, such as <c>PostingCataloged</c>.
    /// </summary>
    public string Type { get; init; } = "";

    public DateTimeOffset ProcessedAt { get; init; }
}
