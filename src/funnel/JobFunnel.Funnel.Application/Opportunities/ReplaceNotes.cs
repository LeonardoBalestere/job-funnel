namespace JobFunnel.Funnel.Application.Opportunities;

/// <summary>
/// Replaces the owner's notes on one of the current tenant's Opportunities.
/// </summary>
public sealed record ReplaceNotes(Guid OpportunityId, string Notes);

public sealed class ReplaceNotesHandler(IOpportunityRepository opportunities, TimeProvider time)
{
    /// <summary>
    /// False, changing nothing, when the tenant has no such Opportunity.
    /// </summary>
    public async Task<bool> HandleAsync(ReplaceNotes command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        // Notes are replaced as a whole, so a replace that loses a race to another write is applied
        // again on top of it, as if the two had come one after the other. Each lost race means
        // another write was saved, so the attempts end.
        while (true)
        {
            var opportunity = await opportunities.FindAsync(command.OpportunityId, cancellationToken);
            if (opportunity is null)
            {
                return false;
            }

            opportunity.ReplaceNotes(command.Notes, time.GetUtcNow());
            if (await opportunities.TrySaveChangesAsync(cancellationToken))
            {
                return true;
            }
        }
    }
}
