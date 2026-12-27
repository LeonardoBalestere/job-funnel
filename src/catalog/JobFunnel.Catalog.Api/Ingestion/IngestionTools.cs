using System.ComponentModel;
using JobFunnel.Catalog.Api.Postings;
using JobFunnel.Catalog.Application.Ingestion;
using JobFunnel.Catalog.Application.Postings;
using JobFunnel.Catalog.Application.Taxonomy;
using JobFunnel.Catalog.Application.Tenancy;
using JobFunnel.Catalog.Domain.Taxonomy;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace JobFunnel.Catalog.Api.Ingestion;

/// <summary>
/// The search agent's tools (docs/architecture.md, "Search agent interface"). They are
/// append-only: they read no notes or salaries, change no Opportunity and alter no existing
/// posting.
/// </summary>
[McpServerToolType]
internal sealed class IngestionTools(
    IJobPostingRepository postings,
    SubmitPostingsHandler submit,
    ITaxonomyRepository taxonomy,
    SuggestMappingsHandler suggest,
    ITenantContext tenant)
{
    [McpServerTool(Name = "list_posting_ids", ReadOnly = true, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Lists the id and every alias of each posting already known, so that a posting already submitted is not submitted again. An id is the first 16 hexadecimal characters of the SHA-1 of the posting's normalized link.")]
    public async Task<KnownPostingIds> ListPostingIdsAsync(CancellationToken cancellationToken) =>
        new(await postings.ListKnownIdsAsync(tenant.TenantId, cancellationToken));

    [McpServerTool(Name = "read_taxonomy", ReadOnly = true, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Lists the owner's taxonomy: each canonical term with its category and the spellings known to mean it, and each known channel with its aliases. Submit a posting's terms and channel in these canonical forms when they match; propose a mapping with suggest_mapping for a spelling or channel that is not here.")]
    public async Task<TaxonomyView> ReadTaxonomyAsync(CancellationToken cancellationToken)
    {
        var listing = await taxonomy.ListAsync(tenant.TenantId, cancellationToken);
        return new TaxonomyView(
            [.. listing.Terms.Select(t => new TaxonomyTermView(t.Id, t.Name, t.Category, t.Spellings))],
            [.. listing.Channels.Select(c => new TaxonomyChannelView(c.Id, c.Name, c.Aliases))]);
    }

    [McpServerTool(Name = "suggest_mapping", Destructive = false, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Proposes, for spellings or channels not in the taxonomy, either the existing term or channel each one means (by its id from read_taxonomy) or a name for a new one. A proposal only waits for the owner's decision; it changes nothing else. A raw value already known, already decided by the owner or already proposed is left as it is.")]
    public async Task<SuggestedMappings> SuggestMappingAsync(
        [Description("At most 50 proposals. Kind is Term or Channel; give either suggestedTargetId or suggestedNewName, not both.")]
        IReadOnlyList<MappingProposal> proposals,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(proposals);
        try
        {
            var outcomes = await suggest.HandleAsync(
                [.. proposals.Select(p => p is null ? null! : new ProposedMapping(p.Kind, p.RawValue ?? "", p.SuggestedTargetId, p.SuggestedNewName))],
                cancellationToken);
            return new SuggestedMappings(outcomes);
        }
        catch (ArgumentException tooMany)
        {
            throw new McpException(tooMany.Message, tooMany);
        }
    }

    [McpServerTool(Name = "submit_postings", Destructive = false, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Submits job postings found by the search, each with its fit assessment, channel, origin and terms. A new posting enters the funnel as a New Opportunity; one whose id or alias is known changes nothing; one that breaks a rule is rejected with its reason, without affecting the others. A batch is limited in size, and the postings submitted each day are limited.")]
    public async Task<SubmittedPostings> SubmitPostingsAsync(
        [Description("The postings, in any order. Origin is AutomatedSearch or EmailAlert; WorkMode is Remote, Hybrid or OnSite. Each term is its spelling with a requirementLevel of Required, NiceToHave or Mentioned; use the taxonomy's canonical spelling when one matches.")]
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
/// The taxonomy as the search agent sees it: no Coverage or Evidence.
/// </summary>
internal sealed record TaxonomyView(IReadOnlyList<TaxonomyTermView> Terms, IReadOnlyList<TaxonomyChannelView> Channels);

internal sealed record TaxonomyTermView(string Id, string Name, string Category, IReadOnlyList<string> Spellings);

internal sealed record TaxonomyChannelView(string Id, string Name, IReadOnlyList<string> Aliases);

/// <summary>
/// A proposed mapping for an unknown spelling or channel.
/// </summary>
internal sealed class MappingProposal
{
    public required SuggestionKind Kind { get; init; }

    /// <summary>
    /// The spelling or channel as found.
    /// </summary>
    public required string RawValue { get; init; }

    /// <summary>
    /// The id of the existing term or channel it means.
    /// </summary>
    public string? SuggestedTargetId { get; init; }

    /// <summary>
    /// The canonical name of a new term or channel.
    /// </summary>
    public string? SuggestedNewName { get; init; }
}

/// <summary>
/// What became of each proposal, in order: Recorded, AlreadyKnown, AlreadySuggested or Rejected.
/// </summary>
internal sealed record SuggestedMappings(IReadOnlyList<SuggestionOutcome> Outcomes);

/// <summary>
/// What became of each submitted posting, in the order submitted.
/// </summary>
internal sealed record SubmittedPostings(IReadOnlyList<SubmissionOutcome> Outcomes);
