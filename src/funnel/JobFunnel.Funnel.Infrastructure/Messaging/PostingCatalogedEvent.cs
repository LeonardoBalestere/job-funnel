using JobFunnel.Funnel.Domain.Opportunities;

namespace JobFunnel.Funnel.Infrastructure.Messaging;

/// <summary>
/// <c>PostingCataloged</c> as Catalog publishes it: the whole posting, so Funnel never calls
/// Catalog back. Funnel reads only what its Posting Snapshot holds and ignores the rest.
/// <c>PostingRecataloged</c> has the same body, with the posting's <see cref="Aliases"/>.
/// </summary>
internal sealed record PostingCatalogedEvent(
    Guid Id,
    Guid TenantId,
    DateTimeOffset OccurredAt,
    string PostingId,
    int PostingVersion,
    Uri Url,
    string Title,
    string Company,
    string? Location,
    WorkMode WorkMode,
    string? Level,
    bool International,
    string? SalaryText,
    string? Channel,
    Origin Origin,
    int? FitScore,
    string? FitReason,
    DateOnly? PublishedAt,
    IReadOnlyList<string>? Terms,
    IReadOnlyList<string>? Aliases = null)
{
    public const string Type = "PostingCataloged";

    /// <summary>
    /// Catalog's routing key for it (<c>&lt;producer&gt;.&lt;event&gt;</c>).
    /// </summary>
    public const string RoutingKey = "catalog.posting-cataloged";

    public const string RecatalogedType = "PostingRecataloged";

    public const string RecatalogedRoutingKey = "catalog.posting-recataloged";

    public PostingSnapshot ToSnapshot() => new()
    {
        Title = Title,
        Company = Company,
        Url = Url,
        Location = Location ?? "",
        WorkMode = WorkMode,
        Level = Level ?? "",
        International = International,
        SalaryText = SalaryText ?? "",
        Channel = Channel ?? "",
        Origin = Origin,
        FitScore = FitScore,
        FitReason = FitReason,
        PublishedAt = PublishedAt,
        PostingVersion = PostingVersion,
        Terms = Terms ?? [],
    };
}
