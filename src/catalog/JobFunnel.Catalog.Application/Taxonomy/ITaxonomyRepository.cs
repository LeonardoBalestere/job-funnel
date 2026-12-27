using JobFunnel.Catalog.Domain.Taxonomy;
using JobFunnel.Catalog.Domain.Tenancy;

namespace JobFunnel.Catalog.Application.Taxonomy;

/// <summary>
/// The current tenant's Taxonomy: its Terms, Channels and Mapping Suggestions.
/// </summary>
public interface ITaxonomyRepository
{
    /// <summary>
    /// The Terms that <paramref name="spellings"/> resolve to and the Channel
    /// <paramref name="channel"/> resolves to, as far as the Taxonomy knows them.
    /// </summary>
    Task<TaxonomyMatches> FindMatchesAsync(TenantId tenant, IEnumerable<string> spellings, string channel, CancellationToken cancellationToken);

    /// <summary>
    /// Every Term with its Spellings and every Channel with its aliases.
    /// </summary>
    Task<TaxonomyListing> ListAsync(TenantId tenant, CancellationToken cancellationToken);

    /// <summary>
    /// Records the search agent's proposed mapping for <paramref name="suggestion"/>'s raw value,
    /// unless the raw value is already known, decided, or carries a proposal.
    /// </summary>
    Task<SuggestionOutcome> SuggestAsync(TenantId tenant, ProposedMapping suggestion, DateTimeOffset at, CancellationToken cancellationToken);
}

public sealed record TermListing(string Id, string Name, string Category, IReadOnlyList<string> Spellings);

public sealed record ChannelListing(string Id, string Name, IReadOnlyList<string> Aliases);

public sealed record TaxonomyListing(IReadOnlyList<TermListing> Terms, IReadOnlyList<ChannelListing> Channels);

/// <summary>
/// The search agent's proposal for an unknown Spelling or Channel: an existing Term or Channel,
/// by id, or a name for a new one.
/// </summary>
public sealed record ProposedMapping(SuggestionKind Kind, string RawValue, string? SuggestedTargetId, string? SuggestedNewName);

public enum SuggestionOutcome
{
    /// <summary>
    /// Stored on the raw value's Mapping Suggestion, for the owner to decide.
    /// </summary>
    Recorded,

    /// <summary>
    /// The raw value is already a Spelling or Channel of the Taxonomy; nothing changed.
    /// </summary>
    AlreadyKnown,

    /// <summary>
    /// The owner already decided the raw value, or a proposal for it was recorded before; nothing changed.
    /// </summary>
    AlreadySuggested,

    /// <summary>
    /// The proposal names a Term or Channel that does not exist, or neither a target nor a name; nothing changed.
    /// </summary>
    Rejected,
}
