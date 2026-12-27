using JobFunnel.Funnel.Infrastructure.Messaging;
using JobFunnel.Telemetry;
using OpenTelemetry.Trace;
using Serilog;

namespace JobFunnel.Funnel.Api.Telemetry;

/// <summary>
/// Funnel's traces, metrics and logs: every service's (<see cref="ServiceTelemetry"/>), with its
/// SQL Server calls and its messaging spans.
/// </summary>
internal static class FunnelTelemetry
{
    public const string ServiceName = "funnel-api";

    public static IServiceCollection AddFunnelTelemetry(this IServiceCollection services, IConfiguration configuration) =>
        services.AddServiceTelemetry(
            configuration,
            ServiceName,
            FunnelMessaging.ActivitySourceName,
            tracing => tracing.AddSqlClientInstrumentation(options => options.RecordException = true));

    public static LoggerConfiguration WriteToFunnelTelemetry(this LoggerConfiguration logger, IConfiguration configuration) =>
        logger.WriteToServiceTelemetry(configuration, ServiceName);
}
