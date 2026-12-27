using JobFunnel.Funnel.Application.Opportunities;
using JobFunnel.Funnel.Application.Reminders;
using JobFunnel.Funnel.Application.Tenancy;
using JobFunnel.Funnel.Infrastructure.Persistence;
using JobFunnel.Funnel.Infrastructure.Queries;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace JobFunnel.Funnel.Infrastructure;

public static class DependencyInjection
{
    public const string ConnectionStringName = "Funnel";

    /// <summary>
    /// Funnel's data access. The caller registers the <see cref="ITenantContext"/> that decides
    /// which tenant each scope acts for.
    /// </summary>
    public static IServiceCollection AddFunnelInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        // Read when first needed, so the host can be built without a database, as the build-time
        // OpenAPI generation does.
        services.AddSingleton(_ => new FunnelConnectionString(
            configuration.GetConnectionString(ConnectionStringName)
            ?? throw new InvalidOperationException($"The ConnectionStrings:{ConnectionStringName} setting is required.")));

        services.AddDbContext<FunnelDbContext>((provider, options) => FunnelDatabase.Configure(
            options,
            provider.GetRequiredService<FunnelConnectionString>().Value,
            provider.GetRequiredService<ITenantContext>()));

        services.AddScoped<IOpportunityQueries, OpportunityQueries>();
        services.AddScoped<IOpportunityRepository, OpportunityRepository>();
        services.AddScoped<IReminderSettingsRepository, ReminderSettingsRepository>();
        services.AddTransient<FunnelDatabase>();
        services.AddSingleton(TimeProvider.System);
        return services;
    }
}
