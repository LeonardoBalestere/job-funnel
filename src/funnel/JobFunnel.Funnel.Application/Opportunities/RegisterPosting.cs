using JobFunnel.Funnel.Application.Tenancy;
using JobFunnel.Funnel.Domain.Opportunities;

namespace JobFunnel.Funnel.Application.Opportunities;

/// <summary>
/// Puts a Job Posting into the current tenant's funnel as an Opportunity carrying its Posting
/// Snapshot. It is the only way an Opportunity is created (Funnel rule 1).
/// </summary>
/// <remarks>
/// In phase 1 the owner sends it through a provisional endpoint. From phase 2 the consumer of
/// <c>PostingCataloged</c> sends it, in a scope that acts for the event's tenant, and the
/// endpoint is removed (ADR 0002).
/// </remarks>
public sealed record RegisterPosting(string PostingId, PostingSnapshot Posting);

/// <summary>
/// The Opportunity a registered posting has, and whether the posting was already registered, in
/// which case nothing changed.
/// </summary>
public sealed record PostingRegistration(Guid OpportunityId, bool AlreadyRegistered);

public sealed class RegisterPostingHandler(IOpportunityRepository opportunities, ITenantContext tenant, TimeProvider time)
{
    public async Task<PostingRegistration> HandleAsync(RegisterPosting command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        // A posting enters the funnel once: registering it again changes nothing, so a retried
        // request or a redelivered event is harmless.
        if (await opportunities.FindIdByPostingAsync(command.PostingId, cancellationToken) is { } existing)
        {
            return new PostingRegistration(existing, AlreadyRegistered: true);
        }

        var opportunity = Opportunity.Register(tenant.TenantId, command.PostingId, command.Posting, time.GetUtcNow());
        if (await opportunities.TryAddAsync(opportunity, cancellationToken))
        {
            return new PostingRegistration(opportunity.Id, AlreadyRegistered: false);
        }

        // Registered at the same moment by another request, whose Opportunity stands.
        var winner = await opportunities.FindIdByPostingAsync(command.PostingId, cancellationToken)
            ?? throw new InvalidOperationException($"Posting {command.PostingId} is registered but its opportunity cannot be found.");
        return new PostingRegistration(winner, AlreadyRegistered: true);
    }
}
