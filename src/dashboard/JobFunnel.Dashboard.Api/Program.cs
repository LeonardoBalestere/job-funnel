using JobFunnel.Dashboard.Api.Hosting;
using JobFunnel.Dashboard.Api.Messaging;
using JobFunnel.Telemetry;
using Serilog;
using Serilog.Formatting.Compact;

// Dashboard: keeps one Timeline per Opportunity and the Term Coverage from the events of Catalog
// and Funnel (docs/architecture.md). The metrics it serves join in a later release (#68); until
// then it serves only its health checks, for the probes.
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
builder.Services.AddDashboardDatabase(builder.Configuration);
builder.Services.AddDashboardMessaging(builder.Configuration);

var app = builder.Build();
app.MapDashboardHealthChecks();
await app.RunAsync();

/// <summary>
/// The entry point, public so the service tests can host it.
/// </summary>
public partial class Program;
