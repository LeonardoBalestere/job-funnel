using JobFunnel.Funnel.Application.Reminders;
using JobFunnel.Funnel.Domain;

namespace JobFunnel.Funnel.Application.Opportunities;

/// <summary>
/// The owner records having asked the company for a response on one of the current tenant's
/// Opportunities.
/// </summary>
public sealed record RecordFollowUp(Guid OpportunityId);

/// <summary>
/// How a <see cref="RecordFollowUp"/> ended.
/// </summary>
public abstract record FollowUpRecording
{
    private FollowUpRecording()
    {
    }

    public sealed record Recorded(FollowedUpOpportunity Opportunity) : FollowUpRecording;

    /// <summary>
    /// The tenant has no such Opportunity.
    /// </summary>
    public sealed record NotFound : FollowUpRecording;

    /// <summary>
    /// The Opportunity is not in a Status that waits on the company; nothing changed.
    /// </summary>
    public sealed record RuleBroken(string Reason) : FollowUpRecording;
}

/// <summary>
/// Where an Opportunity stands after a Follow-up.
/// </summary>
/// <param name="Id">The opportunity's id.</param>
/// <param name="LastFollowUpAt">When this follow-up was recorded.</param>
/// <param name="FollowUpDueAt">When it is due for a follow-up again, a Follow-up Period after this one.</param>
/// <param name="Version">The opportunity's version after the follow-up.</param>
public sealed record FollowedUpOpportunity(Guid Id, DateTimeOffset LastFollowUpAt, DateTimeOffset FollowUpDueAt, int Version);

public sealed class RecordFollowUpHandler(IOpportunityRepository opportunities, IReminderSettingsRepository settings, TimeProvider time)
{
    public async Task<FollowUpRecording> HandleAsync(RecordFollowUp command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var followUpDays = (await settings.GetAsync(cancellationToken)).FollowUpDays;

        // A Follow-up names no version: recording one that lost a race to another write is applied
        // again on top of it, as when two arrive one after the other. Each lost race means another
        // write was saved, so the attempts end.
        while (true)
        {
            var opportunity = await opportunities.FindAsync(command.OpportunityId, cancellationToken);
            if (opportunity is null)
            {
                return new FollowUpRecording.NotFound();
            }

            var now = time.GetUtcNow();
            try
            {
                opportunity.RecordFollowUp(now);
            }
            catch (DomainRuleException broken)
            {
                return new FollowUpRecording.RuleBroken(broken.Message);
            }

            if (await opportunities.TrySaveChangesAsync(cancellationToken))
            {
                return new FollowUpRecording.Recorded(new FollowedUpOpportunity(
                    opportunity.Id, now, opportunity.FollowUpDueAt(followUpDays)!.Value, opportunity.Version));
            }
        }
    }
}
