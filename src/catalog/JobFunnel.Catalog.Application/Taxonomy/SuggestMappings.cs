using JobFunnel.Catalog.Application.Tenancy;
using JobFunnel.Catalog.Domain.Taxonomy;

namespace JobFunnel.Catalog.Application.Taxonomy;

/// <summary>
/// The search agent proposes mappings for unknown Spellings and Channels (ADR 0004). A proposal
/// only waits on its Mapping Suggestion for the owner: it changes no Term, Channel or posting.
/// </summary>
public sealed class SuggestMappingsHandler(ITaxonomyRepository taxonomy, ITenantContext tenant, TimeProvider time)
{
    public const int BatchLimit = 50;

    /// <exception cref="ArgumentException">More than <see cref="BatchLimit"/> proposals.</exception>
    public async Task<IReadOnlyList<SuggestionOutcome>> HandleAsync(IReadOnlyList<ProposedMapping> proposals, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(proposals);
        if (proposals.Count > BatchLimit)
        {
            throw new ArgumentException($"At most {BatchLimit} proposals at a time.", nameof(proposals));
        }

        var outcomes = new List<SuggestionOutcome>(proposals.Count);
        foreach (var proposal in proposals)
        {
            outcomes.Add(IsWellFormed(proposal)
                ? await taxonomy.SuggestAsync(tenant.TenantId, Tidied(proposal), time.GetUtcNow(), cancellationToken)
                : SuggestionOutcome.Rejected);
        }

        return outcomes;
    }

    private static bool IsWellFormed(ProposedMapping? proposal) =>
        proposal is not null
        && Enum.IsDefined(proposal.Kind)
        && Spelling.KeyOf(proposal.RawValue).Length is > 0 and <= Spelling.MaxLength
        && (string.IsNullOrWhiteSpace(proposal.SuggestedTargetId) != string.IsNullOrWhiteSpace(proposal.SuggestedNewName))
        && (proposal.SuggestedNewName?.Length ?? 0) <= Spelling.MaxLength
        && (proposal.SuggestedTargetId?.Length ?? 0) <= 64;

    private static ProposedMapping Tidied(ProposedMapping proposal) => proposal with
    {
        RawValue = Spelling.Tidy(proposal.RawValue),
        SuggestedTargetId = string.IsNullOrWhiteSpace(proposal.SuggestedTargetId) ? null : proposal.SuggestedTargetId.Trim(),
        SuggestedNewName = string.IsNullOrWhiteSpace(proposal.SuggestedNewName) ? null : Spelling.Tidy(proposal.SuggestedNewName),
    };
}
