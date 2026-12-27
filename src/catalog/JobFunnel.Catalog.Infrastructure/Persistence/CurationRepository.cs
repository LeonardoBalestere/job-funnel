using JobFunnel.Catalog.Application.Taxonomy;
using JobFunnel.Catalog.Domain.Taxonomy;
using JobFunnel.Catalog.Domain.Tenancy;
using JobFunnel.Catalog.Infrastructure.Messaging;
using MongoDB.Bson;
using MongoDB.Driver;

namespace JobFunnel.Catalog.Infrastructure.Persistence;

/// <summary>
/// The owner's Curation in MongoDB. A decision, the Terms or Channels it changes, the postings it
/// recatalogs and their events are written in one transaction, so a posting never resolves
/// against a Taxonomy it was not recataloged for, and a restart midway leaves nothing half done.
/// </summary>
internal sealed class CurationRepository(CatalogDatabase database) : ICurationRepository
{
    public async Task<IReadOnlyList<PendingSuggestion>> ListPendingAsync(TenantId tenant, CancellationToken cancellationToken)
    {
        var tenantValue = new BsonBinaryData(tenant.Value, GuidRepresentation.Standard);
        var terms = await database.Postings.Aggregate(
            PipelineDefinition<JobPostingDocument, BsonDocument>.Create(
            [
                new BsonDocument("$match", new BsonDocument("TenantId", tenantValue)),
                new BsonDocument("$sort", new BsonDocument("CatalogedAt", 1)),
                new BsonDocument("$unwind", "$Terms"),
                new BsonDocument("$match", new BsonDocument("Terms.TermId", BsonNull.Value)),
                new BsonDocument("$group", new BsonDocument
                {
                    ["_id"] = "$Terms.Key",
                    ["raw"] = new BsonDocument("$first", "$Terms.Spelling"),
                    ["postings"] = new BsonDocument("$addToSet", "$_id"),
                }),
            ]),
            cancellationToken: cancellationToken).ToListAsync(cancellationToken);
        var channels = await database.Postings.Aggregate(
            PipelineDefinition<JobPostingDocument, BsonDocument>.Create(
            [
                new BsonDocument("$match", new BsonDocument
                {
                    ["TenantId"] = tenantValue,
                    ["ChannelId"] = BsonNull.Value,
                    ["ChannelKey"] = new BsonDocument { ["$exists"] = true, ["$nin"] = new BsonArray { "", BsonNull.Value } },
                }),
                new BsonDocument("$sort", new BsonDocument("CatalogedAt", 1)),
                new BsonDocument("$group", new BsonDocument
                {
                    ["_id"] = "$ChannelKey",
                    ["raw"] = new BsonDocument("$first", "$Channel"),
                    ["postings"] = new BsonDocument("$addToSet", "$_id"),
                }),
            ]),
            cancellationToken: cancellationToken).ToListAsync(cancellationToken);

        var stored = (await database.MappingSuggestions.Find(s => s.TenantId == tenant.Value).ToListAsync(cancellationToken))
            .ToDictionary(s => (s.Kind, s.Key));
        var targetIds = stored.Values.Where(s => s.SuggestedTargetId is not null).Select(s => s.SuggestedTargetId!).Distinct().ToList();
        var targetNames = (await database.Terms.Find(t => t.TenantId == tenant.Value && targetIds.Contains(t.Id)).Project(t => new { t.Id, t.Name }).ToListAsync(cancellationToken))
            .Select(t => (SuggestionKind.Term, t.Id, t.Name))
            .Concat((await database.Channels.Find(c => c.TenantId == tenant.Value && targetIds.Contains(c.Id)).Project(c => new { c.Id, c.Name }).ToListAsync(cancellationToken))
                .Select(c => (SuggestionKind.Channel, c.Id, c.Name)))
            .ToDictionary(t => (t.Item1, t.Id), t => t.Name);

        return
        [
            .. terms.Select(group => (Kind: SuggestionKind.Term, Group: group))
                .Concat(channels.Select(group => (Kind: SuggestionKind.Channel, Group: group)))
                .Select(entry =>
                {
                    var key = entry.Group["_id"].AsString;
                    var suggestion = stored.GetValueOrDefault((entry.Kind, key));
                    return (entry.Kind, Key: key, Raw: entry.Group["raw"].AsString, Count: entry.Group["postings"].AsBsonArray.Count, Suggestion: suggestion);
                })
                .Where(entry => entry.Key.Length > 0 && entry.Suggestion is null or { Status: SuggestionStatus.Pending })
                .Select(entry => new PendingSuggestion(
                    entry.Kind,
                    entry.Suggestion?.RawValue ?? entry.Raw,
                    entry.Count,
                    entry.Suggestion?.SuggestedTargetId,
                    entry.Suggestion?.SuggestedTargetId is { } target ? targetNames.GetValueOrDefault((entry.Kind, target)) : null,
                    entry.Suggestion?.SuggestedNewName))
                .OrderByDescending(p => p.Occurrences)
                .ThenBy(p => p.RawValue, StringComparer.Ordinal),
        ];
    }

    public async Task<IReadOnlyList<CuratedTerm>> ListTermsAsync(TenantId tenant, CancellationToken cancellationToken)
    {
        var terms = await database.Terms.Find(t => t.TenantId == tenant.Value).SortBy(t => t.Name).ToListAsync(cancellationToken);
        var counts = (await database.Postings.Aggregate(
                PipelineDefinition<JobPostingDocument, BsonDocument>.Create(
                [
                    new BsonDocument("$match", new BsonDocument("TenantId", new BsonBinaryData(tenant.Value, GuidRepresentation.Standard))),
                    new BsonDocument("$unwind", "$Terms"),
                    new BsonDocument("$match", new BsonDocument("Terms.TermId", new BsonDocument("$ne", BsonNull.Value))),
                    new BsonDocument("$group", new BsonDocument { ["_id"] = "$Terms.TermId", ["postings"] = new BsonDocument("$addToSet", "$_id") }),
                ]),
                cancellationToken: cancellationToken).ToListAsync(cancellationToken))
            .ToDictionary(g => g["_id"].AsString, g => g["postings"].AsBsonArray.Count);
        return
        [
            .. terms.Select(t => new CuratedTerm(
                t.Id,
                t.Name,
                t.Category,
                t.Spellings,
                t.Coverage,
                t.Evidence,
                counts.GetValueOrDefault(t.Id),
                new DateTimeOffset(DateTime.SpecifyKind(t.UpdatedAt, DateTimeKind.Utc)))),
        ];
    }

    public async Task<IReadOnlyList<ChannelListing>> ListChannelsAsync(TenantId tenant, CancellationToken cancellationToken) =>
    [
        .. (await database.Channels.Find(c => c.TenantId == tenant.Value).SortBy(c => c.Name).ToListAsync(cancellationToken))
            .Select(c => new ChannelListing(c.Id, c.Name, c.Aliases)),
    ];

    public Task<CurationResult> DecideAsync(TenantId tenant, SuggestionDecision decision, DateTimeOffset at, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(decision);
        var key = Spelling.KeyOf(decision.RawValue);
        return InTransactionAsync(async (session, token) =>
        {
            var suggestionId = MappingSuggestionDocument.IdOf(tenant.Value, decision.Kind, key);
            var suggestion = await database.MappingSuggestions.Find(session, s => s.Id == suggestionId).FirstOrDefaultAsync(token);
            if (suggestion is { Status: not SuggestionStatus.Pending } || !await IsPendingAsync(session, tenant.Value, decision.Kind, key, token))
            {
                return new CurationResult(CurationOutcome.NotFound);
            }

            string? id = null;
            if (decision.Action != SuggestionAction.Ignore)
            {
                id = decision.Kind == SuggestionKind.Term
                    ? await ApproveOrMapTermAsync(session, tenant, decision, suggestion, at, token)
                    : await ApproveOrMapChannelAsync(session, tenant.Value, decision, suggestion, token);
                if (id is null)
                {
                    return new CurationResult(CurationOutcome.NotFound);
                }
            }

            await database.MappingSuggestions.UpdateOneAsync(
                session,
                s => s.Id == suggestionId,
                Builders<MappingSuggestionDocument>.Update
                    .SetOnInsert(s => s.TenantId, tenant.Value)
                    .SetOnInsert(s => s.Kind, decision.Kind)
                    .SetOnInsert(s => s.Key, key)
                    .SetOnInsert(s => s.RawValue, decision.RawValue)
                    .Set(s => s.Status, decision.Action switch
                    {
                        SuggestionAction.Approve => SuggestionStatus.Approved,
                        SuggestionAction.Map => SuggestionStatus.Merged,
                        _ => SuggestionStatus.Ignored,
                    })
                    .Set(s => s.DecidedAt, at.UtcDateTime),
                new UpdateOptions { IsUpsert = true },
                token);

            var recataloged = decision.Action == SuggestionAction.Ignore
                ? 0
                : await RecatalogAsync(
                    session,
                    tenant.Value,
                    decision.Kind == SuggestionKind.Term
                        ? Builders<JobPostingDocument>.Filter.ElemMatch(p => p.Terms, t => t.Key == key)
                        : Builders<JobPostingDocument>.Filter.Eq(p => p.ChannelKey, key),
                    at,
                    token);
            return new CurationResult(CurationOutcome.Done, id, recataloged);
        }, cancellationToken);
    }

    public Task<CurationResult> SetCoverageAsync(TenantId tenant, string termId, Coverage coverage, string evidence, DateTimeOffset at, CancellationToken cancellationToken) =>
        InTransactionAsync(async (session, token) =>
        {
            var term = await database.Terms.FindOneAndUpdateAsync<TermDocument>(
                session,
                t => t.TenantId == tenant.Value && t.Id == termId,
                Builders<TermDocument>.Update.Set(t => t.Coverage, coverage).Set(t => t.Evidence, evidence).Set(t => t.UpdatedAt, at.UtcDateTime).Inc(t => t.Version, 1),
                new FindOneAndUpdateOptions<TermDocument, TermDocument> { ReturnDocument = ReturnDocument.After },
                token);
            if (term is null)
            {
                return new CurationResult(CurationOutcome.NotFound);
            }

            await AnnounceAsync(session, term, at, mergedInto: null, token);
            return new CurationResult(CurationOutcome.Done, term.Id);
        }, cancellationToken);

    public Task<CurationResult> MergeTermsAsync(TenantId tenant, string sourceTermId, string targetTermId, DateTimeOffset at, CancellationToken cancellationToken) =>
        InTransactionAsync(async (session, token) =>
        {
            var source = await database.Terms.FindOneAndDeleteAsync(session, t => t.TenantId == tenant.Value && t.Id == sourceTermId, cancellationToken: token);
            if (source is null)
            {
                return new CurationResult(CurationOutcome.NotFound);
            }

            var target = await database.Terms.FindOneAndUpdateAsync<TermDocument>(
                session,
                t => t.TenantId == tenant.Value && t.Id == targetTermId,
                Builders<TermDocument>.Update
                    .AddToSetEach(t => t.Spellings, source.Spellings)
                    .AddToSetEach(t => t.Keys, source.Keys)
                    .Set(t => t.UpdatedAt, at.UtcDateTime)
                    .Inc(t => t.Version, 1),
                new FindOneAndUpdateOptions<TermDocument, TermDocument> { ReturnDocument = ReturnDocument.After },
                token);
            if (target is null)
            {
                throw new NothingToChangeException();
            }

            source.Version++;
            await AnnounceAsync(session, source, at, mergedInto: target.Id, token);
            await AnnounceAsync(session, target, at, mergedInto: null, token);
            var recataloged = await RecatalogAsync(session, tenant.Value, Builders<JobPostingDocument>.Filter.ElemMatch(p => p.Terms, t => t.TermId == source.Id), at, token);
            return new CurationResult(CurationOutcome.Done, target.Id, recataloged);
        }, cancellationToken);

    // A Term made from the raw value, or the raw value added to an existing Term; the Term's id,
    // or null when the target does not exist.
    private async Task<string?> ApproveOrMapTermAsync(
        IClientSessionHandle session, TenantId tenant, SuggestionDecision decision, MappingSuggestionDocument? suggestion, DateTimeOffset at, CancellationToken token)
    {
        TermDocument? term;
        if (decision.Action == SuggestionAction.Approve)
        {
            var name = decision.Name ?? suggestion?.SuggestedNewName ?? decision.RawValue;
            term = new TermDocument
            {
                Id = Guid.CreateVersion7(at).ToString("N"),
                TenantId = tenant.Value,
                Name = name,
                Category = decision.Category ?? "",
                Spellings = [.. new[] { name, decision.RawValue }.DistinctBy(Spelling.KeyOf)],
                Keys = [.. new[] { name, decision.RawValue }.Select(Spelling.KeyOf).Distinct(StringComparer.Ordinal)],
                Coverage = Coverage.Unconfirmed,
                Evidence = "",
                UpdatedAt = at.UtcDateTime,
                Version = 1,
            };
            await database.Terms.InsertOneAsync(session, term, cancellationToken: token);
        }
        else
        {
            term = await database.Terms.FindOneAndUpdateAsync<TermDocument>(
                session,
                t => t.TenantId == tenant.Value && t.Id == decision.TargetId,
                Builders<TermDocument>.Update
                    .AddToSet(t => t.Spellings, decision.RawValue)
                    .AddToSet(t => t.Keys, Spelling.KeyOf(decision.RawValue))
                    .Set(t => t.UpdatedAt, at.UtcDateTime)
                    .Inc(t => t.Version, 1),
                new FindOneAndUpdateOptions<TermDocument, TermDocument> { ReturnDocument = ReturnDocument.After },
                token);
            if (term is null)
            {
                return null;
            }
        }

        await AnnounceAsync(session, term, at, mergedInto: null, token);
        return term.Id;
    }

    private async Task<string?> ApproveOrMapChannelAsync(
        IClientSessionHandle session, Guid tenant, SuggestionDecision decision, MappingSuggestionDocument? suggestion, CancellationToken token)
    {
        if (decision.Action == SuggestionAction.Approve)
        {
            var name = decision.Name ?? suggestion?.SuggestedNewName ?? decision.RawValue;
            var channel = new ChannelDocument
            {
                Id = Guid.CreateVersion7().ToString("N"),
                TenantId = tenant,
                Name = name,
                Aliases = [.. new[] { decision.RawValue }.Where(raw => Spelling.KeyOf(raw) != Spelling.KeyOf(name))],
                Keys = [.. new[] { name, decision.RawValue }.Select(Spelling.KeyOf).Distinct(StringComparer.Ordinal)],
            };
            await database.Channels.InsertOneAsync(session, channel, cancellationToken: token);
            return channel.Id;
        }

        var mapped = await database.Channels.FindOneAndUpdateAsync<ChannelDocument>(
            session,
            c => c.TenantId == tenant && c.Id == decision.TargetId,
            Builders<ChannelDocument>.Update.AddToSet(c => c.Aliases, decision.RawValue).AddToSet(c => c.Keys, Spelling.KeyOf(decision.RawValue)),
            cancellationToken: token);
        return mapped?.Id;
    }

    // Whether some posting of the tenant carries the raw value unresolved.
    private Task<bool> IsPendingAsync(IClientSessionHandle session, Guid tenant, SuggestionKind kind, string key, CancellationToken token) =>
        kind == SuggestionKind.Term
            ? database.Postings.Find(session, p => p.TenantId == tenant && p.Terms.Any(t => t.Key == key && t.TermId == null)).AnyAsync(token)
            : database.Postings.Find(session, p => p.TenantId == tenant && p.ChannelKey == key && p.ChannelId == null).AnyAsync(token);

    private Task AnnounceAsync(IClientSessionHandle session, TermDocument term, DateTimeOffset at, string? mergedInto, CancellationToken token) =>
        database.Outbox.InsertOneAsync(
            session,
            EventMessages.ToOutboxDocument(new TaxonomyChanged(
                Guid.CreateVersion7(at), new TenantId(term.TenantId), at, term.Id, term.Version, term.Name, term.Category, term.Coverage, mergedInto)),
            cancellationToken: token);

    // Re-resolves the tenant's postings that match the filter against the Taxonomy as the
    // transaction sees it, and announces each that changed with PostingRecataloged.
    private async Task<int> RecatalogAsync(IClientSessionHandle session, Guid tenant, FilterDefinition<JobPostingDocument> filter, DateTimeOffset at, CancellationToken token)
    {
        var documents = await database.Postings.Find(session, Builders<JobPostingDocument>.Filter.Eq(p => p.TenantId, tenant) & filter).ToListAsync(token);
        var recataloged = 0;
        foreach (var document in documents)
        {
            var posting = JobPostingRepository.FromDocument(document);
            var matches = await TaxonomyRepository.FindMatchesAsync(database, session, tenant, posting.Details.Terms.Select(t => t.Spelling), posting.Details.Channel, token);
            if (posting.Recatalog(matches, at) is not { } changed)
            {
                continue;
            }

            var updated = await database.Postings.UpdateOneAsync(
                session,
                p => p.Id == document.Id && p.Version == document.Version,
                Builders<JobPostingDocument>.Update
                    .Set(p => p.Terms, JobPostingRepository.TermDocumentsOf(posting.Classification))
                    .Set(p => p.ChannelId, posting.Classification.ChannelId)
                    .Set(p => p.ChannelName, posting.Classification.ChannelName)
                    .Set(p => p.Version, posting.Version),
                cancellationToken: token);
            if (updated.ModifiedCount != 1)
            {
                throw new NothingToChangeException();
            }

            await database.Outbox.InsertOneAsync(session, EventMessages.ToOutboxDocument(changed), cancellationToken: token);
            recataloged++;
        }

        return recataloged;
    }

    private async Task<CurationResult> InTransactionAsync(Func<IClientSessionHandle, CancellationToken, Task<CurationResult>> work, CancellationToken cancellationToken)
    {
        using var session = await database.Client.StartSessionAsync(cancellationToken: cancellationToken);
        try
        {
            return await session.WithTransactionAsync((s, token) => work(s, token), cancellationToken: cancellationToken);
        }
        catch (MongoWriteException exception) when (exception.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            return new CurationResult(CurationOutcome.Conflict);
        }
        catch (MongoCommandException exception) when (exception.Code == 11000)
        {
            return new CurationResult(CurationOutcome.Conflict);
        }
        catch (NothingToChangeException)
        {
            return new CurationResult(CurationOutcome.NotFound);
        }
    }

    // Aborts the transaction: a Term or posting it relied on changed or went meanwhile.
    private sealed class NothingToChangeException : Exception;
}
