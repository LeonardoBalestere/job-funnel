using JobFunnel.Catalog.Application.Taxonomy;
using JobFunnel.Catalog.Domain.Taxonomy;
using JobFunnel.Catalog.Domain.Tenancy;
using MongoDB.Driver;

namespace JobFunnel.Catalog.Infrastructure.Persistence;

/// <summary>
/// The Taxonomy in MongoDB: Terms and Channels looked up by their spelling keys, and Mapping
/// Suggestions stored only once they hold a proposal or a decision.
/// </summary>
internal sealed class TaxonomyRepository(CatalogDatabase database) : ITaxonomyRepository
{
    public Task<TaxonomyMatches> FindMatchesAsync(TenantId tenant, IEnumerable<string> spellings, string channel, CancellationToken cancellationToken) =>
        FindMatchesAsync(database, session: null, tenant.Value, spellings, channel, cancellationToken);

    /// <summary>
    /// What the Taxonomy knows of <paramref name="spellings"/> and <paramref name="channel"/>,
    /// within <paramref name="session"/>'s transaction when there is one.
    /// </summary>
    internal static async Task<TaxonomyMatches> FindMatchesAsync(
        CatalogDatabase database, IClientSessionHandle? session, Guid tenant, IEnumerable<string> spellings, string channel, CancellationToken cancellationToken)
    {
        var keys = spellings.Select(Spelling.KeyOf).Where(key => key.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        var channelKey = Spelling.KeyOf(channel);
        var termFilter = Builders<TermDocument>.Filter.Eq(t => t.TenantId, tenant) & Builders<TermDocument>.Filter.AnyIn(t => t.Keys, keys);
        var channelFilter = Builders<ChannelDocument>.Filter.Eq(c => c.TenantId, tenant) & Builders<ChannelDocument>.Filter.AnyEq(c => c.Keys, channelKey);
        var terms = keys.Count == 0
            ? []
            : await (session is null ? database.Terms.Find(termFilter) : database.Terms.Find(session, termFilter)).ToListAsync(cancellationToken);
        var channels = channelKey.Length == 0
            ? []
            : await (session is null ? database.Channels.Find(channelFilter) : database.Channels.Find(session, channelFilter)).ToListAsync(cancellationToken);
        return new TaxonomyMatches(
            KeyedEntries(terms.Select(t => (t.Keys, new TaxonomyEntry(t.Id, t.Name)))),
            KeyedEntries(channels.Select(c => (c.Keys, new TaxonomyEntry(c.Id, c.Name)))));
    }

    public async Task<TaxonomyListing> ListAsync(TenantId tenant, CancellationToken cancellationToken)
    {
        var terms = await database.Terms.Find(t => t.TenantId == tenant.Value).SortBy(t => t.Name).ToListAsync(cancellationToken);
        var channels = await database.Channels.Find(c => c.TenantId == tenant.Value).SortBy(c => c.Name).ToListAsync(cancellationToken);
        return new TaxonomyListing(
            [.. terms.Select(t => new TermListing(t.Id, t.Name, t.Category, t.Spellings))],
            [.. channels.Select(c => new ChannelListing(c.Id, c.Name, c.Aliases))]);
    }

    public async Task<SuggestionOutcome> SuggestAsync(TenantId tenant, ProposedMapping suggestion, DateTimeOffset at, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(suggestion);
        var key = Spelling.KeyOf(suggestion.RawValue);
        var known = suggestion.Kind == SuggestionKind.Term
            ? await database.Terms.Find(t => t.TenantId == tenant.Value && t.Keys.Contains(key)).AnyAsync(cancellationToken)
            : await database.Channels.Find(c => c.TenantId == tenant.Value && c.Keys.Contains(key)).AnyAsync(cancellationToken);
        if (known)
        {
            return SuggestionOutcome.AlreadyKnown;
        }

        if (suggestion.SuggestedTargetId is { } target && !await TargetExistsAsync(tenant, suggestion.Kind, target, cancellationToken))
        {
            return SuggestionOutcome.Rejected;
        }

        // The first proposal for a raw value stays: a later one, or one after the owner decided,
        // changes nothing.
        var id = MappingSuggestionDocument.IdOf(tenant.Value, suggestion.Kind, key);
        var filter = Builders<MappingSuggestionDocument>.Filter.Eq(s => s.Id, id)
            & Builders<MappingSuggestionDocument>.Filter.Eq(s => s.Status, SuggestionStatus.Pending)
            & Builders<MappingSuggestionDocument>.Filter.Eq(s => s.SuggestedAt, null);
        var update = Builders<MappingSuggestionDocument>.Update
            .SetOnInsert(s => s.TenantId, tenant.Value)
            .SetOnInsert(s => s.Kind, suggestion.Kind)
            .SetOnInsert(s => s.Key, key)
            .SetOnInsert(s => s.RawValue, suggestion.RawValue)
            .Set(s => s.SuggestedTargetId, suggestion.SuggestedTargetId)
            .Set(s => s.SuggestedNewName, suggestion.SuggestedNewName)
            .Set(s => s.SuggestedAt, at.UtcDateTime);
        try
        {
            await database.MappingSuggestions.UpdateOneAsync(filter, update, new UpdateOptions { IsUpsert = true }, cancellationToken);
            return SuggestionOutcome.Recorded;
        }
        catch (MongoWriteException exception) when (exception.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            // The raw value has a document that the filter left out: decided, or already proposed.
            return SuggestionOutcome.AlreadySuggested;
        }
    }

    private Task<bool> TargetExistsAsync(TenantId tenant, SuggestionKind kind, string id, CancellationToken cancellationToken) =>
        kind == SuggestionKind.Term
            ? database.Terms.Find(t => t.TenantId == tenant.Value && t.Id == id).AnyAsync(cancellationToken)
            : database.Channels.Find(c => c.TenantId == tenant.Value && c.Id == id).AnyAsync(cancellationToken);

    private static Dictionary<string, TaxonomyEntry> KeyedEntries(IEnumerable<(List<string> Keys, TaxonomyEntry Entry)> entries)
    {
        var keyed = new Dictionary<string, TaxonomyEntry>(StringComparer.Ordinal);
        foreach (var (keys, entry) in entries)
        {
            foreach (var key in keys)
            {
                keyed[key] = entry;
            }
        }

        return keyed;
    }
}
