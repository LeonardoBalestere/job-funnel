using System.Text.Json.Nodes;
using JobFunnel.Funnel.Application.Opportunities;
using JobFunnel.Funnel.Domain.Opportunities;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.OpenApi;

namespace JobFunnel.Funnel.Api.Opportunities;

/// <summary>
/// Provisional: until Catalog exists, the owner registers postings here, and the endpoint sends
/// Funnel's internal <see cref="RegisterPosting"/> command. Phase 2 deletes this file, moves
/// manual entry to Catalog and sends the same command from the <c>PostingCataloged</c> consumer
/// (ADR 0002).
/// </summary>
internal static class ProvisionalPostingRegistration
{
    public static IEndpointRouteBuilder MapProvisionalPostingRegistration(this IEndpointRouteBuilder v1)
    {
        v1.MapPost("/opportunities", RegisterAsync)
            .WithTags("Opportunities")
            .WithName("RegisterPosting")
            .WithSummary("Provisional: registers a posting, which enters the funnel as an opportunity")
            .WithDescription(
                "Provisional until postings are cataloged: a later version removes this operation and postings are " +
                "added through the catalog instead. A posting added by hand (origin Manual) enters the funnel as " +
                "ToApply; one found automatically enters as New. Registering a posting the funnel already has " +
                "changes nothing and answers 200 with the opportunity it already has.")
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                // Machine-readable, so the web app's generated client can tell this operation apart.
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

        var registration = await handler.HandleAsync(posting.ToCommand(), cancellationToken);
        var registered = new RegisteredOpportunity(registration.OpportunityId);
        return registration.AlreadyRegistered
            ? TypedResults.Ok(registered)
            : TypedResults.Created((string?)null, registered);
    }
}

/// <summary>
/// The Opportunity a registered posting has.
/// </summary>
internal sealed record RegisteredOpportunity(Guid Id);

/// <summary>
/// A Job Posting to register, with the fields its Posting Snapshot copies. Optional text left out
/// or null is empty.
/// </summary>
internal sealed class RegisterPostingRequest
{
    public required string PostingId { get; init; }

    public required string Title { get; init; }

    public required string Company { get; init; }

    /// <summary>
    /// An absolute http or https link to the original posting.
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
    /// From 0 to 100; left out for a posting added by hand, which has no fit assessment.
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

        Text(errors, "postingId", PostingId, Opportunity.MaxPostingIdLength, required: true);
        Text(errors, "title", Title, PostingSnapshot.MaxTitleLength, required: true);
        Text(errors, "company", Company, PostingSnapshot.MaxCompanyLength, required: true);
        Text(errors, "location", Location, PostingSnapshot.MaxLocationLength);
        Text(errors, "level", Level, PostingSnapshot.MaxLevelLength);
        Text(errors, "salaryText", SalaryText, PostingSnapshot.MaxSalaryTextLength);
        Text(errors, "channel", Channel, PostingSnapshot.MaxChannelLength);
        Text(errors, "fitReason", FitReason, PostingSnapshot.MaxFitReasonLength);

        // Stored as Uri.ToString(), so that is the length the column limits.
        if (Url is not { IsAbsoluteUri: true } || (Url.Scheme != Uri.UriSchemeHttp && Url.Scheme != Uri.UriSchemeHttps))
        {
            errors["url"] = ["An absolute http or https link is required."];
        }
        else if (Url.ToString().Length > PostingSnapshot.MaxUrlLength)
        {
            errors["url"] = [$"At most {PostingSnapshot.MaxUrlLength} characters."];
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

    public RegisterPosting ToCommand() => new(PostingId, new PostingSnapshot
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
        Terms = Terms ?? [],
        PostingVersion = PostingVersion,
    });

    private static void Text(Dictionary<string, string[]> errors, string field, string? value, int maxLength, bool required = false)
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
