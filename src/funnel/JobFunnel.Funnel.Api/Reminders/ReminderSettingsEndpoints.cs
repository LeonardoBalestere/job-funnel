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

        return v1;
    }

    private static async Task<Ok<ReminderSettingsView>> ReadAsync(
        ReadReminderSettingsHandler handler,
        CancellationToken cancellationToken) =>
        TypedResults.Ok(await handler.HandleAsync(cancellationToken));

    private static async Task<Results<Ok<ReminderSettingsView>, ValidationProblem>> ReplaceAsync(
        ReplaceReminderSettingsRequest request,
        ChangeReminderSettingsHandler handler,
        CancellationToken cancellationToken)
    {
        if (request.FollowUpDays is not { } followUpDays)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["followUpDays"] = ["Required."] });
        }

        return await handler.HandleAsync(new ChangeReminderSettings(followUpDays), cancellationToken) switch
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
internal sealed record ReplaceReminderSettingsRequest(int? FollowUpDays);
