using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using JobFunnel.Funnel.Domain.Opportunities;

namespace JobFunnel.Funnel.Infrastructure.Messaging;

/// <summary>
/// The events Funnel publishes, as they travel: their names, routing keys and JSON bodies.
/// </summary>
/// <remarks>
/// Every body carries the event's id, its tenant, the time it occurred and the version of the
/// aggregate after it (docs/architecture.md), so a consumer deduplicates by id and tells an
/// event that arrives late by the version.
/// </remarks>
public static class EventMessages
{
    /// <summary>
    /// The topic exchange every service publishes its domain events to.
    /// </summary>
    public const string Exchange = JobFunnel.Messaging.MessageNames.Exchange;

    public const string OpportunityStatusChangedType = "OpportunityStatusChanged";

    /// <summary>
    /// Routing keys are <c>&lt;producer&gt;.&lt;event&gt;</c>, so a consumer binds to one event or to
    /// every event of a producer.
    /// </summary>
    public const string OpportunityStatusChangedRoutingKey = "funnel.opportunity-status-changed";

    public static JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    public static string RoutingKeyFor(string type) => type switch
    {
        OpportunityStatusChangedType => OpportunityStatusChangedRoutingKey,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Funnel publishes no such event."),
    };

    internal static OutboxMessage ToOutboxMessage(OpportunityStatusChanged change)
    {
        var activity = Activity.Current;
        return new OutboxMessage
        {
            Id = change.Id,
            TenantId = change.TenantId.Value,
            Type = OpportunityStatusChangedType,
            Payload = JsonSerializer.Serialize(OpportunityStatusChangedMessage.From(change), JsonOptions),
            OccurredAt = change.OccurredAt,
            TraceParent = activity?.IdFormat == ActivityIdFormat.W3C ? activity.Id : null,
            TraceState = activity?.TraceStateString,
        };
    }
}

/// <summary>
/// The body of <c>OpportunityStatusChanged</c>.
/// </summary>
public sealed record OpportunityStatusChangedMessage(
    Guid Id,
    Guid TenantId,
    DateTimeOffset OccurredAt,
    Guid OpportunityId,
    int OpportunityVersion,
    Guid TransitionId,
    OpportunityStatus FromStatus,
    OpportunityStatus ToStatus,
    DiscardReason? DiscardReason,
    Actor Actor,
    bool VoidedEarlierTransitions,
    string PostingId)
{
    internal static OpportunityStatusChangedMessage From(OpportunityStatusChanged change) => new(
        change.Id,
        change.TenantId.Value,
        change.OccurredAt,
        change.OpportunityId,
        change.OpportunityVersion,
        change.TransitionId,
        change.FromStatus,
        change.ToStatus,
        change.DiscardReason,
        change.Actor,
        change.VoidedEarlierTransitions,
        change.PostingId);
}
