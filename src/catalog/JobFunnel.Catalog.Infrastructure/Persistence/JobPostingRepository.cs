using System.Globalization;
using JobFunnel.Catalog.Application.Postings;
using JobFunnel.Catalog.Domain.Duplicates;
using JobFunnel.Catalog.Domain.Postings;
using JobFunnel.Catalog.Domain.Taxonomy;
using JobFunnel.Catalog.Domain.Tenancy;
using JobFunnel.Catalog.Infrastructure.Messaging;
using MongoDB.Driver;

namespace JobFunnel.Catalog.Infrastructure.Persistence;

/// <summary>
/// Job Postings in MongoDB. A posting and its event are inserted in one transaction, so the event
/// is published if and only if the posting was stored.
/// </summary>
internal sealed class JobPostingRepository(CatalogDatabase database) : IJobPostingRepository
{
    public async Task<bool> TryAddAsync(JobPosting posting, DuplicateCandidate? duplicate, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(posting);
        var cataloged = posting.Cataloged ?? throw new ArgumentException("Only a newly cataloged posting is added.", nameof(posting));
        using var session = await database.Client.StartSessionAsync(cancellationToken: cancellationToken);
        try
        {
            await session.WithTransactionAsync(
                async (transaction, token) =>
                {
                    await database.Postings.InsertOneAsync(transaction, ToDocument(posting), cancellationToken: token);
                    await database.Outbox.InsertOneAsync(transaction, EventMessages.ToOutboxDocument(cataloged), cancellationToken: token);
                    if (duplicate is not null)
                    {
                        await database.DuplicateCandidates.InsertOneAsync(transaction, DuplicateCandidateRepository.ToDocument(duplicate), cancellationToken: token);
                    }

                    return true;
                },
                cancellationToken: cancellationToken);
            return true;
        }
        catch (MongoWriteException exception) when (exception.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            return false;
        }
    }

    public Task<bool> IsKnownAsync(TenantId tenant, string postingId, CancellationToken cancellationToken) =>
        database.Postings
            .Find(p => p.TenantId == tenant.Value && (p.PostingId == postingId || p.Aliases.Contains(postingId)))
            .AnyAsync(cancellationToken);

    public async Task<IReadOnlyList<string>> ListKnownIdsAsync(TenantId tenant, CancellationToken cancellationToken)
    {
        var known = await database.Postings
            .Find(p => p.TenantId == tenant.Value)
            .Project(p => new { p.PostingId, p.Aliases })
            .ToListAsync(cancellationToken);
        return [.. known.SelectMany(p => (p.Aliases ?? []).Prepend(p.PostingId))];
    }

    public async Task<JobPosting?> FindAsync(TenantId tenant, string postingId, CancellationToken cancellationToken)
    {
        var document = await database.Postings
            .Find(p => p.TenantId == tenant.Value && p.PostingId == postingId)
            .FirstOrDefaultAsync(cancellationToken);
        return document is null ? null : FromDocument(document);
    }

    public async Task<JobPosting?> FindMatchAsync(TenantId tenant, string matchKey, string excludingId, CancellationToken cancellationToken)
    {
        var document = await database.Postings
            .Find(p => p.TenantId == tenant.Value && p.MatchKey == matchKey && p.PostingId != excludingId)
            .SortBy(p => p.CatalogedAt)
            .FirstOrDefaultAsync(cancellationToken);
        return document is null ? null : FromDocument(document);
    }

    internal static JobPosting FromDocument(JobPostingDocument document) => JobPosting.Restore(
        new TenantId(document.TenantId),
        document.PostingId,
        document.Aliases ?? [],
        new Uri(document.Link),
        new JobPostingDetails
        {
            Title = document.Title,
            Company = document.Company,
            Location = document.Location,
            WorkMode = document.WorkMode,
            Level = document.Level,
            International = document.International,
            SalaryText = document.SalaryText,
            Channel = document.Channel,
            Origin = document.Origin,
            FitScore = document.FitScore,
            FitReason = document.FitReason,
            PublishedAt = document.PublishedAt is { } published ? DateOnly.ParseExact(published, "yyyy-MM-dd", CultureInfo.InvariantCulture) : null,
            Terms = [.. (document.Terms ?? []).Select(term => new PostingTerm(term.Spelling, term.Level))],
        },
        ClassificationOf(document),
        document.Version,
        new DateTimeOffset(DateTime.SpecifyKind(document.CatalogedAt, DateTimeKind.Utc)));

    internal static PostingClassification ClassificationOf(JobPostingDocument document) => new(
        [.. (document.Terms ?? []).Select(term => new ClassifiedTerm(term.Spelling, term.Level, term.TermId, string.IsNullOrEmpty(term.Name) ? term.Spelling : term.Name))],
        document.ChannelId,
        document.ChannelName ?? document.Channel);

    internal static List<PostingTermDocument> TermDocumentsOf(PostingClassification classification) =>
    [
        .. classification.Terms.Select(term => new PostingTermDocument
        {
            Spelling = term.Spelling,
            Key = Spelling.KeyOf(term.Spelling),
            Level = term.Level,
            TermId = term.TermId,
            Name = term.Name,
        }),
    ];

    private static JobPostingDocument ToDocument(JobPosting posting) => new()
    {
        TenantId = posting.TenantId.Value,
        PostingId = posting.Id,
        Aliases = [.. posting.Aliases],
        Version = posting.Version,
        Link = posting.Link.AbsoluteUri,
        Title = posting.Details.Title,
        Company = posting.Details.Company,
        Location = posting.Details.Location,
        WorkMode = posting.Details.WorkMode,
        Level = posting.Details.Level,
        International = posting.Details.International,
        SalaryText = posting.Details.SalaryText,
        Channel = posting.Details.Channel,
        Origin = posting.Details.Origin,
        FitScore = posting.Details.FitScore,
        FitReason = posting.Details.FitReason,
        PublishedAt = posting.Details.PublishedAt?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        Terms = TermDocumentsOf(posting.Classification),
        ChannelId = posting.Classification.ChannelId,
        ChannelName = posting.Classification.ChannelName,
        ChannelKey = Spelling.KeyOf(posting.Details.Channel),
        CatalogedAt = posting.CatalogedAt.UtcDateTime,
        MatchKey = posting.MatchKey,
    };
}
