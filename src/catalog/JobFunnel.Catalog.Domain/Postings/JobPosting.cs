using JobFunnel.Catalog.Domain.Taxonomy;
using JobFunnel.Catalog.Domain.Tenancy;

namespace JobFunnel.Catalog.Domain.Postings;

/// <summary>
/// What a company published about an open position, as Catalog keeps it. Its id is derived from
/// its Normalized Link, so a posting registered twice is the same posting.
/// </summary>
public sealed class JobPosting
{
    public const int MaxTitleLength = 300;
    public const int MaxCompanyLength = 200;
    public const int MaxLinkLength = 2048;
    public const int MaxLocationLength = 200;
    public const int MaxLevelLength = 100;
    public const int MaxSalaryTextLength = 200;
    public const int MaxChannelLength = 100;
    public const int MaxFitReasonLength = 2000;
    public const int MaxTerms = 100;
    public const int MaxTermLength = 100;

    private readonly List<string> _aliases;

    private JobPosting(TenantId tenantId, NormalizedLink link, JobPostingDetails details, PostingClassification classification, DateTimeOffset at)
    {
        Id = link.PostingId;
        TenantId = tenantId;
        Link = new Uri(link.Value);
        Details = details;
        Classification = classification;
        Version = 1;
        CatalogedAt = at;
        _aliases = [];
        Cataloged = new PostingCataloged(Guid.CreateVersion7(at), tenantId, Id, Version, at, Link, details, classification);
    }

    private JobPosting(TenantId tenantId, string id, IEnumerable<string> aliases, Uri link, JobPostingDetails details, PostingClassification classification, int version, DateTimeOffset catalogedAt)
    {
        Id = id;
        TenantId = tenantId;
        Link = link;
        Details = details;
        Classification = classification;
        Version = version;
        CatalogedAt = catalogedAt;
        _aliases = [.. aliases];
    }

    /// <summary>
    /// The posting's id: 16 hexadecimal characters derived from its Normalized Link.
    /// </summary>
    public string Id { get; }

    public TenantId TenantId { get; }

    /// <summary>
    /// Other ids that resolve to this posting, left by a merge or by a change in how ids are
    /// derived. A newly cataloged posting has none.
    /// </summary>
    public IReadOnlyList<string> Aliases => _aliases;

    /// <summary>
    /// The Normalized Link.
    /// </summary>
    public Uri Link { get; }

    public JobPostingDetails Details { get; }

    /// <summary>
    /// The posting's terms and Channel as the Taxonomy resolved them.
    /// </summary>
    public PostingClassification Classification { get; private set; }

    /// <summary>
    /// Incremented on every change; carried by events, so a consumer keeps only the newest.
    /// </summary>
    public int Version { get; private set; }

    public DateTimeOffset CatalogedAt { get; }

    /// <summary>
    /// The normalized company and title that duplicate detection compares (Catalog rule 3).
    /// </summary>
    public string MatchKey => PostingMatch.KeyOf(Details.Company, Details.Title);

    /// <summary>
    /// The event that announces a newly cataloged posting, which Catalog publishes through its
    /// outbox when it stores the posting; null for a posting loaded from storage.
    /// </summary>
    public PostingCataloged? Cataloged { get; }

    /// <summary>
    /// A stored posting, as the persistence layer loads it.
    /// </summary>
    public static JobPosting Restore(TenantId tenantId, string id, IEnumerable<string> aliases, Uri link, JobPostingDetails details, PostingClassification classification, int version, DateTimeOffset catalogedAt) =>
        new(tenantId, id, aliases, link, details, classification, version, catalogedAt);

    /// <summary>
    /// Merges <paramref name="duplicate"/> into this posting (Catalog rule 4): its id and aliases
    /// become this posting's aliases, so resubmitting its link changes nothing, and the new version
    /// is announced with <c>PostingRecataloged</c>. This posting's content stays as it is.
    /// </summary>
    /// <exception cref="DomainRuleException">The two are the same posting, or of different tenants.</exception>
    public PostingRecataloged Absorb(JobPosting duplicate, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(duplicate);
        if (duplicate.TenantId != TenantId || duplicate.Id == Id || _aliases.Contains(duplicate.Id))
        {
            throw new DomainRuleException("A posting is merged only with another posting of the same tenant.");
        }

        foreach (var id in duplicate.Aliases.Prepend(duplicate.Id))
        {
            if (id != Id && !_aliases.Contains(id))
            {
                _aliases.Add(id);
            }
        }

        Version++;
        return new PostingRecataloged(Guid.CreateVersion7(at), TenantId, Id, Version, at, Link, Details, Classification, [.. _aliases]);
    }

    /// <summary>
    /// Re-derives the posting's terms and Channel after the Taxonomy changed (Recataloging): with
    /// what the Taxonomy now knows (<paramref name="matches"/>), the next version is announced with
    /// <c>PostingRecataloged</c>; null, with nothing changed, when the posting resolves as before.
    /// </summary>
    public PostingRecataloged? Recatalog(TaxonomyMatches matches, DateTimeOffset at)
    {
        var classification = PostingClassification.Of(Details, matches);
        if (classification.IsSameAs(Classification))
        {
            return null;
        }

        Classification = classification;
        Version++;
        return new PostingRecataloged(Guid.CreateVersion7(at), TenantId, Id, Version, at, Link, Details, Classification, [.. _aliases]);
    }

    /// <summary>
    /// Catalogs a Job Posting found at <paramref name="link"/>, resolving its terms and Channel
    /// with what the Taxonomy knows of them (<paramref name="matches"/>).
    /// </summary>
    /// <exception cref="DomainRuleException">The posting breaks one of Catalog's rules.</exception>
    public static JobPosting Catalog(TenantId tenantId, Uri link, JobPostingDetails details, TaxonomyMatches matches, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(details);
        ArgumentNullException.ThrowIfNull(matches);
        if (!NormalizedLink.TryOf(link, out var normalized))
        {
            throw new DomainRuleException("A posting's link is an absolute http or https link.");
        }

        if (normalized.Value.Length > MaxLinkLength)
        {
            throw new DomainRuleException($"A posting's link has at most {MaxLinkLength} characters once normalized.");
        }

        details.Check();
        return new JobPosting(tenantId, normalized, details, PostingClassification.Of(details, matches), at);
    }
}

/// <summary>
/// What a Job Posting says, besides its link. Optional text is empty when unknown.
/// </summary>
public sealed record JobPostingDetails
{
    public required string Title { get; init; }

    public required string Company { get; init; }

    public string Location { get; init; } = "";

    public required WorkMode WorkMode { get; init; }

    public string Level { get; init; } = "";

    public bool International { get; init; }

    public string SalaryText { get; init; } = "";

    public string Channel { get; init; } = "";

    public required Origin Origin { get; init; }

    /// <summary>
    /// The Fit Assessment's score, from 0 to 100; none for a posting added by hand.
    /// </summary>
    public int? FitScore { get; init; }

    public string? FitReason { get; init; }

    public DateOnly? PublishedAt { get; init; }

    /// <summary>
    /// The posting's terms as it states them, each Spelling once.
    /// </summary>
    public IReadOnlyList<PostingTerm> Terms { get; init; } = [];

    internal void Check()
    {
        CheckText(Title, "title", JobPosting.MaxTitleLength, required: true);
        CheckText(Company, "company", JobPosting.MaxCompanyLength, required: true);
        CheckText(Location, "location", JobPosting.MaxLocationLength);
        CheckText(Level, "level", JobPosting.MaxLevelLength);
        CheckText(SalaryText, "salary", JobPosting.MaxSalaryTextLength);
        CheckText(Channel, "channel", JobPosting.MaxChannelLength);
        CheckText(FitReason ?? "", "fit reason", JobPosting.MaxFitReasonLength);
        if (!Enum.IsDefined(WorkMode))
        {
            throw new DomainRuleException($"{WorkMode} is not a work mode.");
        }

        if (!Enum.IsDefined(Origin))
        {
            throw new DomainRuleException($"{Origin} is not an origin.");
        }

        if (FitScore is < 0 or > 100)
        {
            throw new DomainRuleException("A fit score is from 0 to 100.");
        }

        if (Origin == Origin.Manual && (FitScore is not null || !string.IsNullOrEmpty(FitReason)))
        {
            throw new DomainRuleException("A posting added by hand has no fit assessment.");
        }

        if (FitScore is null != string.IsNullOrEmpty(FitReason))
        {
            throw new DomainRuleException("A fit assessment has both a score and its reason.");
        }

        if (Terms.Count > JobPosting.MaxTerms || Terms.Any(term => term is null || string.IsNullOrWhiteSpace(term.Spelling) || term.Spelling.Length > JobPosting.MaxTermLength))
        {
            throw new DomainRuleException($"A posting has at most {JobPosting.MaxTerms} terms, each of 1 to {JobPosting.MaxTermLength} characters.");
        }

        if (Terms.Any(term => !Enum.IsDefined(term.Level)))
        {
            throw new DomainRuleException("A term's requirement level is Required, NiceToHave or Mentioned.");
        }

        if (Terms.Select(term => Spelling.KeyOf(term.Spelling)).Distinct(StringComparer.Ordinal).Count() != Terms.Count)
        {
            throw new DomainRuleException("A posting states each term once.");
        }
    }

    private static void CheckText(string? value, string field, int maxLength, bool required = false)
    {
        if (required && string.IsNullOrWhiteSpace(value))
        {
            throw new DomainRuleException($"A posting has a {field}.");
        }

        if (value?.Length > maxLength)
        {
            throw new DomainRuleException($"A posting's {field} has at most {maxLength} characters.");
        }
    }
}

/// <summary>
/// A Job Posting was cataloged: the full posting, so a consumer never asks Catalog for it.
/// </summary>
public sealed record PostingCataloged(
    Guid Id,
    TenantId TenantId,
    string PostingId,
    int PostingVersion,
    DateTimeOffset OccurredAt,
    Uri Link,
    JobPostingDetails Posting,
    PostingClassification Classification);

/// <summary>
/// A Job Posting changed, after a duplicate merge or a taxonomy change: its whole snapshot again,
/// with its aliases, so a consumer holding one of them knows it now means this posting.
/// </summary>
public sealed record PostingRecataloged(
    Guid Id,
    TenantId TenantId,
    string PostingId,
    int PostingVersion,
    DateTimeOffset OccurredAt,
    Uri Link,
    JobPostingDetails Posting,
    PostingClassification Classification,
    IReadOnlyList<string> Aliases);
