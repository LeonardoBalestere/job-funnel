using JobFunnel.Funnel.Application.Opportunities;
using JobFunnel.Funnel.Application.Tenancy;
using JobFunnel.Funnel.Domain.Tenancy;
using JobFunnel.Funnel.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace JobFunnel.Funnel.Infrastructure.Messaging;

/// <summary>
/// What consuming one <c>PostingCataloged</c> or <c>PostingRecataloged</c> does: in a scope bound
/// to the event's tenant, it records the event as processed and, in the same transaction,
/// registers the posting with <see cref="RegisterPostingHandler"/> or applies its new version with
/// <see cref="RecatalogPostingHandler"/>. A redelivered event finds its record and changes nothing.
/// Once a new Opportunity is committed, the tenant's open boards hear of it (<see cref="IOpportunityFeed"/>).
/// </summary>
/// <remarks>
/// The handler is the one phase 1's registration endpoint called, unchanged. Its duplicate-registration
/// path still holds inside the shared transaction: EF Core saves to a savepoint when a transaction
/// is open, so a refused insert of a second Opportunity for the posting rolls back to it, and the
/// processed-event record written before stays in the transaction.
/// </remarks>
internal sealed partial class PostingCatalogedProcessor(
    IServiceScopeFactory scopes,
    TimeProvider time,
    IOpportunityFeed feed,
    ILogger<PostingCatalogedProcessor> logger)
{
    public async Task<PostingCatalogedOutcome> ProcessAsync(PostingCatalogedEvent cataloged, CancellationToken cancellationToken) =>
        await ProcessAsync(cataloged, recataloged: false, cancellationToken);

    /// <summary>
    /// Processes <paramref name="cataloged"/>, which is <c>PostingRecataloged</c> when <paramref name="recataloged"/>.
    /// </summary>
    public async Task<PostingCatalogedOutcome> ProcessAsync(PostingCatalogedEvent cataloged, bool recataloged, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(cataloged);
        await using var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantScope>().Bind(new TenantId(cataloged.TenantId));
        var db = scope.ServiceProvider.GetRequiredService<FunnelDbContext>();

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        db.ProcessedEvents.Add(new ProcessedEvent
        {
            Id = cataloged.Id,
            TenantId = cataloged.TenantId,
            Type = recataloged ? PostingCatalogedEvent.RecatalogedType : PostingCatalogedEvent.Type,
            ProcessedAt = time.GetUtcNow(),
        });
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is SqlException { Number: 2627 })
        {
            // The primary key of ProcessedEvents: this event was processed before.
            return PostingCatalogedOutcome.AlreadyProcessed;
        }

        if (recataloged)
        {
            var outcome = await scope.ServiceProvider.GetRequiredService<RecatalogPostingHandler>()
                .HandleAsync(new RecatalogPosting(cataloged.PostingId, cataloged.Aliases ?? [], cataloged.ToSnapshot()), cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return outcome switch
            {
                RecatalogOutcome.Merged => PostingCatalogedOutcome.Merged,
                RecatalogOutcome.Updated => PostingCatalogedOutcome.Updated,
                _ => PostingCatalogedOutcome.NoOpportunity,
            };
        }

        var registration = await scope.ServiceProvider.GetRequiredService<RegisterPostingHandler>()
            .HandleAsync(new RegisterPosting(cataloged.PostingId, cataloged.ToSnapshot()), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        if (registration.AlreadyRegistered)
        {
            return PostingCatalogedOutcome.AlreadyRegistered;
        }

        await TellBoardsAsync(new TenantId(cataloged.TenantId), new OpportunityCreated(registration.OpportunityId, cataloged.PostingId), cancellationToken);
        return PostingCatalogedOutcome.Registered;
    }

    // After the commit, so a board never reloads before the Opportunity is there. The event is
    // processed whatever happens here: retrying it would find it processed and tell nobody.
    private async Task TellBoardsAsync(TenantId tenant, OpportunityCreated created, CancellationToken cancellationToken)
    {
        try
        {
            await feed.OpportunityCreatedAsync(tenant, created, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogNotTold(logger, exception, created.OpportunityId);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The open boards were not told of Opportunity {OpportunityId}")]
    private static partial void LogNotTold(ILogger logger, Exception exception, Guid opportunityId);
}

internal enum PostingCatalogedOutcome
{
    Registered,

    /// <summary>
    /// The posting was in the funnel already, registered in phase 1 or by another event for it;
    /// the event is recorded and nothing else changes.
    /// </summary>
    AlreadyRegistered,

    /// <summary>
    /// A redelivery of an event already processed: nothing changes.
    /// </summary>
    AlreadyProcessed,

    /// <summary>
    /// <c>PostingRecataloged</c>: the posting's Opportunity is current.
    /// </summary>
    Updated,

    /// <summary>
    /// <c>PostingRecataloged</c> after a merge: one Opportunity survived, the others were discarded as Duplicate.
    /// </summary>
    Merged,

    /// <summary>
    /// <c>PostingRecataloged</c> for a posting with no Opportunity: recorded, nothing else changes.
    /// </summary>
    NoOpportunity,
}
