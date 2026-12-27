using JobFunnel.Funnel.Application.Reminders;
using JobFunnel.Funnel.Domain.Reminders;
using Microsoft.AspNetCore.Http.HttpResults;

namespace JobFunnel.Funnel.Api.Reminders;

internal static class ReminderSettingsEndpoints
{
    public static IEndpointRouteBuilder MapReminderSettingsEndpoints(this IEndpointRouteBuilder v1)
    {
        var settings = v1.MapGroup("/reminder-settings").WithTags("Reminder settings");

        settings.MapGet("/", ReadAsync)
            .WithName("GetReminderSettings")
            .WithSummary("Reads the tenant's reminder settings")
            .WithDescription(
                "A tenant that never changed its settings has the defaults. The demonstration has settings of its " +
                "own, which are read-only.");

        settings.MapPut("/", ReplaceAsync)
            .WithName("ReplaceReminderSettings")
            .WithSummary("Replaces the tenant's reminder settings")
            .WithDescription(
                $"The settings are replaced as a whole. Each period is a whole number of days from " +
                $"{ReminderSettings.MinPeriodDays} to {ReminderSettings.MaxPeriodDays}. The follow-up period " +
                "applies at once: the opportunity list says which opportunities are due under the new period.");

        v1.MapPost("/deadlines", ProcessDeadlinesAsync)
            .WithTags("Reminder settings")
            .WithName("ProcessDeadlines")
            .WithSummary("Discards the opportunities that got no response within the no-response period")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithDescription(
                "Every opportunity that stayed in Applied for the no-response period of the reminder settings " +
                "without any transition is discarded with reason NoResponse, in a transition whose actor is System. " +
                "A follow-up is not a transition and does not postpone it. Processing again discards nothing more. " +
                "The owner can reopen a discarded opportunity as usual, which returns it to Applied. The scheduled " +
                "reminders call this before listing who is due; the owner can call it at any time. The " +
                "demonstration's deadlines are never processed.");

        return v1;
    }

    private static async Task<Results<Ok<ProcessedDeadlines>, ProblemHttpResult>> ProcessDeadlinesAsync(
        ProcessDeadlinesHandler handler,
        CancellationToken cancellationToken) =>
        await handler.HandleAsync(cancellationToken) switch
        {
            DeadlineProcessing.Processed processed => TypedResults.Ok(new ProcessedDeadlines(processed.Discarded)),
            DeadlineProcessing.NotAllowed => TypedResults.Problem(
                statusCode: StatusCodes.Status403Forbidden,
                detail: "The demonstration's deadlines are not processed."),
            var other => throw new InvalidOperationException($"Unexpected outcome {other}."),
        };

    private static async Task<Ok<ReminderSettingsView>> ReadAsync(
        ReadReminderSettingsHandler handler,
        CancellationToken cancellationToken) =>
        TypedResults.Ok(await handler.HandleAsync(cancellationToken));

    private static async Task<Results<Ok<ReminderSettingsView>, ValidationProblem>> ReplaceAsync(
        ReplaceReminderSettingsRequest request,
        ChangeReminderSettingsHandler handler,
        CancellationToken cancellationToken)
    {
        var missing = new Dictionary<string, string[]>();
        if (request.FollowUpDays is null)
        {
            missing["followUpDays"] = ["Required."];
        }

        if (request.NoResponseDays is null)
        {
            missing["noResponseDays"] = ["Required."];
        }

        if (missing.Count > 0)
        {
            return TypedResults.ValidationProblem(missing);
        }

        var command = new ChangeReminderSettings(request.FollowUpDays!.Value, request.NoResponseDays!.Value);
        return await handler.HandleAsync(command, cancellationToken) switch
        {
            ReminderSettingsChange.Changed changed => TypedResults.Ok(changed.Settings),
            ReminderSettingsChange.RuleBroken broken => TypedResults.ValidationProblem(
                new Dictionary<string, string[]> { [broken.Field] = [broken.Reason] }),
            var other => throw new InvalidOperationException($"Unexpected outcome {other}."),
        };
    }
}

/// <summary>
/// The reminder settings that replace the tenant's.
/// </summary>
/// <param name="FollowUpDays">The follow-up period: days without news after which an Applied or Interview opportunity is due for a follow-up.</param>
/// <param name="NoResponseDays">The no-response period: days an Applied opportunity may stay without any transition before processing the deadlines discards it.</param>
internal sealed record ReplaceReminderSettingsRequest(int? FollowUpDays, int? NoResponseDays);

/// <summary>
/// What processing the deadlines did.
/// </summary>
/// <param name="Discarded">The ids of the opportunities discarded for lack of response in this run.</param>
internal sealed record ProcessedDeadlines(IReadOnlyList<Guid> Discarded);
