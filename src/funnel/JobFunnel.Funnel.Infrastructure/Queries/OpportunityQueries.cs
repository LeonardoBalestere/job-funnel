using System.Data.Common;
using System.Text.Json;
using Dapper;
using JobFunnel.Funnel.Application.Opportunities;
using JobFunnel.Funnel.Domain.Opportunities;
using JobFunnel.Funnel.Domain.Reminders;
using JobFunnel.Funnel.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace JobFunnel.Funnel.Infrastructure.Queries;

/// <summary>
/// Reads the funnel with Dapper, on the connection of <see cref="FunnelDbContext"/>, so the
/// connection is bound to the current tenant like every other and row-level security applies.
/// The SQL names no tenant.
/// </summary>
internal sealed class OpportunityQueries(FunnelDbContext db, TimeProvider time) : IOpportunityQueries
{
    // One fixed statement, which also reads the Follow-up Period, so each item says whether it is
    // due by Funnel's own rule (rule 6). An empty filter is switched off by its parameter, never by changing the
    // SQL, so no part of the SQL is built at run time. Search is case and accent insensitive, so
    // "sao paulo" finds "São Paulo". The counts apply every filter but the status, so the status
    // tabs keep showing the funnel's shape. RECOMPILE lets SQL Server plan for the filters in use.
    private const string ListSql = """
        SELECT o.Id, o.PostingId, o.Status, o.DiscardReason, o.Title, o.Company, o.Url, o.Location,
               o.WorkMode, o.Level, o.International, o.SalaryText, o.Channel, o.Origin, o.FitScore,
               o.FitReason, o.PublishedAt, o.Terms, o.PostingVersion, o.AppliedAt, o.LastFollowUpAt,
               -- Null for an opportunity stored before the time was kept: read from the
               -- transitions as the aggregate does (Opportunity.StatusEnteredAt). The latest
               -- transition that still counts and brought it to its status other than a
               -- correction; else the latest transition; else when it entered the funnel.
               COALESCE(o.StatusEnteredAt,
                   (SELECT TOP (1) t.OccurredAt
                      FROM funnel.Transitions t
                     WHERE t.OpportunityId = o.Id AND t.Voided = 0 AND t.ToStatus = o.Status
                       AND NOT (t.FromStatus <> 'Discarded' AND t.ToStatus <> 'Discarded'
                                AND CHARINDEX(',' + t.ToStatus + ',', ',New,ToApply,Applied,Interview,Offer,Accepted,')
                                  < CHARINDEX(',' + t.FromStatus + ',', ',New,ToApply,Applied,Interview,Offer,Accepted,'))
                     ORDER BY t.OccurredAt DESC, t.Id DESC),
                   (SELECT MAX(t.OccurredAt) FROM funnel.Transitions t WHERE t.OpportunityId = o.Id),
                   o.CreatedAt) AS StatusEnteredAt,
               o.CreatedAt, o.UpdatedAt, o.Version
        FROM funnel.Opportunities o
        WHERE (@AnyWorkMode = 1 OR o.WorkMode IN @WorkModes)
          AND (@Search IS NULL
               OR o.Title COLLATE Latin1_General_100_CI_AI LIKE @Search ESCAPE '\'
               OR o.Company COLLATE Latin1_General_100_CI_AI LIKE @Search ESCAPE '\'
               OR o.Location COLLATE Latin1_General_100_CI_AI LIKE @Search ESCAPE '\'
               OR EXISTS (SELECT 1 FROM OPENJSON(o.Terms) term
                          WHERE term.value COLLATE Latin1_General_100_CI_AI LIKE @Search ESCAPE '\'))
          AND (@AnyStatus = 1 OR o.Status IN @Statuses)
        ORDER BY
            CASE WHEN @SortByFit = 1 AND o.FitScore IS NULL THEN 1 ELSE 0 END,
            CASE WHEN @SortByFit = 1 THEN o.FitScore END DESC,
            o.CreatedAt DESC,
            o.Id
        OPTION (RECOMPILE);

        SELECT o.Status, COUNT(*) AS Count
        FROM funnel.Opportunities o
        WHERE (@AnyWorkMode = 1 OR o.WorkMode IN @WorkModes)
          AND (@Search IS NULL
               OR o.Title COLLATE Latin1_General_100_CI_AI LIKE @Search ESCAPE '\'
               OR o.Company COLLATE Latin1_General_100_CI_AI LIKE @Search ESCAPE '\'
               OR o.Location COLLATE Latin1_General_100_CI_AI LIKE @Search ESCAPE '\'
               OR EXISTS (SELECT 1 FROM OPENJSON(o.Terms) term
                          WHERE term.value COLLATE Latin1_General_100_CI_AI LIKE @Search ESCAPE '\'))
        GROUP BY o.Status
        OPTION (RECOMPILE);

        SELECT s.FollowUpDays FROM funnel.ReminderSettings s;
        """;

    private const string NotesSql = "SELECT o.Notes FROM funnel.Opportunities o WHERE o.Id = @Id;";

    // The opportunity first, so one with no transitions is told apart from one the tenant does not
    // have. Transition ids are version 7 GUIDs, ordered by time, but SQL Server orders
    // uniqueidentifier by its own byte order, so the order is by when they occurred; the id only
    // makes the order of two at the same instant stable.
    private const string TransitionsSql = """
        SELECT COUNT(*) FROM funnel.Opportunities o WHERE o.Id = @Id;

        SELECT t.Id, t.FromStatus, t.ToStatus, t.DiscardReason, t.OccurredAt, t.Actor, t.Voided
        FROM funnel.Transitions t
        WHERE t.OpportunityId = @Id
        ORDER BY t.OccurredAt, t.Id;
        """;

    public async Task<OpportunityList> ListAsync(OpportunityListQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var parameters = new
        {
            AnyWorkMode = query.WorkModes.Count == 0,
            WorkModes = query.WorkModes.Select(mode => mode.ToString()).ToList(),
            Search = string.IsNullOrWhiteSpace(query.Search) ? null : "%" + EscapeLike(query.Search.Trim()) + "%",
            AnyStatus = query.Statuses.Count == 0,
            Statuses = query.Statuses.Select(status => status.ToString()).ToList(),
            SortByFit = query.Sort == OpportunitySort.Fit,
        };

        return await OnTenantConnectionAsync(async connection =>
        {
            await using var results = await connection.QueryMultipleAsync(new CommandDefinition(ListSql, parameters, cancellationToken: cancellationToken));
            var rows = (await results.ReadAsync<OpportunityRow>()).ToList();
            var counts = (await results.ReadAsync<StatusCountRow>()).ToDictionary(c => Enum.Parse<OpportunityStatus>(c.Status), c => c.Count);
            var followUpDays = await results.ReadSingleOrDefaultAsync<int?>() ?? ReminderSettings.DefaultFollowUpDays;

            var now = time.GetUtcNow();
            var items = rows.Select(row => row.ToSummary(followUpDays, now)).ToList();

            var countsByStatus = Enum.GetValues<OpportunityStatus>().ToDictionary(status => status, status => counts.GetValueOrDefault(status));
            return new OpportunityList(items, countsByStatus);
        }, cancellationToken);
    }

    public Task<OpportunityNotes?> GetNotesAsync(Guid opportunityId, CancellationToken cancellationToken) =>
        OnTenantConnectionAsync(async connection =>
        {
            var notes = await connection.QuerySingleOrDefaultAsync<string?>(
                new CommandDefinition(NotesSql, new { Id = opportunityId }, cancellationToken: cancellationToken));
            return notes is null ? null : new OpportunityNotes(notes);
        }, cancellationToken);

    public Task<IReadOnlyList<TransitionView>?> GetTransitionsAsync(Guid opportunityId, CancellationToken cancellationToken) =>
        OnTenantConnectionAsync<IReadOnlyList<TransitionView>?>(async connection =>
        {
            await using var results = await connection.QueryMultipleAsync(
                new CommandDefinition(TransitionsSql, new { Id = opportunityId }, cancellationToken: cancellationToken));
            if (await results.ReadSingleAsync<int>() == 0)
            {
                return null;
            }

            return [.. (await results.ReadAsync<TransitionRow>()).Select(row => row.ToView())];
        }, cancellationToken);

    // Runs a query on the context's connection, which opening binds to the current tenant.
    private async Task<T> OnTenantConnectionAsync<T>(Func<DbConnection, Task<T>> query, CancellationToken cancellationToken)
    {
        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            return await query(db.Database.GetDbConnection());
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    // Makes the search's %, _, [ and \ literal under the ESCAPE '\' of ListSql.
    private static string EscapeLike(string text) =>
        text.Replace(@"\", @"\\", StringComparison.Ordinal)
            .Replace("%", @"\%", StringComparison.Ordinal)
            .Replace("_", @"\_", StringComparison.Ordinal)
            .Replace("[", @"\[", StringComparison.Ordinal);

    private sealed record StatusCountRow(string Status, int Count);

    private sealed record TransitionRow(
        Guid Id,
        string FromStatus,
        string ToStatus,
        string? DiscardReason,
        DateTimeOffset OccurredAt,
        string Actor,
        bool Voided)
    {
        public TransitionView ToView() => new()
        {
            Id = Id,
            FromStatus = Enum.Parse<OpportunityStatus>(FromStatus),
            ToStatus = Enum.Parse<OpportunityStatus>(ToStatus),
            DiscardReason = DiscardReason is null ? null : Enum.Parse<DiscardReason>(DiscardReason),
            OccurredAt = OccurredAt,
            Actor = Enum.Parse<Actor>(Actor),
            Voided = Voided,
        };
    }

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
        DateTimeOffset? LastFollowUpAt,
        DateTimeOffset StatusEnteredAt,
        DateTimeOffset CreatedAt,
        DateTimeOffset UpdatedAt,
        int Version)
    {
        public OpportunitySummary ToSummary(int followUpDays, DateTimeOffset now)
        {
            var status = Enum.Parse<OpportunityStatus>(Status);
            var dueAt = FollowUpRule.DueAt(status, StatusEnteredAt, LastFollowUpAt, followUpDays);
            return new()
            {
                Id = Id,
                PostingId = PostingId,
                Status = status,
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
                LastFollowUpAt = LastFollowUpAt,
                StatusEnteredAt = StatusEnteredAt,
                FollowUpDueAt = dueAt,
                FollowUpDue = FollowUpRule.IsDue(dueAt, now),
                CreatedAt = CreatedAt,
                UpdatedAt = UpdatedAt,
                Version = Version,
            };
        }
    }
}
