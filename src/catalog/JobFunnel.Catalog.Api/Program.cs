using System.Text.Json.Serialization;
using JobFunnel.Catalog.Api.Duplicates;
using JobFunnel.Catalog.Api.Ingestion;
using JobFunnel.Catalog.Api.Postings;
using JobFunnel.Catalog.Api.Taxonomy;
using JobFunnel.Catalog.Api.Tenancy;
using JobFunnel.Catalog.Application.Duplicates;
using JobFunnel.Catalog.Application.Ingestion;
using JobFunnel.Catalog.Application.Postings;
using JobFunnel.Catalog.Application.Taxonomy;
using JobFunnel.Catalog.Application.Tenancy;
using JobFunnel.Catalog.Infrastructure;
using JobFunnel.Catalog.Infrastructure.Health;
using JobFunnel.Catalog.Infrastructure.Telemetry;
using JobFunnel.Hosting;
using OpenTelemetry.Metrics;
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

builder.Services.AddCatalogTelemetry(builder.Configuration, ServiceName)
    .ConfigureOpenTelemetryMeterProvider(metrics => metrics.AddMeter(IngestionMetrics.MeterName));
builder.Services.AddHttpContextAccessor();
builder.Services.AddIngressForwardedHeaders();
builder.Services.AddScoped<ITenantContext, RequestTenantContext>();
builder.Services.AddOwnerSignIn(builder.Configuration, builder.Environment)
    .AddIngestionSignIn(builder.Configuration, builder.Environment);
builder.Services.AddPersonalSiteCors(builder.Configuration);
builder.Services.AddCatalogInfrastructure(builder.Configuration);
// The build-time OpenAPI generation builds the host with no database: the indexes wait for a real start.
if (System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name != "GetDocument.Insider")
{
    builder.Services.AddCatalogIndexes();
}

builder.Services.AddScoped<RegisterJobPostingHandler>();
builder.Services.AddScoped<ListDuplicateCandidatesHandler>();
builder.Services.AddScoped<DecideDuplicateCandidateHandler>();
builder.Services.AddSingleton(builder.Configuration.GetSection(IngestionOptions.Section).Get<IngestionOptions>() ?? new IngestionOptions());
builder.Services.AddScoped<SubmitPostingsHandler>();
builder.Services.AddScoped<SuggestMappingsHandler>();
builder.Services.AddScoped<CurationHandler>();
builder.Services.AddMcpServer(options => options.ServerInfo = new() { Name = "job-funnel-catalog", Version = "1" })
    .WithHttpTransport(options => options.Stateless = true)
    .WithTools<IngestionTools>(IngestionJson.Options);
builder.Services.AddCatalogHealthChecks();
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
    options.SerializerOptions.Converters.Add(new SubmittedTermConverter());
    options.SerializerOptions.NumberHandling = JsonNumberHandling.Strict;
});
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi("v1", options => options.AddSchemaTransformer(SubmittedTermConverter.DescribeAsync).AddDocumentTransformer((document, _, _) =>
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
// Serves the protected resource metadata, and authenticates the MCP server's calls.
app.UseAuthentication();
// Only the API acts for a tenant; the health checks and the OpenAPI document do not.
app.UseWhen(
    context => context.Request.Path.StartsWithSegments("/v1"),
    api => api.UseMiddleware<TenantResolution>());

app.UseAuthorization();
app.UseWhen(
    context => context.Request.Path.StartsWithSegments(IngestionJson.Path),
    mcp => mcp.UseMiddleware<IngestionTenant>());

app.MapCatalogHealthChecks();
app.MapOpenApi();
app.MapGroup("/v1").MapPostingEndpoints().MapDuplicateCandidateEndpoints().MapTaxonomyEndpoints();
app.MapMcp(IngestionJson.Path).RequireAuthorization(IngestionSignIn.Policy);

await app.RunAsync();

/// <summary>
/// The entry point, public so the service tests can host it.
/// </summary>
public partial class Program;
