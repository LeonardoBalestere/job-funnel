using JobFunnel.Funnel.Application.Opportunities;
using JobFunnel.Funnel.Domain.Opportunities;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace JobFunnel.Funnel.Api.Opportunities;

internal static class OpportunityEndpoints
{
    public static IEndpointRouteBuilder MapOpportunityEndpoints(this IEndpointRouteBuilder v1)
    {
        var opportunities = v1.MapGroup("/opportunities").WithTags("Opportunities");

        opportunities.MapGet("/", ListAsync)
            .WithName("ListOpportunities")
            .WithSummary("Lists the tenant's opportunities, with the count per status")
            .WithDescription(
                "Filters combine: an opportunity matches when it is in one of the given statuses, in one of the " +
                "given work modes, and contains the search text in its title, company, location or one of its " +
                "terms. The counts per status apply every filter except the status filter.");

        return v1;
    }

    public const int MaxSearchLength = 200;

    private static async Task<Results<Ok<OpportunityListResponse>, ValidationProblem>> ListAsync(
        IOpportunityQueries queries,
        [FromQuery(Name = "status")] OpportunityStatus[]? statuses,
        [FromQuery(Name = "workMode")] WorkMode[]? workModes,
        string? search,
        OpportunitySort? sort,
        CancellationToken cancellationToken)
    {
        // Binding accepts any number for an enum; only the named values are filters.
        var errors = new Dictionary<string, string[]>();
        if (statuses?.Any(status => !Enum.IsDefined(status)) == true)
        {
            errors["status"] = ["Unknown status."];
        }

        if (workModes?.Any(mode => !Enum.IsDefined(mode)) == true)
        {
            errors["workMode"] = ["Unknown work mode."];
        }

        if (sort is { } requested && !Enum.IsDefined(requested))
        {
            errors["sort"] = ["Unknown sort."];
        }

        if (search?.Length > MaxSearchLength)
        {
            errors["search"] = [$"At most {MaxSearchLength} characters."];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var query = new OpportunityListQuery
        {
            Statuses = statuses ?? [],
            WorkModes = workModes ?? [],
            Search = search,
            Sort = sort ?? OpportunitySort.Recent,
        };
        var list = await queries.ListAsync(query, cancellationToken);
        return TypedResults.Ok(OpportunityListResponse.From(list));
    }
}
