using System.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace JobFunnel.Funnel.Infrastructure.Messaging;

/// <summary>
/// Funnel's side of the broker (ADR 0005): the outbox publisher, the consumer of Catalog's
/// <c>PostingCataloged</c>, and the names they share with telemetry and with other services.
/// </summary>
public static class FunnelMessaging
{
    /// <summary>
    /// The source of the publisher's spans, which telemetry listens to.
    /// </summary>
    public const string ActivitySourceName = "JobFunnel.Funnel.Messaging";

    /// <summary>
    /// The W3C trace context, in the message's headers as in HTTP's.
    /// </summary>
    public const string TraceParentHeader = "traceparent";

    public const string TraceStateHeader = "tracestate";

    public const string TenantHeader = "tenant-id";

    internal static readonly ActivitySource ActivitySource = new(ActivitySourceName);

    /// <summary>
    /// Publishes the outbox and consumes <c>PostingCataloged</c> when the configuration names a
    /// broker (<see cref="RabbitMqOptions"/>). The consumer needs the host's
    /// <see cref="Application.Tenancy.TenantScope"/> and <see cref="Application.Opportunities.RegisterPostingHandler"/>.
    /// </summary>
    public static IServiceCollection AddFunnelMessaging(this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection(RabbitMqOptions.Section);
        services.Configure<RabbitMqOptions>(section);
        if (!string.IsNullOrWhiteSpace(section[nameof(RabbitMqOptions.Host)]))
        {
            services.AddHostedService<OutboxPublisher>();
            services.AddSingleton<PostingCatalogedProcessor>();
            services.AddHostedService<PostingCatalogedConsumer>();
        }

        return services;
    }
}
