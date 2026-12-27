using System.Diagnostics;
using JobFunnel.Messaging;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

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
    public const string TraceParentHeader = JobFunnel.Messaging.MessageNames.TraceParentHeader;

    public const string TraceStateHeader = JobFunnel.Messaging.MessageNames.TraceStateHeader;

    public const string TenantHeader = JobFunnel.Messaging.MessageNames.TenantHeader;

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
            services.TryAddSingleton<Application.Opportunities.IOpportunityFeed, Application.Opportunities.SilentOpportunityFeed>();
            services.AddScoped<Application.Opportunities.RecatalogPostingHandler>();
            services.AddHostedService<PostingCatalogedConsumer>();
            services.AddSingleton<OutboxReplay>();
            services.AddSingleton<FunnelOutboxReplay>();
        }

        return services;
    }
}
