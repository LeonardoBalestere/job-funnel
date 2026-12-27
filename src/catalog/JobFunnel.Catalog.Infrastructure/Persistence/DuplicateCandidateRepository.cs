using JobFunnel.Catalog.Application.Duplicates;
using JobFunnel.Catalog.Domain.Duplicates;
using JobFunnel.Catalog.Domain.Postings;
using JobFunnel.Catalog.Domain.Tenancy;
using JobFunnel.Catalog.Infrastructure.Messaging;
using MongoDB.Driver;

namespace JobFunnel.Catalog.Infrastructure.Persistence;

/// <summary>
/// Duplicate Candidates in MongoDB. A merge changes the candidate, both postings, the other
/// candidates of the posting that becomes an Alias and the outbox in one transaction.
/// </summary>
internal sealed class DuplicateCandidateRepository(CatalogDatabase database) : IDuplicateCandidateRepository
{
    public async Task<IReadOnlyList<PendingDuplicate>> ListPendingAsync(TenantId tenant, CancellationToken cancellationToken)
    {
        var pending = await database.DuplicateCandidates
            .Find(c => c.TenantId == tenant.Value && c.Status == DuplicateStatus.Pending)
            .SortByDescending(c => c.DetectedAt)
            .ToListAsync(cancellationToken);
        if (pending.Count == 0)
        {
            return [];
        }

        var ids = pending.SelectMany(c => new[] { c.ExistingPostingId, c.NewPostingId }).Distinct().ToList();
        var postings = (await database.Postings
                .Find(p => p.TenantId == tenant.Value && ids.Contains(p.PostingId))
                .ToListAsync(cancellationToken))
            .ToDictionary(p => p.PostingId, JobPostingRepository.FromDocument);
        return
        [
            .. pending
                .Where(c => postings.ContainsKey(c.ExistingPostingId) && postings.ContainsKey(c.NewPostingId))
                .Select(c => new PendingDuplicate(FromDocument(c), postings[c.ExistingPostingId], postings[c.NewPostingId])),
        ];
    }

    public async Task<DuplicateCandidate?> FindAsync(TenantId tenant, Guid id, CancellationToken cancellationToken)
    {
        var document = await database.DuplicateCandidates
            .Find(c => c.TenantId == tenant.Value && c.Id == id)
            .FirstOrDefaultAsync(cancellationToken);
        return document is null ? null : FromDocument(document);
    }

    public async Task<bool> TrySaveDecisionAsync(DuplicateCandidate candidate, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        var decided = await database.DuplicateCandidates.UpdateOneAsync(
            PendingOne(candidate),
            Decision(candidate.Status, candidate.DecidedAt),
            cancellationToken: cancellationToken);
        return decided.ModifiedCount == 1;
    }

    public async Task<bool> TryMergeAsync(DuplicateCandidate candidate, JobPosting survivor, string aliasId, PostingRecataloged recataloged, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(survivor);
        ArgumentNullException.ThrowIfNull(recataloged);
        var tenant = candidate.TenantId.Value;
        using var session = await database.Client.StartSessionAsync(cancellationToken: cancellationToken);
        try
        {
            await session.WithTransactionAsync(
                async (transaction, token) =>
                {
                    var decided = await database.DuplicateCandidates.UpdateOneAsync(
                        transaction, PendingOne(candidate), Decision(candidate.Status, candidate.DecidedAt), cancellationToken: token);
                    var updated = await database.Postings.UpdateOneAsync(
                        transaction,
                        p => p.TenantId == tenant && p.PostingId == survivor.Id && p.Version == survivor.Version - 1,
                        Builders<JobPostingDocument>.Update.Set(p => p.Aliases, [.. survivor.Aliases]).Set(p => p.Version, survivor.Version),
                        cancellationToken: token);
                    var removed = await database.Postings.DeleteOneAsync(
                        transaction, p => p.TenantId == tenant && p.PostingId == aliasId, cancellationToken: token);
                    if (decided.ModifiedCount != 1 || updated.ModifiedCount != 1 || removed.DeletedCount != 1)
                    {
                        throw new ChangedMeanwhileException();
                    }

                    // Other pending pairs of the two postings are settled by this merge; the rest of
                    // the alias's pairs now compare the survivor.
                    var pair = new[] { survivor.Id, aliasId };
                    await database.DuplicateCandidates.UpdateManyAsync(
                        transaction,
                        c => c.TenantId == tenant && c.Status == DuplicateStatus.Pending && pair.Contains(c.ExistingPostingId) && pair.Contains(c.NewPostingId),
                        Decision(DuplicateStatus.Merged, candidate.DecidedAt),
                        cancellationToken: token);
                    await database.DuplicateCandidates.UpdateManyAsync(
                        transaction,
                        c => c.TenantId == tenant && c.Status == DuplicateStatus.Pending && c.ExistingPostingId == aliasId,
                        Builders<DuplicateCandidateDocument>.Update.Set(c => c.ExistingPostingId, survivor.Id),
                        cancellationToken: token);
                    await database.DuplicateCandidates.UpdateManyAsync(
                        transaction,
                        c => c.TenantId == tenant && c.Status == DuplicateStatus.Pending && c.NewPostingId == aliasId,
                        Builders<DuplicateCandidateDocument>.Update.Set(c => c.NewPostingId, survivor.Id),
                        cancellationToken: token);
                    await database.Outbox.InsertOneAsync(transaction, EventMessages.ToOutboxDocument(recataloged), cancellationToken: token);
                    return true;
                },
                cancellationToken: cancellationToken);
            return true;
        }
        catch (ChangedMeanwhileException)
        {
            return false;
        }
    }

    internal static DuplicateCandidateDocument ToDocument(DuplicateCandidate candidate) => new()
    {
        Id = candidate.Id,
        TenantId = candidate.TenantId.Value,
        ExistingPostingId = candidate.ExistingPostingId,
        NewPostingId = candidate.NewPostingId,
        Status = candidate.Status,
        DetectedAt = candidate.DetectedAt.UtcDateTime,
        DecidedAt = candidate.DecidedAt?.UtcDateTime,
    };

    private static DuplicateCandidate FromDocument(DuplicateCandidateDocument document) => DuplicateCandidate.Restore(
        document.Id,
        new TenantId(document.TenantId),
        document.ExistingPostingId,
        document.NewPostingId,
        document.Status,
        Utc(document.DetectedAt),
        document.DecidedAt is { } decided ? Utc(decided) : null);

    private static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    private static FilterDefinition<DuplicateCandidateDocument> PendingOne(DuplicateCandidate candidate) =>
        Builders<DuplicateCandidateDocument>.Filter.Where(c =>
            c.TenantId == candidate.TenantId.Value && c.Id == candidate.Id && c.Status == DuplicateStatus.Pending);

    private static UpdateDefinition<DuplicateCandidateDocument> Decision(DuplicateStatus status, DateTimeOffset? at) =>
        Builders<DuplicateCandidateDocument>.Update.Set(c => c.Status, status).Set(c => c.DecidedAt, at?.UtcDateTime);

    private sealed class ChangedMeanwhileException : Exception
    {
        public ChangedMeanwhileException()
            : base("The candidate or one of its postings changed meanwhile.")
        {
        }
    }
}
