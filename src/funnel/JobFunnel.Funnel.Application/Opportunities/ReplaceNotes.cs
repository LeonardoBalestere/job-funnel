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

        var opportunity = await opportunities.FindAsync(command.OpportunityId, cancellationToken);
        if (opportunity is null)
        {
            return false;
        }

        opportunity.ReplaceNotes(command.Notes, time.GetUtcNow());
        await opportunities.SaveChangesAsync(cancellationToken);
        return true;
    }
}
