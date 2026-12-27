using System.Text.Json.Serialization;
using JobFunnel.Funnel.Api.Health;
using JobFunnel.Funnel.Api.Identity;
using JobFunnel.Funnel.Api.Live;
using JobFunnel.Funnel.Api.OpenApi;
using JobFunnel.Funnel.Api.Opportunities;
using JobFunnel.Funnel.Api.Reminders;
using JobFunnel.Funnel.Api.Telemetry;
using JobFunnel.Funnel.Api.Tenancy;
using JobFunnel.Funnel.Application.Opportunities;
using JobFunnel.Funnel.Application.Reminders;
using JobFunnel.Funnel.Application.Tenancy;
using JobFunnel.Funnel.Infrastructure;
using JobFunnel.Funnel.Infrastructure.Messaging;
using JobFunnel.Funnel.Infrastructure.Persistence;
using JobFunnel.Hosting;
using Serilog;
using Serilog.Formatting.Compact;

var builder = WebApplication.CreateBuilder(args);

// The logger lives in the container rather than in the static Log.Logger, so each host has its own.
builder.Services.AddSerilog(
    (services, logger) => logger
        .ReadFrom.Configuration(builder.Configuration)
        .ReadFrom.Services(services)
        .Enrich.FromLogContext()
        .WriteTo.Console(new RenderedCompactJsonFormatter())
        .WriteToFunnelTelemetry(builder.Configuration),
    preserveStaticLogger: true);

builder.Services.AddFunnelTelemetry(builder.Configuration);
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<TenantScope>();
builder.Services.AddScoped<ITenantContext>(provider => provider.GetRequiredService<TenantScope>());
builder.Services.AddOwnerSignIn(
    builder.Configuration,
    builder.Environment,
    DevelopmentSignIn.IsEnabled(builder.Configuration, builder.Environment)
        ? (DevelopmentSignIn.Issuer, DevelopmentSignIn.SigningKey)
        : null)
    .AddReminderClient(builder.Configuration, builder.Environment);
builder.Services.AddPersonalSiteCors(builder.Configuration);
builder.Services.AddDemonstrationRateLimit(builder.Configuration);
builder.Services.AddFunnelInfrastructure(builder.Configuration);
builder.Services.AddLiveBoards();
builder.Services.AddFunnelMessaging(builder.Configuration);
builder.Services.AddScoped<RegisterPostingHandler>();
builder.Services.AddScoped<ReplaceNotesHandler>();
builder.Services.AddScoped<ChangeStatusHandler>();
builder.Services.AddScoped<RecordFollowUpHandler>();
builder.Services.AddScoped<ReadReminderSettingsHandler>();
builder.Services.AddScoped<ChangeReminderSettingsHandler>();
builder.Services.AddScoped<ProcessDeadlinesHandler>();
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

// `replay-outbox` re-publishes the whole outbox to Dashboard's replay queue and exits; the owner runs
// it once, in the running pod, to build the first Timelines (deploy/README.md).
if (args is ["replay-outbox", ..])
{
    await app.Services.GetRequiredService<FunnelOutboxReplay>().ReplayAsync(app.Lifetime.ApplicationStopping);
    return;
}

app.UseForwardedHeaders();
app.UseSerilogRequestLogging(options => options.Logger = app.Services.GetRequiredService<Serilog.ILogger>());
app.UseCors();
// Only the API acts for a tenant; the health checks and the OpenAPI document do not.
app.UseWhen(
    context => context.Request.Path.StartsWithSegments("/v1"),
    api =>
    {
        // The Reminders function's own token, on its two calls (ADR 0012); every other request,
        // including its token on any other call, is resolved as usual.
        api.UseMiddleware<ReminderClientResolution>();
        api.UseWhen(
            context => context.Features.Get<TenantFeature>() is null,
            resolution => resolution.UseMiddleware<TenantResolution>());
    });
app.UseRateLimiter();
app.UseWebSockets();

app.MapFunnelHealthChecks();
app.MapOpenApi();
var v1 = app.MapGroup("/v1");
v1.MapOpportunityEndpoints();
v1.MapReminderSettingsEndpoints();
app.MapLiveBoards();
if (DevelopmentSignIn.IsEnabled(app.Configuration, app.Environment))
{
    app.MapDevelopmentSignIn(app.Configuration);
}

await app.RunAsync();
