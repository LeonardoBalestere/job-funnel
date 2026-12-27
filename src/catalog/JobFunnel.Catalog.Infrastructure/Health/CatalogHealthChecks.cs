using JobFunnel.Catalog.Infrastructure.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using MongoDB.Bson;
using MongoDB.Driver;

namespace JobFunnel.Catalog.Infrastructure.Health;

/// <summary>
/// Liveness and readiness endpoints for the Kubernetes probes of both of Catalog's processes, and
/// the overall health. Readiness runs the checks tagged <see cref="ReadinessTag"/>: MongoDB's.
/// </summary>
public static class CatalogHealthChecks
{
    public const string HealthPath = "/health";
    public const string LivenessPath = "/health/live";
    public const string ReadinessPath = "/health/ready";
    public const string ReadinessTag = "ready";

    public static IServiceCollection AddCatalogHealthChecks(this IServiceCollection services)
    {
        services.AddHealthChecks()
            .AddCheck<MongoDbHealthCheck>("mongodb", timeout: TimeSpan.FromSeconds(2), tags: [ReadinessTag]);
        return services;
    }

    public static IEndpointRouteBuilder MapCatalogHealthChecks(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapHealthChecks(HealthPath);
        endpoints.MapHealthChecks(LivenessPath, new HealthCheckOptions { Predicate = _ => false });
        endpoints.MapHealthChecks(ReadinessPath, new HealthCheckOptions { Predicate = registration => registration.Tags.Contains(ReadinessTag) });
        return endpoints;
    }

    /// <summary>
    /// Ready only while MongoDB answers.
    /// </summary>
    private sealed class MongoDbHealthCheck(CatalogDatabase database) : IHealthCheck
    {
        public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
        {
            try
            {
                await database.Client.GetDatabase(CatalogDatabase.DatabaseName)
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
