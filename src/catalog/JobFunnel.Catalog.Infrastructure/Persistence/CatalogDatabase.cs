using MongoDB.Driver;

namespace JobFunnel.Catalog.Infrastructure.Persistence;

/// <summary>
/// Catalog's MongoDB database (ADR 0006), on a single-node replica set, since a posting and its
/// event are written in one transaction.
/// </summary>
public sealed class CatalogDatabase
{
    public const string DatabaseName = "catalog";
    internal const string PostingsCollection = "postings";
    internal const string OutboxCollection = "outbox";
    internal const string IngestionQuotaCollection = "ingestion_quota";
    internal const string DuplicateCandidatesCollection = "duplicate_candidates";
    internal const string TermsCollection = "terms";
    internal const string ChannelsCollection = "channels";
    internal const string MappingSuggestionsCollection = "mapping_suggestions";
    internal const string PostingIndexName = "tenant_posting";

    public CatalogDatabase(IMongoClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        Client = client;
        var database = client.GetDatabase(DatabaseName);
        Postings = database.GetCollection<JobPostingDocument>(PostingsCollection);
        Outbox = database.GetCollection<OutboxDocument>(OutboxCollection);
        IngestionQuota = database.GetCollection<IngestionQuotaDocument>(IngestionQuotaCollection);
        DuplicateCandidates = database.GetCollection<DuplicateCandidateDocument>(DuplicateCandidatesCollection);
        Terms = database.GetCollection<TermDocument>(TermsCollection);
        Channels = database.GetCollection<ChannelDocument>(ChannelsCollection);
        MappingSuggestions = database.GetCollection<MappingSuggestionDocument>(MappingSuggestionsCollection);
    }

    public IMongoClient Client { get; }

    internal IMongoCollection<JobPostingDocument> Postings { get; }

    internal IMongoCollection<OutboxDocument> Outbox { get; }

    internal IMongoCollection<IngestionQuotaDocument> IngestionQuota { get; }

    internal IMongoCollection<DuplicateCandidateDocument> DuplicateCandidates { get; }

    internal IMongoCollection<TermDocument> Terms { get; }

    internal IMongoCollection<ChannelDocument> Channels { get; }

    internal IMongoCollection<MappingSuggestionDocument> MappingSuggestions { get; }

    /// <summary>
    /// Creates the collections' indexes; a no-op when they exist. Every process runs it as it starts.
    /// </summary>
    public async Task EnsureIndexesAsync(CancellationToken cancellationToken)
    {
        // A posting is unique per tenant: its id is derived from its link.
        await Postings.Indexes.CreateOneAsync(
            new CreateIndexModel<JobPostingDocument>(
                Builders<JobPostingDocument>.IndexKeys.Ascending(p => p.TenantId).Ascending(p => p.PostingId),
                new CreateIndexOptions { Unique = true, Name = PostingIndexName }),
            cancellationToken: cancellationToken);

        // An alias resolves to its posting, within the tenant.
        await Postings.Indexes.CreateOneAsync(
            new CreateIndexModel<JobPostingDocument>(
                Builders<JobPostingDocument>.IndexKeys.Ascending(p => p.TenantId).Ascending(p => p.Aliases),
                new CreateIndexOptions { Name = "tenant_alias" }),
            cancellationToken: cancellationToken);

        // Duplicate detection looks a new posting's company and title up among the tenant's.
        await Postings.Indexes.CreateOneAsync(
            new CreateIndexModel<JobPostingDocument>(
                Builders<JobPostingDocument>.IndexKeys.Ascending(p => p.TenantId).Ascending(p => p.MatchKey),
                new CreateIndexOptions { Name = "tenant_match" }),
            cancellationToken: cancellationToken);
        await FillMatchKeysAsync(cancellationToken);

        // A Spelling belongs to one Term, and a Channel name to one Channel, within the tenant.
        await Terms.Indexes.CreateOneAsync(
            new CreateIndexModel<TermDocument>(
                Builders<TermDocument>.IndexKeys.Ascending(t => t.TenantId).Ascending(t => t.Keys),
                new CreateIndexOptions { Unique = true, Name = "tenant_spelling" }),
            cancellationToken: cancellationToken);
        await Channels.Indexes.CreateOneAsync(
            new CreateIndexModel<ChannelDocument>(
                Builders<ChannelDocument>.IndexKeys.Ascending(c => c.TenantId).Ascending(c => c.Keys),
                new CreateIndexOptions { Unique = true, Name = "tenant_spelling" }),
            cancellationToken: cancellationToken);

        // Pending Spellings and Channels are found through the postings carrying them.
        await Postings.Indexes.CreateOneAsync(
            new CreateIndexModel<JobPostingDocument>(
                Builders<JobPostingDocument>.IndexKeys.Ascending(p => p.TenantId).Ascending("Terms.Key"),
                new CreateIndexOptions { Name = "tenant_term" }),
            cancellationToken: cancellationToken);
        await Postings.Indexes.CreateOneAsync(
            new CreateIndexModel<JobPostingDocument>(
                Builders<JobPostingDocument>.IndexKeys.Ascending(p => p.TenantId).Ascending(p => p.ChannelKey),
                new CreateIndexOptions { Name = "tenant_channel" }),
            cancellationToken: cancellationToken);
        await ClassifyEarlierPostingsAsync(cancellationToken);

        // The owner lists the pending candidates, newest first.
        await DuplicateCandidates.Indexes.CreateOneAsync(
            new CreateIndexModel<DuplicateCandidateDocument>(
                Builders<DuplicateCandidateDocument>.IndexKeys.Ascending(c => c.TenantId).Ascending(c => c.Status).Descending(c => c.DetectedAt),
                new CreateIndexOptions { Name = "tenant_status" }),
            cancellationToken: cancellationToken);

        // A day's count is kept a day after the day ends, then removed.
        await IngestionQuota.Indexes.CreateOneAsync(
            new CreateIndexModel<IngestionQuotaDocument>(
                Builders<IngestionQuotaDocument>.IndexKeys.Ascending(q => q.ExpiresAt),
                new CreateIndexOptions { Name = "expiry", ExpireAfter = TimeSpan.Zero }),
            cancellationToken: cancellationToken);

        // What the publisher reads: the events not yet confirmed, oldest first.
        await Outbox.Indexes.CreateOneAsync(
            new CreateIndexModel<OutboxDocument>(
                Builders<OutboxDocument>.IndexKeys.Ascending(m => m.PublishedAt).Ascending(m => m.Id),
                new CreateIndexOptions { Name = "unpublished" }),
            cancellationToken: cancellationToken);
    }

    // Postings stored before the Taxonomy had bare strings as terms and no channel key: they get
    // their terms as pending Spellings, Mentioned, and their channel as pending, once. A posting
    // whose terms are all documents and that has a channel key is left as it is.
    private async Task ClassifyEarlierPostingsAsync(CancellationToken cancellationToken)
    {
        var earlier = Builders<JobPostingDocument>.Filter.Or(
            new BsonDocumentFilterDefinition<JobPostingDocument>(new MongoDB.Bson.BsonDocument("Terms", new MongoDB.Bson.BsonDocument("$type", "string"))),
            Builders<JobPostingDocument>.Filter.Exists(p => p.ChannelKey, exists: false));
        var postings = await Postings.Find(earlier).ToListAsync(cancellationToken);
        foreach (var posting in postings)
        {
            await Postings.UpdateOneAsync(
                p => p.Id == posting.Id && p.Version == posting.Version,
                Builders<JobPostingDocument>.Update
                    .Set(p => p.Terms, posting.Terms)
                    .Set(p => p.ChannelKey, Domain.Taxonomy.Spelling.KeyOf(posting.Channel))
                    .Set(p => p.ChannelName, posting.ChannelName ?? posting.Channel),
                cancellationToken: cancellationToken);
        }
    }

    // Postings stored before duplicate detection get their key once; afterwards none lacks it.
    private async Task FillMatchKeysAsync(CancellationToken cancellationToken)
    {
        var missing = await Postings
            .Find(Builders<JobPostingDocument>.Filter.Exists(p => p.MatchKey, exists: false))
            .ToListAsync(cancellationToken);
        foreach (var posting in missing)
        {
            await Postings.UpdateOneAsync(
                p => p.Id == posting.Id,
                Builders<JobPostingDocument>.Update.Set(p => p.MatchKey, Domain.Postings.PostingMatch.KeyOf(posting.Company, posting.Title)),
                cancellationToken: cancellationToken);
        }
    }
}
