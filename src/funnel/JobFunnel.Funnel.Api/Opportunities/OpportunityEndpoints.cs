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
                "terms. The counts per status apply every filter except the status filter. Each opportunity in " +
                "Applied or Interview says when it is due for a follow-up under the tenant's follow-up period, and " +
                "whether it is due now.");

        opportunities.MapGet("/{id:guid}/notes", GetNotesAsync)
            .WithName("GetOpportunityNotes")
            .WithSummary("Reads an opportunity's notes");

        opportunities.MapPut("/{id:guid}/notes", ReplaceNotesAsync)
            .WithName("ReplaceOpportunityNotes")
            .WithSummary("Replaces an opportunity's notes")
            .WithDescription(
                "The notes are replaced as a whole; an empty text clears them. Editing notes does not change the " +
                "status: it records no transition and does not restart the follow-up period.");

        opportunities.MapPost("/{id:guid}/transitions", ChangeStatusAsync)
            .WithName("ChangeOpportunityStatus")
            .WithSummary("Changes an opportunity's status, recording a transition")
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithDescription(
                "Moves the opportunity to any later status, skipping the ones in between when reality did, or " +
                "discards it. Discarded requires a discard reason, and no other status takes one. Moving to an " +
                "earlier status is a correction: the transitions it undoes stay in the history, marked as voided. A " +
                "discarded opportunity is reopened by changing it to the status it had before the discard, which " +
                "clears its discard reason. The request names the version of the opportunity the change was " +
                "decided on, as the list shows it; when the opportunity changed since, nothing changes and the " +
                "answer is 409. A change the funnel's rules do not allow, such as one to the current status, or one " +
                "from a discarded opportunity to any status but the one it had before, answers 422. The " +
                "application date is set the first time the opportunity reaches Applied or a later status, and is " +
                "cleared only by a correction to a status before Applied.");

        opportunities.MapPost("/{id:guid}/follow-ups", RecordFollowUpAsync)
            .WithName("RecordOpportunityFollowUp")
            .WithSummary("Records that the owner asked the company for a response")
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithDescription(
                "An opportunity in Applied or Interview is due for a follow-up once the follow-up period of the " +
                "reminder settings has passed since the later of entering that status and the last follow-up. " +
                "Recording a follow-up restarts the period; it is not a transition and needs no version. Any other " +
                "status answers 422.");

        opportunities.MapGet("/{id:guid}/transitions", GetTransitionsAsync)
            .WithName("GetOpportunityTransitions")
            .WithSummary("Lists an opportunity's transitions, in the order they happened");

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
        if (request.Notes is not { Length: <= MaxNotesLength } notes)
        {
            var problem = request.Notes is null ? "Required; an empty text clears the notes." : $"At most {MaxNotesLength} characters.";
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["notes"] = [problem] });
        }

        return await handler.HandleAsync(new ReplaceNotes(id, notes), cancellationToken)
            ? TypedResults.NoContent()
            : TypedResults.NotFound();
    }

    private static async Task<Results<Ok<StatusChangedOpportunity>, NotFound, ValidationProblem, ProblemHttpResult>> ChangeStatusAsync(
        Guid id,
        ChangeStatusRequest request,
        ChangeStatusHandler handler,
        CancellationToken cancellationToken)
    {
        // Binding accepts any number for an enum; only the named values are valid.
        var errors = new Dictionary<string, string[]>();
        if (request.Status is not { } status)
        {
            errors["status"] = ["Required."];
        }
        else if (!Enum.IsDefined(status))
        {
            errors["status"] = ["Unknown status."];
        }

        if (request.DiscardReason is { } reason && !Enum.IsDefined(reason))
        {
            errors["discardReason"] = ["Unknown discard reason."];
        }
        else if (request.Status == OpportunityStatus.Discarded && request.DiscardReason is null)
        {
            errors["discardReason"] = ["Required to discard an opportunity."];
        }
        else if (request.Status is not null and not OpportunityStatus.Discarded && request.DiscardReason is not null)
        {
            errors["discardReason"] = ["Only a discarded opportunity has a discard reason."];
        }

        if (request.Version is not >= 1)
        {
            errors["version"] = [request.Version is null ? "Required." : "At least 1."];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var command = new ChangeStatus(id, request.Status!.Value, request.DiscardReason, request.Version!.Value);
        return await handler.HandleAsync(command, cancellationToken) switch
        {
            StatusChange.Changed changed => TypedResults.Ok(changed.Opportunity),
            StatusChange.NotFound => TypedResults.NotFound(),
            StatusChange.VersionConflict => TypedResults.Problem(
                statusCode: StatusCodes.Status409Conflict,
                detail: "The opportunity changed since that version; read it again and decide on its current status."),
            StatusChange.RuleBroken broken => TypedResults.Problem(
                statusCode: StatusCodes.Status422UnprocessableEntity,
                detail: broken.Reason),
            var other => throw new InvalidOperationException($"Unexpected outcome {other}."),
        };
    }

    private static async Task<Results<Ok<FollowedUpOpportunity>, NotFound, ProblemHttpResult>> RecordFollowUpAsync(
        Guid id,
        RecordFollowUpHandler handler,
        CancellationToken cancellationToken) =>
        await handler.HandleAsync(new RecordFollowUp(id), cancellationToken) switch
        {
            FollowUpRecording.Recorded recorded => TypedResults.Ok(recorded.Opportunity),
            FollowUpRecording.NotFound => TypedResults.NotFound(),
            FollowUpRecording.RuleBroken broken => TypedResults.Problem(
                statusCode: StatusCodes.Status422UnprocessableEntity,
                detail: broken.Reason),
            var other => throw new InvalidOperationException($"Unexpected outcome {other}."),
        };

    private static async Task<Results<Ok<TransitionListResponse>, NotFound>> GetTransitionsAsync(
        Guid id,
        IOpportunityQueries queries,
        CancellationToken cancellationToken) =>
        await queries.GetTransitionsAsync(id, cancellationToken) is { } transitions
            ? TypedResults.Ok(new TransitionListResponse(transitions))
            : TypedResults.NotFound();
}

/// <summary>
/// The status an opportunity changes to, with the discard reason when it is discarded.
/// </summary>
/// <param name="Status">The status to change to: a later one, Discarded, an earlier one to correct a wrong change, or the status before the discard to reopen a discarded opportunity.</param>
/// <param name="DiscardReason">Required when the status is Discarded, and left out otherwise.</param>
/// <param name="Version">The version of the opportunity the change was decided on, as the list shows it.</param>
internal sealed record ChangeStatusRequest(OpportunityStatus? Status, DiscardReason? DiscardReason, int? Version);

/// <summary>
/// An opportunity's transitions, in the order they happened.
/// </summary>
internal sealed record TransitionListResponse(IReadOnlyList<TransitionView> Items);

/// <summary>
/// The text that replaces an opportunity's notes.
/// </summary>
internal sealed record ReplaceNotesRequest(string? Notes);
