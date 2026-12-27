using JobFunnel.Dashboard.Api.Persistence;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using MongoDB.Bson;
using MongoDB.Driver;

namespace JobFunnel.Dashboard.Api.Hosting;

/// <summary>
/// What the Dashboard process needs around its rules: its database, and its probes,
/// as Catalog's processes have them.
/// </summary>
public static class DashboardHosting
{
    public const string ConnectionStringName = "Dashboard";
    public const string HealthPath = "/health";
    public const string LivenessPath = "/health/live";
    public const string ReadinessPath = "/health/ready";
    private const string ReadinessTag = "ready";

    public static IServiceCollection AddDashboardDatabase(this IServiceCollection services, IConfiguration configuration)
    {
        // Read when first needed, so the host builds without a database, as build-time tooling does.
        services.AddSingleton<IMongoClient>(_ => new MongoClient(
            configuration.GetConnectionString(ConnectionStringName)
            ?? throw new InvalidOperationException($"The ConnectionStrings:{ConnectionStringName} setting is required.")));
        services.AddSingleton<DashboardDatabase>();
        services.AddSingleton<TimelineStore>();
        services.AddSingleton(TimeProvider.System);
        // The build-time OpenAPI generation builds the host with no database: the indexes wait for a real start.
        if (System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name != "GetDocument.Insider")
        {
            services.AddHostedService<IndexCreation>();
        }

        services.AddHealthChecks()
            .AddCheck<MongoDbHealthCheck>("mongodb", timeout: TimeSpan.FromSeconds(2), tags: [ReadinessTag]);
        return services;
    }

    public static IEndpointRouteBuilder MapDashboardHealthChecks(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapHealthChecks(HealthPath);
        endpoints.MapHealthChecks(LivenessPath, new HealthCheckOptions { Predicate = _ => false });
        endpoints.MapHealthChecks(ReadinessPath, new HealthCheckOptions { Predicate = registration => registration.Tags.Contains(ReadinessTag) });
        return endpoints;
    }

    private sealed class IndexCreation(DashboardDatabase database) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken) => database.EnsureIndexesAsync(cancellationToken);

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>
    /// Ready only while MongoDB answers.
    /// </summary>
    private sealed class MongoDbHealthCheck(DashboardDatabase database) : IHealthCheck
    {
        public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
        {
            try
            {
                await database.Client.GetDatabase(DashboardDatabase.DatabaseName)
                    .RunCommandAsync<BsonDocument>(new BsonDocument("ping", 1), cancellationToken: cancellationToken);
                return HealthCheckResult.Healthy();
            }
            catch (Exception exception) when (exception is MongoException or TimeoutException)
            {
                return HealthCheckResult.Unhealthy("MongoDB does not answer.");
            }
        }
    }
}
