using JobFunnel.Funnel.Application.Opportunities;
using JobFunnel.Funnel.Application.Tenancy;
using JobFunnel.Funnel.Domain.Tenancy;
using JobFunnel.Funnel.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JobFunnel.Funnel.Infrastructure.Messaging;

/// <summary>
/// What consuming one <c>PostingCataloged</c> does: in a scope bound to the event's tenant, it
/// records the event as processed and registers the posting with <see cref="RegisterPostingHandler"/>,
/// in one transaction. A redelivered event finds its record and changes nothing.
/// </summary>
/// <remarks>
/// The handler is the one the provisional endpoint calls, unchanged. Its duplicate-registration
/// path still holds inside the shared transaction: EF Core saves to a savepoint when a transaction
/// is open, so a refused insert of a second Opportunity for the posting rolls back to it, and the
/// processed-event record written before stays in the transaction.
/// </remarks>
internal sealed class PostingCatalogedProcessor(IServiceScopeFactory scopes, TimeProvider time)
{
    public async Task<PostingCatalogedOutcome> ProcessAsync(PostingCatalogedEvent cataloged, CancellationToken cancellationToken)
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
            Type = PostingCatalogedEvent.Type,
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

        var registration = await scope.ServiceProvider.GetRequiredService<RegisterPostingHandler>()
            .HandleAsync(new RegisterPosting(cataloged.PostingId, cataloged.ToSnapshot()), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return registration.AlreadyRegistered ? PostingCatalogedOutcome.AlreadyRegistered : PostingCatalogedOutcome.Registered;
    }
}

internal enum PostingCatalogedOutcome
{
    Registered,

    /// <summary>
    /// The posting was in the funnel already, registered by the provisional endpoint or by
    /// another event for it; the event is recorded and nothing else changes.
    /// </summary>
    AlreadyRegistered,

    /// <summary>
    /// A redelivery of an event already processed: nothing changes.
    /// </summary>
    AlreadyProcessed,
}
