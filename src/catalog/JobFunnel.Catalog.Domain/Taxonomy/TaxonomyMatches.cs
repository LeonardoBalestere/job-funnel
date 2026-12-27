namespace JobFunnel.Catalog.Domain.Taxonomy;

/// <summary>
/// A Term or Channel a spelling resolves to: its id and canonical name.
/// </summary>
public sealed record TaxonomyEntry(string Id, string Name);

/// <summary>
/// What the Taxonomy knows of the spellings and channel of one posting, keyed by
/// <see cref="Spelling.KeyOf"/>; a key it lacks is pending.
/// </summary>
public sealed class TaxonomyMatches
{
    public static readonly TaxonomyMatches None = new(new Dictionary<string, TaxonomyEntry>(), new Dictionary<string, TaxonomyEntry>());

    private readonly IReadOnlyDictionary<string, TaxonomyEntry> _terms;
    private readonly IReadOnlyDictionary<string, TaxonomyEntry> _channels;

    public TaxonomyMatches(IReadOnlyDictionary<string, TaxonomyEntry> terms, IReadOnlyDictionary<string, TaxonomyEntry> channels)
    {
        ArgumentNullException.ThrowIfNull(terms);
        ArgumentNullException.ThrowIfNull(channels);
        _terms = terms;
        _channels = channels;
    }

    public TaxonomyEntry? TermFor(string spelling) => _terms.GetValueOrDefault(Spelling.KeyOf(spelling));

    public TaxonomyEntry? ChannelFor(string channel) => _channels.GetValueOrDefault(Spelling.KeyOf(channel));
}
