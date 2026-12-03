using System.Text.Json.Nodes;
using JobFunnel.Funnel.Application.Opportunities;
using JobFunnel.Funnel.Domain.Opportunities;
using JobFunnel.Funnel.Domain.Postings;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.OpenApi;

namespace JobFunnel.Funnel.Api.Opportunities;

/// <summary>
/// Provisional: until Catalog exists, the owner registers postings here, and the endpoint sends
/// Funnel's internal <see cref="RegisterPosting"/> command. Phase 2 deletes this file, moves
/// manual entry to Catalog and sends the same command from the <c>PostingCataloged</c> consumer
/// (ADR 0002).
/// </summary>
/// <remarks>
/// ADR 0011 keeps <c>/v1</c> backward compatible except for operations marked provisional in the
/// contract, which may be removed within a version; this is one, so phase 2 can remove it.
/// </remarks>
internal static class ProvisionalRegistrationEndpoint
{
    // The one statement of the rules, which NormalizedLink's unit tests check row for row.
    private const string LinkNormalizationRules =
        "https://github.com/LeonardoBalestere/job-funnel/blob/main/docs/domain-model.md#link-normalization";

    public static IEndpointRouteBuilder MapProvisionalRegistrationEndpoint(this IEndpointRouteBuilder v1)
    {
        v1.MapPost("/opportunities", RegisterAsync)
            .WithTags("Opportunities")
            .WithName("RegisterPosting")
            .WithSummary("Provisional: registers a posting, which enters the funnel as an opportunity")
            .WithDescription(
                "Provisional until postings are cataloged: a later release removes this operation from v1, as an " +
                "exception to the API's backward compatibility, and postings are added through the catalog instead. " +
                "The posting id is derived from the link, which is normalized first: among other rules it becomes https " +
                "and loses its default port, its fragment and known tracking parameters, and its other query parameters " +
                "are sorted by name. The id is the first 16 hexadecimal characters, in lowercase, of the SHA-1 of the " +
                "normalized link encoded as UTF-8, and the opportunity keeps the normalized link, so links that " +
                "normalize alike are the same posting. The rules, with examples: " + LinkNormalizationRules + ". " +
                "A posting added by hand (origin Manual) has no fit assessment and enters the funnel as ToApply; one found automatically " +
                "enters as New. Registering a posting the funnel already has changes nothing and answers 200 with the " +
                "opportunity it already has.")
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                // For tooling and reviewers; client generators usually ignore extensions, so the summary says it too.
                operation.Extensions ??= new Dictionary<string, IOpenApiExtension>();
                operation.Extensions["x-provisional"] = new JsonNodeExtension(JsonValue.Create(true));
                return Task.CompletedTask;
            });

        return v1;
    }

    // Created when the posting entered the funnel; OK, with the Opportunity it already had, when
    // it was registered before.
    private static async Task<Results<Created<RegisteredOpportunity>, Ok<RegisteredOpportunity>, ValidationProblem>> RegisterAsync(
        RegisterPostingRequest posting,
        RegisterPostingHandler handler,
        CancellationToken cancellationToken)
    {
        var errors = posting.Validate();
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var command = posting.ToCommand();
        var registration = await handler.HandleAsync(command, cancellationToken);
        var registered = new RegisteredOpportunity(registration.OpportunityId, command.PostingId);
        return registration.AlreadyRegistered
            ? TypedResults.Ok(registered)
            : TypedResults.Created((string?)null, registered);
    }
}

/// <summary>
/// The Opportunity a registered posting has, and the posting's id, derived from its link.
/// </summary>
internal sealed record RegisteredOpportunity(Guid Id, string PostingId);

/// <summary>
/// A Job Posting to register, with the fields its Posting Snapshot copies. Optional text left out
/// or null is empty. The posting's id is not among them: it is derived from the link.
/// </summary>
internal sealed class RegisterPostingRequest
{
    public required string Title { get; init; }

    public required string Company { get; init; }

    /// <summary>
    /// An absolute http or https link to the original posting. The posting's id is derived from it,
    /// once normalized, and the Posting Snapshot keeps it normalized.
    /// </summary>
    public required Uri Url { get; init; }

    public string? Location { get; init; }

    public required WorkMode WorkMode { get; init; }

    public string? Level { get; init; }

    public bool International { get; init; }

    public string? SalaryText { get; init; }

    public string? Channel { get; init; }

    /// <summary>
    /// <see cref="Origin.Manual"/> for a posting added by hand, which enters the funnel as
    /// <see cref="OpportunityStatus.ToApply"/>; any other origin enters as <see cref="OpportunityStatus.New"/>.
    /// </summary>
    public required Origin Origin { get; init; }

    /// <summary>
    /// From 0 to 100; left out, with the reason, for a posting added by hand, which has no fit assessment.
    /// </summary>
    public int? FitScore { get; init; }

    public string? FitReason { get; init; }

    public DateOnly? PublishedAt { get; init; }

    /// <summary>
    /// The canonical names of the posting's terms.
    /// </summary>
    public IReadOnlyList<string>? Terms { get; init; }

    /// <summary>
    /// The version of the Job Posting; 1 unless it changed since it was published.
    /// </summary>
    public int PostingVersion { get; init; } = 1;

    /// <summary>
    /// What keeps the posting from being registered, by field; empty when it is valid.
    /// </summary>
    public Dictionary<string, string[]> Validate()
    {
        var errors = new Dictionary<string, string[]>();

        ValidateText(errors, "title", Title, PostingSnapshot.MaxTitleLength, required: true);
        ValidateText(errors, "company", Company, PostingSnapshot.MaxCompanyLength, required: true);
        ValidateText(errors, "location", Location, PostingSnapshot.MaxLocationLength);
        ValidateText(errors, "level", Level, PostingSnapshot.MaxLevelLength);
        ValidateText(errors, "salaryText", SalaryText, PostingSnapshot.MaxSalaryTextLength);
        ValidateText(errors, "channel", Channel, PostingSnapshot.MaxChannelLength);
        ValidateText(errors, "fitReason", FitReason, PostingSnapshot.MaxFitReasonLength);

        // The column holds the normalized link, which can be longer: an http link gains a character
        // as https, and a host in Unicode grows in Punycode.
        if (!NormalizedLink.TryOf(Url, out var link))
        {
            errors["url"] = ["An absolute http or https link is required."];
        }
        else if (link.Value.Length > PostingSnapshot.MaxUrlLength)
        {
            errors["url"] = [$"At most {PostingSnapshot.MaxUrlLength} characters once normalized."];
        }

        // Binding accepts any number for an enum; only the named values are valid.
        if (!Enum.IsDefined(WorkMode))
        {
            errors["workMode"] = ["Unknown work mode."];
        }

        if (!Enum.IsDefined(Origin))
        {
            errors["origin"] = ["Unknown origin."];
        }

        if (FitScore is < 0 or > 100)
        {
            errors["fitScore"] = ["From 0 to 100."];
        }

        if (Origin == Origin.Manual)
        {
            if (FitScore is not null)
            {
                errors["fitScore"] = ["A posting added by hand has no fit assessment."];
            }

            if (FitReason is not null)
            {
                errors["fitReason"] = ["A posting added by hand has no fit assessment."];
            }
        }

        if (PostingVersion < 1)
        {
            errors["postingVersion"] = ["At least 1."];
        }

        if (Terms?.Any(string.IsNullOrWhiteSpace) == true)
        {
            errors["terms"] = ["A term cannot be blank."];
        }

        return errors;
    }

    /// <summary>
    /// The command that registers this posting, under the id derived from its normalized link.
    /// </summary>
    public RegisterPosting ToCommand()
    {
        var link = NormalizedLink.Of(Url);
        return new RegisterPosting(link.PostingId, ToSnapshot(new Uri(link.Value)));
    }

    private PostingSnapshot ToSnapshot(Uri normalizedLink) => new()
    {
        Title = Title,
        Company = Company,
        Url = normalizedLink,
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
        Terms = Terms ?? [],
        PostingVersion = PostingVersion,
    };

    private static void ValidateText(Dictionary<string, string[]> errors, string field, string? value, int maxLength, bool required = false)
    {
        if (required && string.IsNullOrWhiteSpace(value))
        {
            errors[field] = ["Required."];
        }
        else if (value?.Length > maxLength)
        {
            errors[field] = [$"At most {maxLength} characters."];
        }
    }
}
