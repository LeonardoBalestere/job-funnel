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

        opportunities.MapGet("/{id:guid}/notes", GetNotesAsync)
            .WithName("GetOpportunityNotes")
            .WithSummary("Reads an opportunity's notes");

        opportunities.MapPut("/{id:guid}/notes", ReplaceNotesAsync)
            .WithName("ReplaceOpportunityNotes")
            .WithSummary("Replaces an opportunity's notes")
            .WithDescription(
                "The notes are replaced as a whole; an empty text clears them. Editing notes does not change the " +
                "status: it records no transition and does not restart the follow-up period.");

        return v1;
    }

    public const int MaxSearchLength = 200;

    public const int MaxNotesLength = 20_000;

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

    private static async Task<Results<Ok<OpportunityNotes>, NotFound>> GetNotesAsync(
        Guid id,
        IOpportunityQueries queries,
        CancellationToken cancellationToken) =>
        await queries.GetNotesAsync(id, cancellationToken) is { } notes
            ? TypedResults.Ok(notes)
            : TypedResults.NotFound();

    private static async Task<Results<NoContent, NotFound, ValidationProblem>> ReplaceNotesAsync(
        Guid id,
        ReplaceNotesRequest request,
        ReplaceNotesHandler handler,
        CancellationToken cancellationToken)
    {
        if (request.Notes is not { } notes)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["notes"] = ["Required; an empty text clears the notes."] });
        }

        if (notes.Length > MaxNotesLength)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["notes"] = [$"At most {MaxNotesLength} characters."] });
        }

        return await handler.HandleAsync(new ReplaceNotes(id, notes), cancellationToken)
            ? TypedResults.NoContent()
            : TypedResults.NotFound();
    }
}

/// <summary>
/// The text that replaces an opportunity's notes.
/// </summary>
internal sealed record ReplaceNotesRequest(string? Notes);
