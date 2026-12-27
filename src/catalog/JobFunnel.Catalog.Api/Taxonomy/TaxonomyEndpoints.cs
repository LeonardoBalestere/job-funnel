using JobFunnel.Catalog.Application.Taxonomy;
using JobFunnel.Catalog.Domain.Taxonomy;
using Microsoft.AspNetCore.Http.HttpResults;

namespace JobFunnel.Catalog.Api.Taxonomy;

/// <summary>
/// The owner curates the Taxonomy (docs/domain-model.md, "Curation flow"): decides the Mapping
/// Suggestions, merges Terms and records each Term's Coverage. A decision that changes how a
/// spelling or channel resolves recatalogs the postings carrying it before it answers.
/// </summary>
internal static class TaxonomyEndpoints
{
    public static IEndpointRouteBuilder MapTaxonomyEndpoints(this IEndpointRouteBuilder v1)
    {
        var taxonomy = v1.MapGroup("/taxonomy").WithTags("Taxonomy");

        taxonomy.MapGet("/suggestions", ListSuggestionsAsync)
            .WithName("ListMappingSuggestions")
            .WithSummary("Lists the spellings and channels waiting for a decision, the most carried first")
            .WithDescription(
                "A spelling or channel is pending while no Term or Channel has it and the owner has not ignored it. " +
                "Occurrences counts the postings carrying it now; the search agent's proposal, if any, comes with it.");

        taxonomy.MapPost("/suggestions/decision", DecideAsync)
            .WithName("DecideMappingSuggestion")
            .WithSummary("Approves a pending spelling or channel as new, maps it to an existing one, or ignores it")
            .WithDescription(
                "Approve creates a Term or Channel named name, or the agent's proposed name, or the raw value; Map adds the raw " +
                "value to targetId; Ignore keeps it from coming back. The postings carrying it are recataloged and announced " +
                "with PostingRecataloged; a Term's change is announced with TaxonomyChanged. 404 when the raw value is not " +
                "pending or the target does not exist; 409 when the name is already another Term's or Channel's.")
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesValidationProblem();

        taxonomy.MapPost("/seed", SeedAsync)
            .WithName("SeedTaxonomy")
            .WithSummary("Makes every pending spelling a Term of its own, to start the Taxonomy from the terms already collected")
            .WithDescription("Spellings that mean one Term are merged afterwards. Running it again finds nothing pending and changes nothing.");

        taxonomy.MapGet("/terms", ListTermsAsync)
            .WithName("ListTerms")
            .WithSummary("Lists the Terms with their spellings, Coverage, Evidence and how many postings carry each");

        taxonomy.MapPut("/terms/{id}/coverage", SetCoverageAsync)
            .WithName("SetTermCoverage")
            .WithSummary("Records how the owner's résumé covers a Term, with the evidence")
            .ProducesValidationProblem();

        taxonomy.MapPost("/terms/{id}/merge", MergeAsync)
            .WithName("MergeTerms")
            .WithSummary("Merges this Term into another: its spellings move there, its postings are recataloged, and it is removed")
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesValidationProblem();

        taxonomy.MapGet("/channels", ListChannelsAsync)
            .WithName("ListChannels")
            .WithSummary("Lists the Channels with their aliases");
        return v1;
    }

    private static async Task<Ok<MappingSuggestionList>> ListSuggestionsAsync(CurationHandler curation, CancellationToken cancellationToken) =>
        TypedResults.Ok(new MappingSuggestionList(await curation.ListPendingAsync(cancellationToken)));

    private static async Task<Results<Ok<CurationDone>, NotFound, ProblemHttpResult, ValidationProblem>> DecideAsync(
        SuggestionDecisionRequest decision, CurationHandler curation, CancellationToken cancellationToken) =>
        Answer(await curation.DecideAsync(
            new SuggestionDecision(decision.Kind, decision.RawValue ?? "", decision.Action, decision.TargetId, decision.Name, decision.Category),
            cancellationToken));

    private static async Task<Ok<SeedResult>> SeedAsync(CurationHandler curation, CancellationToken cancellationToken) =>
        TypedResults.Ok(await curation.SeedAsync(cancellationToken));

    private static async Task<Ok<TermList>> ListTermsAsync(CurationHandler curation, CancellationToken cancellationToken) =>
        TypedResults.Ok(new TermList(await curation.ListTermsAsync(cancellationToken)));

    private static async Task<Results<Ok<CurationDone>, NotFound, ProblemHttpResult, ValidationProblem>> SetCoverageAsync(
        string id, CoverageRequest coverage, CurationHandler curation, CancellationToken cancellationToken) =>
        Answer(await curation.SetCoverageAsync(id, coverage.Coverage, coverage.Evidence, cancellationToken));

    private static async Task<Results<Ok<CurationDone>, NotFound, ProblemHttpResult, ValidationProblem>> MergeAsync(
        string id, MergeTermsRequest merge, CurationHandler curation, CancellationToken cancellationToken) =>
        Answer(await curation.MergeTermsAsync(id, merge.IntoTermId ?? "", cancellationToken));

    private static async Task<Ok<ChannelList>> ListChannelsAsync(CurationHandler curation, CancellationToken cancellationToken) =>
        TypedResults.Ok(new ChannelList(await curation.ListChannelsAsync(cancellationToken)));

    private static Results<Ok<CurationDone>, NotFound, ProblemHttpResult, ValidationProblem> Answer(CurationResult result) => result.Outcome switch
    {
        CurationOutcome.Done => TypedResults.Ok(new CurationDone(result.Id, result.Recataloged)),
        CurationOutcome.NotFound => TypedResults.NotFound(),
        CurationOutcome.Conflict => TypedResults.Problem(
            "The name or a spelling is already another Term's or Channel's.", statusCode: StatusCodes.Status409Conflict, title: "Already in the Taxonomy"),
        _ => TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["decision"] = [result.Reason ?? "Invalid."] }),
    };
}

internal sealed record MappingSuggestionList(IReadOnlyList<PendingSuggestion> Items);

internal sealed record TermList(IReadOnlyList<CuratedTerm> Items);

internal sealed record ChannelList(IReadOnlyList<ChannelListing> Items);

/// <summary>
/// The Term or Channel the decision made or changed, if any, and how many postings it recataloged.
/// </summary>
internal sealed record CurationDone(string? Id, int Recataloged);

internal sealed class SuggestionDecisionRequest
{
    public required SuggestionKind Kind { get; init; }

    /// <summary>
    /// The pending spelling or channel, as listed.
    /// </summary>
    public required string? RawValue { get; init; }

    public required SuggestionAction Action { get; init; }

    /// <summary>
    /// For Map: the Term's or Channel's id.
    /// </summary>
    public string? TargetId { get; init; }

    /// <summary>
    /// For Approve: the new Term's or Channel's canonical name; the agent's proposal or the raw value when left out.
    /// </summary>
    public string? Name { get; init; }

    /// <summary>
    /// For Approve of a Term: its category.
    /// </summary>
    public string? Category { get; init; }
}

internal sealed class CoverageRequest
{
    public required Coverage Coverage { get; init; }

    public string? Evidence { get; init; }
}

internal sealed class MergeTermsRequest
{
    /// <summary>
    /// The Term that survives.
    /// </summary>
    public required string? IntoTermId { get; init; }
}
