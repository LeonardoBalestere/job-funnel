using JobFunnel.Catalog.Application.Postings;
using JobFunnel.Catalog.Application.Tenancy;
using JobFunnel.Catalog.Domain;
using JobFunnel.Catalog.Domain.Postings;

namespace JobFunnel.Catalog.Application.Ingestion;

/// <summary>
/// The search agent submits the postings it found, each as it would be registered.
/// </summary>
public sealed record SubmitPostings(IReadOnlyList<RegisterJobPosting> Postings);

/// <summary>
/// What became of one submitted posting, in the order submitted.
/// </summary>
public sealed record SubmissionOutcome(string? PostingId, SubmissionResult Result, string? Reason = null);

public enum SubmissionResult
{
    /// <summary>
    /// A new posting, cataloged; it becomes a New Opportunity shortly after.
    /// </summary>
    Cataloged,

    /// <summary>
    /// Its id or an alias already exists; nothing changed.
    /// </summary>
    AlreadyKnown,

    /// <summary>
    /// It breaks one of Catalog's rules; nothing changed. <see cref="SubmissionOutcome.Reason"/> says which.
    /// </summary>
    Rejected,
}

/// <summary>
/// A whole batch is refused: it is larger than allowed or exceeds the day's quota.
/// </summary>
public sealed class SubmissionRefusedException : Exception
{
    public SubmissionRefusedException()
    {
    }

    public SubmissionRefusedException(string message)
        : base(message)
    {
    }

    public SubmissionRefusedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Catalogs the search agent's batch (ADR 0004): append-only, idempotent by posting id. The batch
/// is bounded in size and counted against a daily quota before any posting is looked at; each
/// posting then succeeds or fails on its own, so one bad posting does not lose the rest.
/// </summary>
public sealed class SubmitPostingsHandler(
    RegisterJobPostingHandler register,
    IIngestionQuota quota,
    ITenantContext tenant,
    IngestionOptions options,
    TimeProvider time)
{
    private readonly IngestionOptions _options = options;

    /// <exception cref="SubmissionRefusedException">The batch is too large, or exceeds the day's quota.</exception>
    public async Task<IReadOnlyList<SubmissionOutcome>> HandleAsync(SubmitPostings command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.Postings.Count == 0)
        {
            return [];
        }

        if (command.Postings.Count > _options.BatchLimit)
        {
            throw new SubmissionRefusedException($"A batch has at most {_options.BatchLimit} postings; split it.");
        }

        if (!await quota.TryReserveAsync(tenant.TenantId, command.Postings.Count, _options.DailyQuota, time.GetUtcNow(), cancellationToken))
        {
            throw new SubmissionRefusedException($"The daily quota of {_options.DailyQuota} postings is used up; submit the rest tomorrow (UTC).");
        }

        var outcomes = new List<SubmissionOutcome>(command.Postings.Count);
        foreach (var posting in command.Postings)
        {
            if (posting.Details.Origin == Origin.Manual)
            {
                outcomes.Add(new SubmissionOutcome(null, SubmissionResult.Rejected, "The search agent submits only automated search and e-mail alert postings."));
                continue;
            }

            try
            {
                var registration = await register.HandleAsync(posting, cancellationToken);
                outcomes.Add(new SubmissionOutcome(
                    registration.PostingId,
                    registration.AlreadyRegistered ? SubmissionResult.AlreadyKnown : SubmissionResult.Cataloged));
            }
            catch (DomainRuleException broken)
            {
                outcomes.Add(new SubmissionOutcome(null, SubmissionResult.Rejected, broken.Message));
            }
        }

        return outcomes;
    }
}
