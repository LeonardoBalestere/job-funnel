using JobFunnel.Catalog.Infrastructure.Messaging;
using JobFunnel.Telemetry;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace JobFunnel.Catalog.Infrastructure.Telemetry;

/// <summary>
/// The traces, metrics and logs of Catalog's API and worker: every service's
/// (<see cref="ServiceTelemetry"/>), with Catalog's messaging spans.
/// </summary>
public static class CatalogTelemetry
{
    public static IServiceCollection AddCatalogTelemetry(this IServiceCollection services, IConfiguration configuration, string serviceName) =>
        services.AddServiceTelemetry(configuration, serviceName, CatalogMessaging.ActivitySourceName);

    public static LoggerConfiguration WriteToCatalogTelemetry(this LoggerConfiguration logger, IConfiguration configuration, string serviceName) =>
        logger.WriteToServiceTelemetry(configuration, serviceName);
}
