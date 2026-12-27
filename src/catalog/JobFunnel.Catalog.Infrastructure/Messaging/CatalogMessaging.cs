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

    /// <summary>
    /// The W3C trace context, in the message's headers as in HTTP's.
    /// </summary>
    public const string TraceParentHeader = JobFunnel.Messaging.MessageNames.TraceParentHeader;

    public const string TraceStateHeader = JobFunnel.Messaging.MessageNames.TraceStateHeader;

    public const string TenantHeader = JobFunnel.Messaging.MessageNames.TenantHeader;

    internal static readonly ActivitySource ActivitySource = new(ActivitySourceName);
}
