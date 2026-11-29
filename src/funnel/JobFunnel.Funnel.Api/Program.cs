using System.Text.Json.Serialization;
using JobFunnel.Funnel.Api.Health;
using JobFunnel.Funnel.Api.OpenApi;
using JobFunnel.Funnel.Api.Opportunities;
using JobFunnel.Funnel.Api.Tenancy;
using JobFunnel.Funnel.Application.Tenancy;
using JobFunnel.Funnel.Infrastructure;
using JobFunnel.Funnel.Infrastructure.Persistence;
using Serilog;
using Serilog.Formatting.Compact;

var builder = WebApplication.CreateBuilder(args);

// The logger lives in the container rather than in the static Log.Logger, so each host has its own.
builder.Services.AddSerilog(
    (services, logger) => logger
        .ReadFrom.Configuration(builder.Configuration)
        .ReadFrom.Services(services)
        .Enrich.FromLogContext()
        .WriteTo.Console(new RenderedCompactJsonFormatter()),
    preserveStaticLogger: true);

builder.Services.AddScoped<ITenantContext, RequestTenantContext>();
builder.Services.AddFunnelInfrastructure(builder.Configuration);
builder.Services.AddFunnelHealthChecks();
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
    // Numbers are numbers, so the OpenAPI contract types them as such.
    options.SerializerOptions.NumberHandling = JsonNumberHandling.Strict;
});
builder.Services.AddProblemDetails();
builder.Services.AddFunnelOpenApi();

var app = builder.Build();

// `migrate` brings the database to the current schema, seeds the demonstration tenant and exits.
// The deployment runs it as a step of its own before the new version starts; serving never migrates.
if (args is ["migrate", ..])
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<FunnelDatabase>().MigrateAsync(app.Lifetime.ApplicationStopping);
    return;
}

app.UseSerilogRequestLogging(options => options.Logger = app.Services.GetRequiredService<Serilog.ILogger>());

app.MapFunnelHealthChecks();
app.MapOpenApi();
app.MapGroup("/v1").MapOpportunityEndpoints();

await app.RunAsync();
