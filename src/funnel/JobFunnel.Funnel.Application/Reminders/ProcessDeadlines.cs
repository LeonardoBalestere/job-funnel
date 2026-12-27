using JobFunnel.Funnel.Application.Opportunities;
using JobFunnel.Funnel.Application.Tenancy;
using JobFunnel.Funnel.Domain.Tenancy;

namespace JobFunnel.Funnel.Application.Reminders;

/// <summary>
/// How processing the deadlines ended.
/// </summary>
public abstract record DeadlineProcessing
{
    private DeadlineProcessing()
    {
    }

    /// <param name="Discarded">The opportunities discarded for lack of response in this run.</param>
    public sealed record Processed(IReadOnlyList<Guid> Discarded) : DeadlineProcessing;

    /// <summary>
    /// The demonstration's funnel does not move on its own.
    /// </summary>
    public sealed record NotAllowed : DeadlineProcessing;
}

/// <summary>
/// Discards, as the system, every Opportunity of the current tenant that stayed in Applied past
/// the No-response Period without a Transition (Funnel rule 7). Running it again discards nothing
/// more: what it discarded is no longer in Applied. The owner calls it on demand, and the
/// scheduled Reminders function calls it before listing who is due (ADR 0012).
/// </summary>
public sealed class ProcessDeadlinesHandler(
    IOpportunityRepository opportunities,
    IReminderSettingsRepository settings,
    ITenantContext tenant,
    TimeProvider time)
{
    public async Task<DeadlineProcessing> HandleAsync(CancellationToken cancellationToken)
    {
        if (tenant.TenantId == TenantId.Demonstration)
        {
            return new DeadlineProcessing.NotAllowed();
        }

        var noResponseDays = (await settings.GetAsync(cancellationToken)).NoResponseDays;
        var now = time.GetUtcNow();
        var candidates = await opportunities.FindAppliedWithoutTransitionSinceAsync(now.AddDays(-noResponseDays), cancellationToken);

        var discarded = candidates.Where(opportunity => opportunity.DiscardIfNoResponse(noResponseDays, now)).ToList();

        // A candidate the owner changed meanwhile loses the race and is left as the owner left it:
        // it had a Transition, or it will be found again by the next run.
        if (discarded.Count == 0 || await opportunities.TrySaveChangesAsync(cancellationToken))
        {
            return new DeadlineProcessing.Processed([.. discarded.Select(o => o.Id)]);
        }

        return await HandleAsync(cancellationToken);
    }
}
