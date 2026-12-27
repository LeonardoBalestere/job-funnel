using System.Text.Json;
using System.Text.Json.Serialization;

namespace JobFunnel.Import;

/// <summary>
/// One posting of the import file: the Job Posting as Catalog registers it, and where the owner's
/// Opportunity stood in the prototype. The file is a JSON array of these, in camelCase, with
/// enums by name (src/tools/JobFunnel.Import/README.md).
/// </summary>
internal sealed record ImportedPosting
{
    public required Uri Url { get; init; }

    public required string Title { get; init; }

    public required string Company { get; init; }

    public string? Location { get; init; }

    /// <summary>
    /// Remote, Hybrid or OnSite.
    /// </summary>
    public required string WorkMode { get; init; }

    public string? Level { get; init; }

    public bool International { get; init; }

    public string? SalaryText { get; init; }

    public required string Channel { get; init; }

    /// <summary>
    /// AutomatedSearch, EmailAlert or Manual.
    /// </summary>
    public required string Origin { get; init; }

    public int? FitScore { get; init; }

    public string? FitReason { get; init; }

    public DateOnly? PublishedAt { get; init; }

    public IReadOnlyList<string>? Terms { get; init; }

    /// <summary>
    /// The prototype's Status, by Funnel's names: New, ToApply, Applied, Interview, Offer, Accepted
    /// or Discarded.
    /// </summary>
    public required string Status { get; init; }

    /// <summary>
    /// Required when <see cref="Status"/> is Discarded, and only then: NotInterested,
    /// RejectedByCompany, NoResponse, PostingClosed, OfferDeclined or Duplicate.
    /// </summary>
    public string? DiscardReason { get; init; }

    public string? Notes { get; init; }

    public static JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = JsonNumberHandling.Strict,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };
}
