using System.Text.Json;
using Dapper;
using JobFunnel.Funnel.Application.Opportunities;
using JobFunnel.Funnel.Domain.Opportunities;
using JobFunnel.Funnel.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace JobFunnel.Funnel.Infrastructure.Queries;

/// <summary>
/// Reads the funnel with Dapper, on the connection of <see cref="FunnelDbContext"/>, so the
/// connection is bound to the current tenant like every other and row-level security applies.
/// The SQL names no tenant.
/// </summary>
internal sealed class OpportunityQueries(FunnelDbContext db) : IOpportunityQueries
{
    private const string Columns = """
        o.Id, o.PostingId, o.Status, o.DiscardReason, o.Title, o.Company, o.Url, o.Location,
        o.WorkMode, o.Level, o.International, o.SalaryText, o.Channel, o.Origin, o.FitScore,
        o.FitReason, o.PublishedAt, o.Terms, o.PostingVersion, o.AppliedAt, o.CreatedAt, o.UpdatedAt
        """;

    public async Task<OpportunityList> ListAsync(OpportunityListQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        // Only fixed fragments are concatenated; every value is a parameter.
        var parameters = new DynamicParameters();
        var filters = new List<string>();
        if (query.WorkModes.Count > 0)
        {
            filters.Add("o.WorkMode IN @WorkModes");
            parameters.Add("WorkModes", query.WorkModes.Select(mode => mode.ToString()).ToList());
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            filters.Add($"""
                (o.Title {Matches} OR o.Company {Matches} OR o.Location {Matches}
                 OR EXISTS (SELECT 1 FROM OPENJSON(o.Terms) term WHERE term.value {Matches}))
                """);
            parameters.Add("Search", "%" + EscapeLike(query.Search.Trim()) + "%");
        }

        if (query.Statuses.Count > 0)
        {
            parameters.Add("Statuses", query.Statuses.Select(status => status.ToString()).ToList());
        }

        List<string> listFilters = query.Statuses.Count > 0 ? [.. filters, "o.Status IN @Statuses"] : filters;

        var sql = $"""
            SELECT {Columns} FROM funnel.Opportunities o
            {Where(listFilters)}
            ORDER BY {OrderBy(query.Sort)};

            SELECT o.Status, COUNT(*) AS Count FROM funnel.Opportunities o
            {Where(filters)}
            GROUP BY o.Status;
            """;

        var connection = db.Database.GetDbConnection();
        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var results = await connection.QueryMultipleAsync(new CommandDefinition(sql, parameters, cancellationToken: cancellationToken));
            var items = (await results.ReadAsync<OpportunityRow>()).Select(row => row.ToSummary()).ToList();
            var counts = (await results.ReadAsync<StatusCountRow>()).ToDictionary(c => Enum.Parse<OpportunityStatus>(c.Status), c => c.Count);

            var countsByStatus = Enum.GetValues<OpportunityStatus>().ToDictionary(status => status, status => counts.GetValueOrDefault(status));
            return new OpportunityList(items, countsByStatus);
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    // Case and accent insensitive, so "sao paulo" finds "São Paulo".
    private const string Matches = @"COLLATE Latin1_General_100_CI_AI LIKE @Search ESCAPE '\'";

    private static string EscapeLike(string text) =>
        text.Replace(@"\", @"\\", StringComparison.Ordinal)
            .Replace("%", @"\%", StringComparison.Ordinal)
            .Replace("_", @"\_", StringComparison.Ordinal)
            .Replace("[", @"\[", StringComparison.Ordinal);

    private static string OrderBy(OpportunitySort sort) => sort switch
    {
        OpportunitySort.Fit => "CASE WHEN o.FitScore IS NULL THEN 1 ELSE 0 END, o.FitScore DESC, o.CreatedAt DESC, o.Id",
        _ => "o.CreatedAt DESC, o.Id",
    };

    private static string Where(List<string> filters) =>
        filters.Count == 0 ? "" : "WHERE " + string.Join(" AND ", filters);

    private sealed record StatusCountRow(string Status, int Count);

    // Dapper's view of a row: enums and the terms arrive as the strings they are stored as.
    private sealed record OpportunityRow(
        Guid Id,
        string PostingId,
        string Status,
        string? DiscardReason,
        string Title,
        string Company,
        string Url,
        string Location,
        string WorkMode,
        string Level,
        bool International,
        string SalaryText,
        string Channel,
        string Origin,
        int? FitScore,
        string? FitReason,
        DateTime? PublishedAt,
        string Terms,
        int PostingVersion,
        DateTimeOffset? AppliedAt,
        DateTimeOffset CreatedAt,
        DateTimeOffset UpdatedAt)
    {
        public OpportunitySummary ToSummary() => new()
        {
            Id = Id,
            PostingId = PostingId,
            Status = Enum.Parse<OpportunityStatus>(Status),
            DiscardReason = DiscardReason is null ? null : Enum.Parse<DiscardReason>(DiscardReason),
            Title = Title,
            Company = Company,
            Url = new Uri(Url),
            Location = Location,
            WorkMode = Enum.Parse<WorkMode>(WorkMode),
            Level = Level,
            International = International,
            SalaryText = SalaryText,
            Channel = Channel,
            Origin = Enum.Parse<Origin>(Origin),
            FitScore = FitScore,
            FitReason = FitReason,
            PublishedAt = PublishedAt is { } published ? DateOnly.FromDateTime(published) : null,
            Terms = JsonSerializer.Deserialize<List<string>>(Terms) ?? [],
            PostingVersion = PostingVersion,
            AppliedAt = AppliedAt,
            CreatedAt = CreatedAt,
            UpdatedAt = UpdatedAt,
        };
    }
}
