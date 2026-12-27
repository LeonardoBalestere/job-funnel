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
    internal const string PostingIndexName = "tenant_posting";

    public CatalogDatabase(IMongoClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        Client = client;
        var database = client.GetDatabase(DatabaseName);
        Postings = database.GetCollection<JobPostingDocument>(PostingsCollection);
        Outbox = database.GetCollection<OutboxDocument>(OutboxCollection);
    }

    public IMongoClient Client { get; }

    internal IMongoCollection<JobPostingDocument> Postings { get; }

    internal IMongoCollection<OutboxDocument> Outbox { get; }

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

        // What the publisher reads: the events not yet confirmed, oldest first.
        await Outbox.Indexes.CreateOneAsync(
            new CreateIndexModel<OutboxDocument>(
                Builders<OutboxDocument>.IndexKeys.Ascending(m => m.PublishedAt).Ascending(m => m.Id),
                new CreateIndexOptions { Name = "unpublished" }),
            cancellationToken: cancellationToken);
    }
}
