using System.Diagnostics;

namespace JobFunnel.Catalog.Infrastructure.Messaging;

/// <summary>
/// Catalog's side of the broker (ADR 0005): the names it shares with telemetry and consumers.
/// </summary>
public static class CatalogMessaging
{
    /// <summary>
    /// The source of the publisher's spans, which telemetry listens to.
    /// </summary>
    public const string ActivitySourceName = "JobFunnel.Catalog.Messaging";

    public const string TraceParentHeader = "traceparent";

    public const string TraceStateHeader = "tracestate";

    public const string TenantHeader = "tenant-id";

    internal static readonly ActivitySource ActivitySource = new(ActivitySourceName);
}
