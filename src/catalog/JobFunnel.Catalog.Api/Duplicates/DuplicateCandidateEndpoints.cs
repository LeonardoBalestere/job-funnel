using JobFunnel.Catalog.Application.Duplicates;
using JobFunnel.Catalog.Domain.Postings;
using Microsoft.AspNetCore.Http.HttpResults;

namespace JobFunnel.Catalog.Api.Duplicates;

/// <summary>
/// The owner reviews the Duplicate Candidates Catalog detected (Catalog rule 3) and decides each:
/// the same posting, merged, or distinct postings.
/// </summary>
internal static class DuplicateCandidateEndpoints
{
    public static IEndpointRouteBuilder MapDuplicateCandidateEndpoints(this IEndpointRouteBuilder v1)
    {
        var candidates = v1.MapGroup("/duplicate-candidates").WithTags("Duplicate candidates");

        candidates.MapGet("/", ListAsync)
            .WithName("ListDuplicateCandidates")
            .WithSummary("Lists the pending duplicate candidates, newest first, with both postings")
            .WithDescription(
                "A candidate pairs a new posting with an existing one whose company and title match once normalized " +
                "(case, accents, punctuation and spacing ignored) under a different link. Nothing is merged until the owner decides.");

        candidates.MapPost("/{id:guid}/merge", MergeAsync)
            .WithName("MergeDuplicateCandidate")
            .WithSummary("Merges the pair: the existing posting survives and the new one becomes its alias")
            .WithDescription(
                "Catalog publishes PostingRecataloged for the survivor, with its aliases; Funnel keeps the opportunity " +
                "further along and discards the other with reason Duplicate. Resubmitting the alias's link changes nothing. " +
                "409 when the candidate was decided before or one of its postings was merged meanwhile.")
            .ProducesProblem(StatusCodes.Status409Conflict);

        candidates.MapPost("/{id:guid}/distinct", MarkDistinctAsync)
            .WithName("MarkDuplicateCandidateDistinct")
            .WithSummary("Closes the pair as two different postings; it does not come back")
            .ProducesProblem(StatusCodes.Status409Conflict);
        return v1;
    }

    private static async Task<Ok<DuplicateCandidateList>> ListAsync(ListDuplicateCandidatesHandler handler, CancellationToken cancellationToken)
    {
        var pending = await handler.HandleAsync(cancellationToken);
        return TypedResults.Ok(new DuplicateCandidateList(
        [
            .. pending.Select(p => new DuplicateCandidateView(
                p.Candidate.Id,
                p.Candidate.DetectedAt,
                DuplicatePostingView.Of(p.Existing),
                DuplicatePostingView.Of(p.New))),
        ]));
    }

    private static Task<Results<Ok<MergedDuplicate>, NotFound, ProblemHttpResult>> MergeAsync(
        Guid id, DecideDuplicateCandidateHandler handler, CancellationToken cancellationToken) =>
        DecideAsync(id, DuplicateDecision.Merge, handler, r => TypedResults.Ok(new MergedDuplicate(r.SurvivorPostingId!, r.AliasPostingId!)), cancellationToken);

    private static Task<Results<NoContent, NotFound, ProblemHttpResult>> MarkDistinctAsync(
        Guid id, DecideDuplicateCandidateHandler handler, CancellationToken cancellationToken) =>
        DecideAsync(id, DuplicateDecision.Distinct, handler, _ => TypedResults.NoContent(), cancellationToken);

    private static async Task<Results<T, NotFound, ProblemHttpResult>> DecideAsync<T>(
        Guid id,
        DuplicateDecision decision,
        DecideDuplicateCandidateHandler handler,
        Func<DuplicateDecisionResult, T> decided,
        CancellationToken cancellationToken)
        where T : IResult
    {
        var result = await handler.HandleAsync(new DecideDuplicateCandidate(id, decision), cancellationToken);
        return result.Outcome switch
        {
            DecisionOutcome.NotFound => TypedResults.NotFound(),
            DecisionOutcome.AlreadyDecided => TypedResults.Problem(
                "The candidate was decided before, or one of its postings was merged into another meanwhile.",
                statusCode: StatusCodes.Status409Conflict,
                title: "Already decided"),
            _ => decided(result),
        };
    }
}

internal sealed record DuplicateCandidateList(IReadOnlyList<DuplicateCandidateView> Items);

/// <summary>
/// A pending candidate: the posting Catalog had and the new one that matches it.
/// </summary>
internal sealed record DuplicateCandidateView(Guid Id, DateTimeOffset DetectedAt, DuplicatePostingView Existing, DuplicatePostingView New);

/// <summary>
/// A posting's display fields, enough to tell two postings apart.
/// </summary>
internal sealed record DuplicatePostingView(
    string PostingId,
    string Title,
    string Company,
    Uri Url,
    string Location,
    WorkMode WorkMode,
    string Level,
    string Channel,
    Origin Origin,
    DateOnly? PublishedAt,
    DateTimeOffset CatalogedAt)
{
    public static DuplicatePostingView Of(JobPosting posting) => new(
        posting.Id,
        posting.Details.Title,
        posting.Details.Company,
        posting.Link,
        posting.Details.Location,
        posting.Details.WorkMode,
        posting.Details.Level,
        posting.Classification.ChannelName,
        posting.Details.Origin,
        posting.Details.PublishedAt,
        posting.CatalogedAt);
}

/// <summary>
/// The posting that survived the merge and the id that became its alias.
/// </summary>
internal sealed record MergedDuplicate(string SurvivorPostingId, string AliasPostingId);
