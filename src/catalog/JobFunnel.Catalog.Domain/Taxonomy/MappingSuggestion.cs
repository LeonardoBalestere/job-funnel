namespace JobFunnel.Catalog.Domain.Taxonomy;

/// <summary>
/// Whether a Mapping Suggestion is about a Term's Spelling or a Channel.
/// </summary>
public enum SuggestionKind
{
    Term,
    Channel,
}

public enum SuggestionStatus
{
    Pending,
    Approved,
    Merged,
    Ignored,
}
