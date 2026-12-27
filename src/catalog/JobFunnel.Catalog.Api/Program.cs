using System.Text.Json.Serialization;
using JobFunnel.Catalog.Api.Identity;
using JobFunnel.Catalog.Api.Postings;
using JobFunnel.Catalog.Api.Tenancy;
using JobFunnel.Catalog.Application.Postings;
using JobFunnel.Catalog.Application.Tenancy;
using JobFunnel.Catalog.Infrastructure;
using JobFunnel.Catalog.Infrastructure.Health;
using JobFunnel.Catalog.Infrastructure.Telemetry;
using Serilog;
using Serilog.Formatting.Compact;

const string ServiceName = "catalog-api";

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
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ITenantContext, RequestTenantContext>();
builder.Services.AddOwnerSignIn(builder.Configuration, builder.Environment);
builder.Services.AddPersonalSiteCors(builder.Configuration);
builder.Services.AddCatalogInfrastructure(builder.Configuration);
builder.Services.AddCatalogIndexes();
builder.Services.AddScoped<RegisterJobPostingHandler>();
builder.Services.AddCatalogHealthChecks();
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
    options.SerializerOptions.NumberHandling = JsonNumberHandling.Strict;
});
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi("v1", options => options.AddDocumentTransformer((document, _, _) =>
{
    document.Info.Title = "Job Funnel: Catalog API";
    document.Info.Version = "v1";
    document.Info.Description = "Every job posting enters here. Only the owner registers postings; the demonstration is read-only.";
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

app.MapCatalogHealthChecks();
app.MapOpenApi();
app.MapGroup("/v1").MapPostingEndpoints();

await app.RunAsync();

/// <summary>
/// The entry point, public so the service tests can host it.
/// </summary>
public partial class Program;
