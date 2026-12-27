using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Serilog;
using Serilog.Sinks.OpenTelemetry;

namespace JobFunnel.Telemetry;

/// <summary>
/// The traces, metrics and logs of a service's process, in OpenTelemetry. They are always
/// collected; they leave the process only when <see cref="EndpointKey"/> names an OTLP receiver,
/// which in the cluster is Grafana Alloy (deploy/environments/single-node/alloy.yaml), and from
/// there Grafana Cloud.
/// </summary>
/// <remarks>
/// The settings are OpenTelemetry's own environment variables, read through configuration:
/// <see cref="EndpointKey"/> and <see cref="ResourceAttributesKey"/>. Logs stay Serilog's: each
/// line carries the trace and span of the request that wrote it, on the console as on OTLP.
/// </remarks>
public static class ServiceTelemetry
{
    public const string EndpointKey = "OTEL_EXPORTER_OTLP_ENDPOINT";
    public const string ResourceAttributesKey = "OTEL_RESOURCE_ATTRIBUTES";

    // Probes ask for these every few seconds and the OpenAPI document is static: traced, they would
    // be most of the traces and none of the interest. Their metrics are still recorded.
    private static readonly PathString[] UntracedPaths = ["/health", "/openapi"];

    /// <summary>
    /// Collects the process's requests, outgoing calls, runtime and broker consumers, the spans of
    /// <paramref name="activitySourceName"/>, and whatever <paramref name="tracing"/> and
    /// <paramref name="metrics"/> add.
    /// </summary>
    public static IServiceCollection AddServiceTelemetry(
        this IServiceCollection services,
        IConfiguration configuration,
        string serviceName,
        string activitySourceName,
        Action<TracerProviderBuilder>? tracing = null,
        Action<MeterProviderBuilder>? metrics = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var telemetry = services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(serviceName))
            .WithTracing(builder =>
            {
                builder
                    .AddAspNetCoreInstrumentation(options =>
                    {
                        options.Filter = IsTraced;
                        options.RecordException = true;
                    })
                    .AddHttpClientInstrumentation()
                    .AddSource(activitySourceName);
                tracing?.Invoke(builder);
            })
            .WithMetrics(builder =>
            {
                builder
                    .AddMeter(JobFunnel.Messaging.RetryingConsumer.MeterName)
                    .AddAspNetCoreInstrumentation()
                    .AddHttpClientInstrumentation()
                    .AddRuntimeInstrumentation();
                metrics?.Invoke(builder);
            });

        if (!string.IsNullOrWhiteSpace(configuration[EndpointKey]))
        {
            // One OTLP exporter for traces and metrics, configured by the OTEL_ variables.
            telemetry.UseOtlpExporter();
        }

        return services;
    }

    /// <summary>
    /// Sends every log event over OTLP too, when the service exports its telemetry.
    /// </summary>
    public static LoggerConfiguration WriteToServiceTelemetry(this LoggerConfiguration logger, IConfiguration configuration, string serviceName)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(configuration);
        var endpoint = configuration[EndpointKey];
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            return logger;
        }

        return logger.WriteTo.OpenTelemetry(options =>
        {
            options.Endpoint = endpoint;
            options.Protocol = OtlpProtocol.Grpc;
            options.ResourceAttributes = ResourceAttributes(configuration[ResourceAttributesKey], serviceName);
        });
    }

    public static bool IsTraced(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return !UntracedPaths.Any(path => context.Request.Path.StartsWithSegments(path));
    }

    // OTEL_RESOURCE_ATTRIBUTES is key=value pairs separated by commas, as the specification has it.
    private static Dictionary<string, object> ResourceAttributes(string? configured, string serviceName)
    {
        var attributes = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var pair in (configured ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = pair.IndexOf('=', StringComparison.Ordinal);
            if (separator > 0)
            {
                attributes[pair[..separator].Trim()] = pair[(separator + 1)..].Trim();
            }
        }

        attributes["service.name"] = serviceName;
        return attributes;
    }
}
