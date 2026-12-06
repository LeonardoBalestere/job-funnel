namespace JobFunnel.Funnel.Domain.Opportunities;

/// <summary>
/// A change of an Opportunity's Status, with its date and who made it.
/// </summary>
public sealed class Transition
{
    internal Transition(OpportunityStatus fromStatus, OpportunityStatus toStatus, DiscardReason? discardReason, DateTimeOffset occurredAt, Actor actor)
    {
        Id = Guid.CreateVersion7(occurredAt);
        FromStatus = fromStatus;
        ToStatus = toStatus;
        DiscardReason = discardReason;
        OccurredAt = occurredAt;
        Actor = actor;
    }

    // For the persistence layer.
    private Transition()
    {
    }

    public Guid Id { get; private set; }

    public OpportunityStatus FromStatus { get; private set; }

    public OpportunityStatus ToStatus { get; private set; }

    public DiscardReason? DiscardReason { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }

    public Actor Actor { get; private set; }

    /// <summary>
    /// True when a later Correction undid this Transition.
    /// </summary>
    public bool Voided { get; private set; }

    internal void Void() => Voided = true;
}
