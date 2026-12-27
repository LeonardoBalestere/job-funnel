namespace JobFunnel.Messaging;

/// <summary>
/// The names every service uses on the broker.
/// </summary>
public static class MessageNames
{
    /// <summary>
    /// The topic exchange every service publishes its domain events to. Routing keys are
    /// <c>&lt;producer&gt;.&lt;event&gt;</c>, so a consumer binds to one event or to every event of a
    /// producer.
    /// </summary>
    public const string Exchange = "job-funnel.events";

    /// <summary>
    /// The W3C trace context, in the message's headers as in HTTP's.
    /// </summary>
    public const string TraceParentHeader = "traceparent";

    public const string TraceStateHeader = "tracestate";

    public const string TenantHeader = "tenant-id";
}
