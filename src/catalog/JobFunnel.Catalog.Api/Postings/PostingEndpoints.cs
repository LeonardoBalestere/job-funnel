using JobFunnel.Catalog.Application.Postings;
using JobFunnel.Catalog.Domain;
using JobFunnel.Catalog.Domain.Postings;
using Microsoft.AspNetCore.Http.HttpResults;

namespace JobFunnel.Catalog.Api.Postings;

/// <summary>
/// The owner registers a Job Posting by hand (ADR 0002). Catalog derives its id from its link,
/// stores it and announces it with <c>PostingCataloged</c>, from which Funnel creates its
/// Opportunity. Registering a link the tenant already has changes nothing.
/// </summary>
internal static class PostingEndpoints
{
    public static IEndpointRouteBuilder MapPostingEndpoints(this IEndpointRouteBuilder v1)
    {
        v1.MapPost("/postings", RegisterAsync)
            .WithTags("Postings")
            .WithName("RegisterJobPosting")
            .WithSummary("Registers a job posting, which enters the funnel shortly after")
            .WithDescription(
                "The posting's id is derived from its normalized link, as docs/domain-model.md describes, so a link the " +
                "catalog already has, in any of the forms that normalize alike, is the same posting: registering it again " +
                "changes nothing and answers 200. A posting added by hand (origin Manual) has no fit assessment.");
        return v1;
    }

    private static async Task<Results<Created<RegisteredJobPosting>, Ok<RegisteredJobPosting>, ValidationProblem>> RegisterAsync(
        RegisterJobPostingRequest posting,
        RegisterJobPostingHandler handler,
        CancellationToken cancellationToken)
    {
        if (posting.Url is null)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["url"] = ["A posting has a link."] });
        }

        JobPostingRegistration registration;
        try
        {
            registration = await handler.HandleAsync(new RegisterJobPosting(posting.Url, posting.ToDetails()), cancellationToken);
        }
        catch (DomainRuleException broken)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["posting"] = [broken.Message] });
        }

        var registered = new RegisteredJobPosting(registration.PostingId);
        return registration.AlreadyRegistered
            ? TypedResults.Ok(registered)
            : TypedResults.Created((string?)null, registered);
    }
}

/// <summary>
/// The posting's id, derived from its link.
/// </summary>
internal sealed record RegisteredJobPosting(string PostingId);

/// <summary>
/// A Job Posting to register. Optional text left out or null is empty.
/// </summary>
internal sealed class RegisterJobPostingRequest
{
    public required string Title { get; init; }

    public required string Company { get; init; }

    /// <summary>
    /// An absolute http or https link to the original posting; its id is derived from it.
    /// </summary>
    public required Uri? Url { get; init; }

    public string? Location { get; init; }

    public required WorkMode WorkMode { get; init; }

    public string? Level { get; init; }

    public bool International { get; init; }

    public string? SalaryText { get; init; }

    public string? Channel { get; init; }

    public required Origin Origin { get; init; }

    /// <summary>
    /// From 0 to 100, with its reason; left out for a posting added by hand.
    /// </summary>
    public int? FitScore { get; init; }

    public string? FitReason { get; init; }

    public DateOnly? PublishedAt { get; init; }

    /// <summary>
    /// The canonical names of the posting's terms.
    /// </summary>
    public IReadOnlyList<string>? Terms { get; init; }

    public JobPostingDetails ToDetails() => new()
    {
        Title = Title?.Trim() ?? "",
        Company = Company?.Trim() ?? "",
        Location = Location?.Trim() ?? "",
        WorkMode = WorkMode,
        Level = Level?.Trim() ?? "",
        International = International,
        SalaryText = SalaryText?.Trim() ?? "",
        Channel = Channel?.Trim() ?? "",
        Origin = Origin,
        FitScore = FitScore,
        FitReason = string.IsNullOrWhiteSpace(FitReason) ? null : FitReason.Trim(),
        PublishedAt = PublishedAt,
        Terms = Terms?.Select(term => term.Trim()).Distinct(StringComparer.Ordinal).ToList() ?? [],
    };
}
