using System.ComponentModel;
using JobFunnel.Catalog.Api.Postings;
using JobFunnel.Catalog.Application.Ingestion;
using JobFunnel.Catalog.Application.Postings;
using JobFunnel.Catalog.Application.Tenancy;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace JobFunnel.Catalog.Api.Ingestion;

/// <summary>
/// The search agent's tools (docs/architecture.md, "Search agent interface"). They are
/// append-only: they read no notes or salaries, change no Opportunity and alter no existing
/// posting.
/// </summary>
[McpServerToolType]
internal sealed class IngestionTools(IJobPostingRepository postings, SubmitPostingsHandler submit, ITenantContext tenant)
{
    [McpServerTool(Name = "list_posting_ids", ReadOnly = true, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Lists the id and every alias of each posting already known, so that a posting already submitted is not submitted again. An id is the first 16 hexadecimal characters of the SHA-1 of the posting's normalized link.")]
    public async Task<KnownPostingIds> ListPostingIdsAsync(CancellationToken cancellationToken) =>
        new(await postings.ListKnownIdsAsync(tenant.TenantId, cancellationToken));

    [McpServerTool(Name = "submit_postings", Destructive = false, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Submits job postings found by the search, each with its fit assessment, channel, origin and terms. A new posting enters the funnel as a New Opportunity; one whose id or alias is known changes nothing; one that breaks a rule is rejected with its reason, without affecting the others. A batch is limited in size, and the postings submitted each day are limited.")]
    public async Task<SubmittedPostings> SubmitPostingsAsync(
        [Description("The postings, in any order. Origin is AutomatedSearch or EmailAlert; WorkMode is Remote, Hybrid or OnSite.")]
        IReadOnlyList<RegisterJobPostingRequest> postings,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(postings);
        var commands = new List<RegisterJobPosting>(postings.Count);
        var outcomes = new SubmissionOutcome?[postings.Count];
        for (var index = 0; index < postings.Count; index++)
        {
            if (postings[index]?.Url is not { } link)
            {
                outcomes[index] = new SubmissionOutcome(null, SubmissionResult.Rejected, "A posting has a link.");
                continue;
            }

            commands.Add(new RegisterJobPosting(link, postings[index].ToDetails()));
        }

        IReadOnlyList<SubmissionOutcome> submitted;
        try
        {
            submitted = await submit.HandleAsync(new SubmitPostings(commands), cancellationToken);
        }
        catch (SubmissionRefusedException refused)
        {
            throw new McpException(refused.Message, refused);
        }

        // The postings without a link keep their places among the others.
        var next = 0;
        IReadOnlyList<SubmissionOutcome> all = [.. outcomes.Select(outcome => outcome ?? submitted[next++])];
        IngestionMetrics.Record(all);
        return new SubmittedPostings(all);
    }
}

/// <summary>
/// Every id and alias the owner's tenant has.
/// </summary>
internal sealed record KnownPostingIds(IReadOnlyList<string> Ids);

/// <summary>
/// What became of each submitted posting, in the order submitted.
/// </summary>
internal sealed record SubmittedPostings(IReadOnlyList<SubmissionOutcome> Outcomes);
