using JobFunnel.Catalog.Application.Duplicates;
using JobFunnel.Catalog.Application.Ingestion;
using JobFunnel.Catalog.Application.Postings;
using JobFunnel.Catalog.Application.Taxonomy;
using JobFunnel.Catalog.Infrastructure.Messaging;
using JobFunnel.Catalog.Infrastructure.Persistence;
using JobFunnel.Messaging;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MongoDB.Driver;

namespace JobFunnel.Catalog.Infrastructure;

public static class DependencyInjection
{
    public const string ConnectionStringName = "Catalog";

    /// <summary>
    /// Catalog's data access, for both of its processes. The caller registers the
    /// <see cref="Application.Tenancy.ITenantContext"/> each scope acts for.
    /// </summary>
    public static IServiceCollection AddCatalogInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        // Read when first needed, so the host can be built without a database, as the build-time
        // OpenAPI generation does.
        services.AddSingleton<IMongoClient>(_ => new MongoClient(
            configuration.GetConnectionString(ConnectionStringName)
            ?? throw new InvalidOperationException($"The ConnectionStrings:{ConnectionStringName} setting is required.")));
        services.AddSingleton<CatalogDatabase>();
        services.AddScoped<IJobPostingRepository, JobPostingRepository>();
        services.AddScoped<IDuplicateCandidateRepository, DuplicateCandidateRepository>();
        services.AddScoped<ITaxonomyRepository, TaxonomyRepository>();
        services.AddScoped<ICurationRepository, CurationRepository>();
        services.AddScoped<IIngestionQuota, IngestionQuota>();
        services.AddSingleton(TimeProvider.System);
        return services;
    }

    /// <summary>
    /// The worker's outbox publisher, when the configuration names a broker.
    /// </summary>
    public static IServiceCollection AddCatalogOutboxPublisher(this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection(RabbitMqOptions.Section);
        services.Configure<RabbitMqOptions>(section);
        if (!string.IsNullOrWhiteSpace(section[nameof(RabbitMqOptions.Host)]))
        {
            services.AddHostedService<OutboxPublisher>();
            services.AddSingleton<OutboxReplay>();
            services.AddSingleton<CatalogOutboxReplay>();
        }

        return services;
    }

    /// <summary>
    /// Creates the database's indexes as the host starts, before it serves anything.
    /// </summary>
    public static IServiceCollection AddCatalogIndexes(this IServiceCollection services) =>
        services.AddHostedService<IndexCreation>();

    private sealed class IndexCreation(CatalogDatabase database) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken) => database.EnsureIndexesAsync(cancellationToken);

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
