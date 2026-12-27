using System.Globalization;
using System.Text.Json;
using JobFunnel.Dashboard.Api.Persistence;
using JobFunnel.Dashboard.Api.Tenancy;
using JobFunnel.Dashboard.Domain.Metrics;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;

namespace JobFunnel.Dashboard.Api.Metrics;

/// <summary>
/// The metrics of the job search, for the tenant the request is resolved to.
/// </summary>
public static class DashboardEndpoints
{
    public const int DefaultPeriodDays = 30;

    public static IEndpointRouteBuilder MapDashboardEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/dashboard/summary", GetSummaryAsync)
            .WithName("GetDashboardSummary")
            .WithTags("Dashboard")
            .Produces<DashboardSummary>(StatusCodes.Status200OK, "application/json")
            .WithSummary("The six metrics of the job search")
            .WithDescription(
                "Conversion and average time per status, response rate per channel, fit of those that advanced against the discarded, "
                + $"new postings per day by origin over the period, and the coverage of the {DashboardMetrics.CoveredTermCount} terms postings ask for most. "
                + $"days is the period, {DashboardMetrics.MinimumPeriodDays} to {DashboardMetrics.MaximumPeriodDays}, {DefaultPeriodDays} by default.");
        return endpoints;
    }

    private static async Task<Results<ContentHttpResult, ValidationProblem>> GetSummaryAsync(
        HttpContext context,
        TimelineStore store,
        SummaryCache cache,
        TimeProvider time,
        IOptions<JsonOptions> json,
        int? days,
        CancellationToken cancellationToken)
    {
        var period = days ?? DefaultPeriodDays;
        if (period is < DashboardMetrics.MinimumPeriodDays or > DashboardMetrics.MaximumPeriodDays)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["days"] = [$"The period is {DashboardMetrics.MinimumPeriodDays} to {DashboardMetrics.MaximumPeriodDays} days."],
            });
        }

        var tenant = DashboardTenancy.TenantOf(context);
        var filter = $"days={period.ToString(CultureInfo.InvariantCulture)}";
        var summary = await cache.GetAsync(tenant, filter);
        if (summary is null)
        {
            var (timelines, coverage) = await store.ReadTenantAsync(tenant, cancellationToken);
            summary = JsonSerializer.Serialize(DashboardMetrics.Summarize(timelines, coverage, time.GetUtcNow(), period), json.Value.SerializerOptions);
            await cache.SetAsync(tenant, filter, summary);
        }

        return TypedResults.Content(summary, "application/json");
    }
}
