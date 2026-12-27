using System.Globalization;
using JobFunnel.Catalog.Application.Ingestion;
using JobFunnel.Catalog.Domain.Tenancy;
using MongoDB.Driver;

namespace JobFunnel.Catalog.Infrastructure.Persistence;

/// <summary>
/// The daily quota as one counter document per tenant and UTC day. A reservation is a single
/// conditional increment, so concurrent batches cannot together exceed the quota.
/// </summary>
internal sealed class IngestionQuota(CatalogDatabase database) : IIngestionQuota
{
    public async Task<bool> TryReserveAsync(TenantId tenant, int postings, int limit, DateTimeOffset at, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(postings);
        if (postings > limit)
        {
            return false;
        }

        var day = at.UtcDateTime.Date;
        var id = $"{tenant.Value}/{day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";
        try
        {
            // Matches the day's counter only while the postings still fit; otherwise the upsert
            // tries to insert a second counter with the same id, which the server refuses.
            await database.IngestionQuota.UpdateOneAsync(
                q => q.Id == id && q.Submitted <= limit - postings,
                Builders<IngestionQuotaDocument>.Update
                    .Inc(q => q.Submitted, postings)
                    .SetOnInsert(q => q.ExpiresAt, day.AddDays(2)),
                new UpdateOptions { IsUpsert = true },
                cancellationToken);
            return true;
        }
        catch (MongoWriteException exception) when (exception.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            return false;
        }
    }
}
