using JobFunnel.Catalog.Domain.Taxonomy;

namespace JobFunnel.Catalog.Domain.Postings;

/// <summary>
/// A term as a Job Posting states it: its Spelling, as received, and its Requirement Level.
/// </summary>
public sealed record PostingTerm(string Spelling, RequirementLevel Level);

/// <summary>
/// A posting's term as the Taxonomy resolves it: the Term's id and canonical name, or no id and the
/// Spelling itself while the Spelling is pending.
/// </summary>
public sealed record ClassifiedTerm(string Spelling, RequirementLevel Level, string? TermId, string Name)
{
    public bool IsPending => TermId is null;
}

/// <summary>
/// A posting's terms and Channel, resolved against the Taxonomy when it was cataloged or last
/// recataloged. A pending Channel has no id and keeps its raw name.
/// </summary>
public sealed record PostingClassification(IReadOnlyList<ClassifiedTerm> Terms, string? ChannelId, string ChannelName)
{
    /// <summary>
    /// The terms' names, canonical once known, without repeats.
    /// </summary>
    public IReadOnlyList<string> TermNames => [.. Terms.Select(term => term.Name).Distinct(StringComparer.Ordinal)];

    /// <summary>
    /// Whether the two resolve every term and the Channel alike.
    /// </summary>
    public bool IsSameAs(PostingClassification other) =>
        other is not null && ChannelId == other.ChannelId && ChannelName == other.ChannelName && Terms.SequenceEqual(other.Terms);

    public static PostingClassification Of(JobPostingDetails details, TaxonomyMatches matches)
    {
        ArgumentNullException.ThrowIfNull(details);
        ArgumentNullException.ThrowIfNull(matches);
        var terms = details.Terms
            .Select(term => matches.TermFor(term.Spelling) is { } known
                ? new ClassifiedTerm(term.Spelling, term.Level, known.Id, known.Name)
                : new ClassifiedTerm(term.Spelling, term.Level, null, term.Spelling))
            .ToList();
        var channel = string.IsNullOrEmpty(details.Channel) ? null : matches.ChannelFor(details.Channel);
        return new PostingClassification(terms, channel?.Id, channel?.Name ?? details.Channel);
    }
}
