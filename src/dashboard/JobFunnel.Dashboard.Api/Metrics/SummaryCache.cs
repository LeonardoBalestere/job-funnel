using StackExchange.Redis;

namespace JobFunnel.Dashboard.Api.Metrics;

/// <summary>
/// The computed summaries, in Redis (ADR 0006), per tenant and filter. Each tenant has a
/// generation, part of every key; an event for the tenant moves it on, so every summary computed
/// before is no longer found, and expires. Redis is only a cache: when it does not answer, every
/// read misses and every write is dropped, and the summary is computed from MongoDB.
/// </summary>
public sealed partial class SummaryCache(IConnectionMultiplexer? redis, ILogger<SummaryCache> logger)
{
    public const string ConnectionStringName = "Redis";

    /// <summary>
    /// How long a summary is kept. An invalidation lost while Redis was unreachable is outlived by
    /// at most this.
    /// </summary>
    public static readonly TimeSpan TimeToLive = TimeSpan.FromMinutes(10);

    public async Task<string?> GetAsync(Guid tenantId, string filter)
    {
        if (redis is null)
        {
            return null;
        }

        try
        {
            var database = redis.GetDatabase();
            var generation = await database.StringGetAsync(GenerationKey(tenantId));
            var cached = await database.StringGetAsync(SummaryKey(tenantId, generation, filter));
            return cached.HasValue ? cached.ToString() : null;
        }
        catch (Exception exception) when (exception is RedisException or TimeoutException)
        {
            LogUnavailable(logger, exception.Message);
            return null;
        }
    }

    public async Task SetAsync(Guid tenantId, string filter, string summary)
    {
        if (redis is null)
        {
            return;
        }

        try
        {
            var database = redis.GetDatabase();
            var generation = await database.StringGetAsync(GenerationKey(tenantId));
            await database.StringSetAsync(SummaryKey(tenantId, generation, filter), summary, TimeToLive);
        }
        catch (Exception exception) when (exception is RedisException or TimeoutException)
        {
            LogUnavailable(logger, exception.Message);
        }
    }

    /// <summary>
    /// Forgets every summary of the tenant.
    /// </summary>
    public async Task InvalidateAsync(Guid tenantId)
    {
        if (redis is null)
        {
            return;
        }

        try
        {
            await redis.GetDatabase().StringIncrementAsync(GenerationKey(tenantId));
        }
        catch (Exception exception) when (exception is RedisException or TimeoutException)
        {
            LogUnavailable(logger, exception.Message);
        }
    }

    private static string GenerationKey(Guid tenantId) => $"dashboard:{tenantId}:generation";

    private static string SummaryKey(Guid tenantId, RedisValue generation, string filter) =>
        $"dashboard:{tenantId}:{(generation.HasValue ? generation.ToString() : "0")}:summary:{filter}";

    [LoggerMessage(Level = LogLevel.Warning, Message = "Redis is unavailable; the summary is computed from MongoDB: {Reason}")]
    private static partial void LogUnavailable(ILogger logger, string reason);
}

/// <summary>
/// Registers the <see cref="SummaryCache"/>, on Redis when <c>ConnectionStrings:Redis</c> names it.
/// </summary>
public static class SummaryCacheRegistration
{
    public static IServiceCollection AddSummaryCache(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString(SummaryCache.ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            services.AddSingleton(provider => new SummaryCache(null, provider.GetRequiredService<ILogger<SummaryCache>>()));
            return services;
        }

        // Connected in the background, so the process starts and serves while Redis is down; a
        // command that Redis does not answer within a second fails, and the summary is computed.
        var options = ConfigurationOptions.Parse(connectionString);
        options.AbortOnConnectFail = false;
        options.ConnectTimeout = 1000;
        options.SyncTimeout = 1000;
        options.AsyncTimeout = 1000;
        services.AddSingleton<IConnectionMultiplexer>(_ => ConnectionMultiplexer.Connect(options));
        services.AddSingleton(provider => new SummaryCache(
            provider.GetRequiredService<IConnectionMultiplexer>(), provider.GetRequiredService<ILogger<SummaryCache>>()));
        return services;
    }
}
