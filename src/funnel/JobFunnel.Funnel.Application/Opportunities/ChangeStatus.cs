using JobFunnel.Funnel.Application.Reminders;
using JobFunnel.Funnel.Domain;
using JobFunnel.Funnel.Domain.Opportunities;

namespace JobFunnel.Funnel.Application.Opportunities;

/// <summary>
/// The owner changes the Status of one of the current tenant's Opportunities: to a later Status,
/// to <see cref="OpportunityStatus.Discarded"/> with a Discard Reason, back to an earlier Status as
/// a Correction, or, when discarded, back to the Status it had before to reopen it. <paramref name="Version"/>
/// is the version of the Opportunity the owner saw, so a change made meanwhile is not overwritten.
/// </summary>
public sealed record ChangeStatus(Guid OpportunityId, OpportunityStatus Status, DiscardReason? DiscardReason, int Version);

/// <summary>
/// How a <see cref="ChangeStatus"/> ended.
/// </summary>
public abstract record StatusChange
{
    private StatusChange()
    {
    }

    /// <summary>
    /// The Status changed and a Transition was recorded; the Opportunity is now as described.
    /// </summary>
    public sealed record Changed(StatusChangedOpportunity Opportunity) : StatusChange;

    /// <summary>
    /// The tenant has no such Opportunity.
    /// </summary>
    public sealed record NotFound : StatusChange;

    /// <summary>
    /// The Opportunity changed since the version the owner saw; nothing changed.
    /// </summary>
    public sealed record VersionConflict : StatusChange;

    /// <summary>
    /// The change would break one of the funnel's rules; nothing changed.
    /// </summary>
    public sealed record RuleBroken(string Reason) : StatusChange;
}

/// <summary>
/// Where an Opportunity stands after its Status changed.
/// </summary>
/// <param name="Id">The opportunity's id.</param>
/// <param name="Status">Its status now.</param>
/// <param name="DiscardReason">Why it was discarded, when it is.</param>
/// <param name="AppliedAt">When it first reached Applied or a later status, unless a correction cleared it.</param>
/// <param name="StatusEnteredAt">When it entered its status; a correction keeps the time the status was first reached.</param>
/// <param name="FollowUpDueAt">When it is or becomes due for a follow-up; null outside Applied and Interview.</param>
/// <param name="FollowUpDue">Whether it is due for a follow-up now.</param>
/// <param name="Version">Its version after the change.</param>
public sealed record StatusChangedOpportunity(
    Guid Id,
    OpportunityStatus Status,
    DiscardReason? DiscardReason,
    DateTimeOffset? AppliedAt,
    DateTimeOffset StatusEnteredAt,
    DateTimeOffset? FollowUpDueAt,
    bool FollowUpDue,
    int Version);

public sealed class ChangeStatusHandler(IOpportunityRepository opportunities, IReminderSettingsRepository settings, TimeProvider time)
{
    public async Task<StatusChange> HandleAsync(ChangeStatus command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var opportunity = await opportunities.FindAsync(command.OpportunityId, cancellationToken);
        if (opportunity is null)
        {
            return new StatusChange.NotFound();
        }

        // Unlike notes, a status change is not reapplied over a change made meanwhile: the owner
        // chose it looking at a status that is no longer the current one.
        if (opportunity.Version != command.Version)
        {
            return new StatusChange.VersionConflict();
        }

        var now = time.GetUtcNow();
        try
        {
            opportunity.ChangeStatus(command.Status, command.DiscardReason, now, Actor.Owner);
        }
        catch (DomainRuleException broken)
        {
            return new StatusChange.RuleBroken(broken.Message);
        }

        if (!await opportunities.TrySaveChangesAsync(cancellationToken))
        {
            return new StatusChange.VersionConflict();
        }

        var dueAt = opportunity.FollowUpDueAt((await settings.GetAsync(cancellationToken)).FollowUpDays);
        return new StatusChange.Changed(new StatusChangedOpportunity(
            opportunity.Id,
            opportunity.Status,
            opportunity.DiscardReason,
            opportunity.AppliedAt,
            opportunity.StatusEnteredAt,
            dueAt,
            FollowUpRule.IsDue(dueAt, now),
            opportunity.Version));
    }
}
