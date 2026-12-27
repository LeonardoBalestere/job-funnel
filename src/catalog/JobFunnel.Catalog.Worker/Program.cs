using JobFunnel.Catalog.Infrastructure;
using JobFunnel.Catalog.Infrastructure.Health;
using JobFunnel.Catalog.Infrastructure.Messaging;
using JobFunnel.Catalog.Infrastructure.Telemetry;
using Serilog;
using Serilog.Formatting.Compact;

// Catalog's worker: publishes the outbox to the broker. It serves only its health checks, for the
// probes. Recataloging runs in the API, in the transaction of the curation decision that causes it.
const string ServiceName = "catalog-worker";

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSerilog(
    (services, logger) => logger
        .ReadFrom.Configuration(builder.Configuration)
        .ReadFrom.Services(services)
        .Enrich.FromLogContext()
        .WriteTo.Console(new RenderedCompactJsonFormatter())
        .WriteToCatalogTelemetry(builder.Configuration, ServiceName),
    preserveStaticLogger: true);

builder.Services.AddCatalogTelemetry(builder.Configuration, ServiceName);
builder.Services.AddCatalogInfrastructure(builder.Configuration);
builder.Services.AddCatalogIndexes();
builder.Services.AddCatalogOutboxPublisher(builder.Configuration);
builder.Services.AddCatalogHealthChecks();

var app = builder.Build();

// `replay-outbox` re-publishes the whole outbox to Dashboard's replay queue and exits; the owner runs
// it once, in the running pod, to build the first Timelines (deploy/README.md).
if (args is ["replay-outbox", ..])
{
    await app.Services.GetRequiredService<CatalogOutboxReplay>().ReplayAsync(app.Lifetime.ApplicationStopping);
    return;
}

app.MapCatalogHealthChecks();
await app.RunAsync();

/// <summary>
/// The entry point, public so the service tests can host it.
/// </summary>
public partial class Program;
