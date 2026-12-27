using System.Text.Json.Serialization;
using JobFunnel.Dashboard.Api.Hosting;
using JobFunnel.Dashboard.Api.Messaging;
using JobFunnel.Dashboard.Api.Metrics;
using JobFunnel.Dashboard.Api.Tenancy;
using JobFunnel.Telemetry;
using Serilog;
using Serilog.Formatting.Compact;

// Dashboard: keeps one Timeline per Opportunity and the Term Coverage from the events of Catalog
// and Funnel, and serves the metrics computed over them (docs/architecture.md).
const string ServiceName = "dashboard-api";

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSerilog(
    (services, logger) => logger
        .ReadFrom.Configuration(builder.Configuration)
        .ReadFrom.Services(services)
        .Enrich.FromLogContext()
        .WriteTo.Console(new RenderedCompactJsonFormatter())
        .WriteToServiceTelemetry(builder.Configuration, ServiceName),
    preserveStaticLogger: true);

builder.Services.AddServiceTelemetry(builder.Configuration, ServiceName, DashboardMessaging.ActivitySourceName);
builder.Services.AddDashboardTenancy(builder.Configuration, builder.Environment);
builder.Services.AddDashboardDatabase(builder.Configuration);
builder.Services.AddSummaryCache(builder.Configuration);
builder.Services.AddDashboardMessaging(builder.Configuration);
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
    options.SerializerOptions.NumberHandling = JsonNumberHandling.Strict;
});
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi("v1", options => options.AddDocumentTransformer((document, _, _) =>
{
    document.Info.Title = "Job Funnel: Dashboard API";
    document.Info.Version = "v1";
    document.Info.Description = "The metrics of the job search, from what happened in Catalog and Funnel. The demonstration is public and rate-limited.";
    return Task.CompletedTask;
}));

var app = builder.Build();

app.UseForwardedHeaders();
app.UseSerilogRequestLogging(options => options.Logger = app.Services.GetRequiredService<Serilog.ILogger>());
app.UseCors();
// Only the API acts for a tenant; the health checks and the OpenAPI document do not.
app.UseWhen(
    context => context.Request.Path.StartsWithSegments("/v1"),
    api => api.UseMiddleware<TenantResolution>());
app.UseRateLimiter();

app.MapDashboardHealthChecks();
app.MapOpenApi();
app.MapGroup("/v1").MapDashboardEndpoints();

await app.RunAsync();

/// <summary>
/// The entry point, public so the service tests can host it.
/// </summary>
public partial class Program;
