namespace JobFunnel.Funnel.Domain.Opportunities;

/// <summary>
/// The copy of a Job Posting's display fields that an Opportunity carries.
/// </summary>
public sealed record PostingSnapshot
{
    public const int MaxTitleLength = 300;
    public const int MaxCompanyLength = 200;
    public const int MaxUrlLength = 2048;
    public const int MaxLocationLength = 200;
    public const int MaxLevelLength = 100;
    public const int MaxSalaryTextLength = 200;
    public const int MaxChannelLength = 100;
    public const int MaxFitReasonLength = 2000;

    public required string Title { get; init; }

    public required string Company { get; init; }

    public required Uri Url { get; init; }

    public string Location { get; init; } = "";

    public required WorkMode WorkMode { get; init; }

    public string Level { get; init; } = "";

    public bool International { get; init; }

    public string SalaryText { get; init; } = "";

    public string Channel { get; init; } = "";

    public required Origin Origin { get; init; }

    /// <summary>
    /// From 0 to 100; null for a manual posting, which has no fit assessment.
    /// </summary>
    public int? FitScore { get; init; }

    public string? FitReason { get; init; }

    public DateOnly? PublishedAt { get; init; }

    public required int PostingVersion { get; init; }

    /// <summary>
    /// The canonical names of the posting's terms, so the funnel can be searched by them.
    /// </summary>
    public IReadOnlyList<string> Terms { get; init; } = [];
}
