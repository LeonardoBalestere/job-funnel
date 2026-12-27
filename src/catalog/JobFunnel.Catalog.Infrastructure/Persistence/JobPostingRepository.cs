using System.Globalization;
using JobFunnel.Catalog.Application.Postings;
using JobFunnel.Catalog.Domain.Postings;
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
    public async Task<bool> TryAddAsync(JobPosting posting, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(posting);
        using var session = await database.Client.StartSessionAsync(cancellationToken: cancellationToken);
        try
        {
            await session.WithTransactionAsync(
                async (transaction, token) =>
                {
                    await database.Postings.InsertOneAsync(transaction, ToDocument(posting), cancellationToken: token);
                    await database.Outbox.InsertOneAsync(transaction, EventMessages.ToOutboxDocument(posting.Cataloged), cancellationToken: token);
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
        Terms = [.. posting.Details.Terms],
        CatalogedAt = posting.CatalogedAt.UtcDateTime,
    };
}
