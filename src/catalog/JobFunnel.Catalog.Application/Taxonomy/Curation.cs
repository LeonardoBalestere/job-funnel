using JobFunnel.Catalog.Application.Tenancy;
using JobFunnel.Catalog.Domain.Taxonomy;
using JobFunnel.Catalog.Domain.Tenancy;

namespace JobFunnel.Catalog.Application.Taxonomy;

/// <summary>
/// The owner's Curation of the Taxonomy. Every change that alters how a Spelling or Channel
/// resolves recatalogs the postings carrying it in the same transaction, and every change to a
/// Term publishes <c>TaxonomyChanged</c> with it.
/// </summary>
public interface ICurationRepository
{
    /// <summary>
    /// The raw values still pending, neither known nor decided, with how many postings carry each,
    /// most first, and the search agent's proposal if it made one.
    /// </summary>
    Task<IReadOnlyList<PendingSuggestion>> ListPendingAsync(TenantId tenant, CancellationToken cancellationToken);

    Task<IReadOnlyList<CuratedTerm>> ListTermsAsync(TenantId tenant, CancellationToken cancellationToken);

    Task<IReadOnlyList<ChannelListing>> ListChannelsAsync(TenantId tenant, CancellationToken cancellationToken);

    Task<CurationResult> DecideAsync(TenantId tenant, SuggestionDecision decision, DateTimeOffset at, CancellationToken cancellationToken);

    Task<CurationResult> SetCoverageAsync(TenantId tenant, string termId, Coverage coverage, string evidence, DateTimeOffset at, CancellationToken cancellationToken);

    /// <summary>
    /// Moves every Spelling of <paramref name="sourceTermId"/> to <paramref name="targetTermId"/>
    /// and removes the source.
    /// </summary>
    Task<CurationResult> MergeTermsAsync(TenantId tenant, string sourceTermId, string targetTermId, DateTimeOffset at, CancellationToken cancellationToken);
}

/// <summary>
/// A pending raw value: the form it was first received in, the postings carrying it, and the
/// search agent's proposal: an existing target, by id and name, or a new name.
/// </summary>
public sealed record PendingSuggestion(
    SuggestionKind Kind,
    string RawValue,
    int Occurrences,
    string? SuggestedTargetId,
    string? SuggestedTargetName,
    string? SuggestedNewName);

/// <summary>
/// A Term as the owner curates it, with how many postings carry it.
/// </summary>
public sealed record CuratedTerm(
    string Id,
    string Name,
    string Category,
    IReadOnlyList<string> Spellings,
    Coverage Coverage,
    string Evidence,
    int Postings,
    DateTimeOffset UpdatedAt);

public enum SuggestionAction
{
    /// <summary>
    /// A new Term or Channel, named <see cref="SuggestionDecision.Name"/> or after the raw value.
    /// </summary>
    Approve,

    /// <summary>
    /// A Spelling of the existing Term, or an alias of the Channel, <see cref="SuggestionDecision.TargetId"/>.
    /// </summary>
    Map,

    /// <summary>
    /// Left pending for good: it never comes back as a suggestion.
    /// </summary>
    Ignore,
}

public sealed record SuggestionDecision(
    SuggestionKind Kind,
    string RawValue,
    SuggestionAction Action,
    string? TargetId = null,
    string? Name = null,
    string? Category = null);

public enum CurationOutcome
{
    Done,

    /// <summary>
    /// The raw value, the Term or the target does not exist, or is no longer pending.
    /// </summary>
    NotFound,

    /// <summary>
    /// The name or a Spelling is already another Term's or Channel's.
    /// </summary>
    Conflict,

    /// <summary>
    /// The decision breaks a rule; <see cref="CurationResult.Reason"/> says which.
    /// </summary>
    Invalid,
}

/// <summary>
/// The outcome, the Term or Channel the decision made or changed, and how many postings it recataloged.
/// </summary>
public sealed record CurationResult(CurationOutcome Outcome, string? Id = null, int Recataloged = 0, string? Reason = null)
{
    public static CurationResult Invalid(string reason) => new(CurationOutcome.Invalid, Reason: reason);
}

/// <summary>
/// The owner's curation, for the current tenant: inputs are checked and tidied here, and the
/// repository applies each decision in one transaction.
/// </summary>
public sealed class CurationHandler(ICurationRepository curation, ITenantContext tenant, TimeProvider time)
{
    public const int MaxCategoryLength = 100;
    public const int MaxEvidenceLength = 2000;

    public Task<IReadOnlyList<PendingSuggestion>> ListPendingAsync(CancellationToken cancellationToken) =>
        curation.ListPendingAsync(tenant.TenantId, cancellationToken);

    public Task<IReadOnlyList<CuratedTerm>> ListTermsAsync(CancellationToken cancellationToken) =>
        curation.ListTermsAsync(tenant.TenantId, cancellationToken);

    public Task<IReadOnlyList<ChannelListing>> ListChannelsAsync(CancellationToken cancellationToken) =>
        curation.ListChannelsAsync(tenant.TenantId, cancellationToken);

    public Task<CurationResult> DecideAsync(SuggestionDecision decision, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(decision);
        if (!Enum.IsDefined(decision.Kind) || !Enum.IsDefined(decision.Action))
        {
            return Task.FromResult(CurationResult.Invalid("Kind is Term or Channel; action is Approve, Map or Ignore."));
        }

        if (Spelling.KeyOf(decision.RawValue).Length is 0 or > Spelling.MaxLength)
        {
            return Task.FromResult(CurationResult.Invalid($"The raw value has 1 to {Spelling.MaxLength} characters."));
        }

        if (decision.Action == SuggestionAction.Map && string.IsNullOrWhiteSpace(decision.TargetId))
        {
            return Task.FromResult(CurationResult.Invalid("Mapping names the Term or Channel it maps to."));
        }

        if (Spelling.Tidy(decision.Name).Length > Spelling.MaxLength || (decision.Category?.Trim().Length ?? 0) > MaxCategoryLength)
        {
            return Task.FromResult(CurationResult.Invalid($"A name has at most {Spelling.MaxLength} characters and a category at most {MaxCategoryLength}."));
        }

        var tidied = decision with
        {
            RawValue = Spelling.Tidy(decision.RawValue),
            TargetId = decision.TargetId?.Trim(),
            Name = string.IsNullOrWhiteSpace(decision.Name) ? null : Spelling.Tidy(decision.Name),
            Category = decision.Category?.Trim() ?? "",
        };
        return curation.DecideAsync(tenant.TenantId, tidied, time.GetUtcNow(), cancellationToken);
    }

    public Task<CurationResult> SetCoverageAsync(string termId, Coverage coverage, string? evidence, CancellationToken cancellationToken)
    {
        if (!Enum.IsDefined(coverage))
        {
            return Task.FromResult(CurationResult.Invalid("Coverage is Have, Partial, Unconfirmed or Gap."));
        }

        if ((evidence?.Length ?? 0) > MaxEvidenceLength)
        {
            return Task.FromResult(CurationResult.Invalid($"Evidence has at most {MaxEvidenceLength} characters."));
        }

        return curation.SetCoverageAsync(tenant.TenantId, termId, coverage, evidence?.Trim() ?? "", time.GetUtcNow(), cancellationToken);
    }

    public Task<CurationResult> MergeTermsAsync(string sourceTermId, string targetTermId, CancellationToken cancellationToken) =>
        string.Equals(sourceTermId, targetTermId, StringComparison.Ordinal)
            ? Task.FromResult(CurationResult.Invalid("A Term is merged into another Term."))
            : curation.MergeTermsAsync(tenant.TenantId, sourceTermId, targetTermId, time.GetUtcNow(), cancellationToken);

    /// <summary>
    /// Seeds the Taxonomy from the terms already collected: every pending Spelling becomes a Term
    /// of its own, named as first received. Spellings that turn out to be one Term are merged
    /// afterwards. Running it again finds nothing pending and changes nothing.
    /// </summary>
    public async Task<SeedResult> SeedAsync(CancellationToken cancellationToken)
    {
        var created = 0;
        var recataloged = 0;
        foreach (var pending in (await curation.ListPendingAsync(tenant.TenantId, cancellationToken)).Where(p => p.Kind == SuggestionKind.Term))
        {
            var result = await curation.DecideAsync(
                tenant.TenantId,
                new SuggestionDecision(SuggestionKind.Term, pending.RawValue, SuggestionAction.Approve, Category: ""),
                time.GetUtcNow(),
                cancellationToken);
            if (result.Outcome == CurationOutcome.Done)
            {
                created++;
                recataloged += result.Recataloged;
            }
        }

        return new SeedResult(created, recataloged);
    }
}

public sealed record SeedResult(int TermsCreated, int PostingsRecataloged);
