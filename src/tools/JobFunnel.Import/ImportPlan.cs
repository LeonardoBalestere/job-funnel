using JobFunnel.Catalog.Domain.Postings;

namespace JobFunnel.Import;

/// <summary>
/// Funnel's Statuses in their order, as the API names them.
/// </summary>
internal static class Statuses
{
    public const string Discarded = "Discarded";

    public static readonly IReadOnlyList<string> Ordered = ["New", "ToApply", "Applied", "Interview", "Offer", "Accepted", Discarded];

    public static readonly IReadOnlySet<string> DiscardReasons = new HashSet<string>(StringComparer.Ordinal)
    {
        "NotInterested", "RejectedByCompany", "NoResponse", "PostingClosed", "OfferDeclined", "Duplicate",
    };

    public static int Rank(string status) => Ordered.ToList().IndexOf(status);
}

/// <summary>
/// The Opportunity of a posting as Funnel has it now.
/// </summary>
internal sealed record OpportunityState(Guid Id, string Status, string? DiscardReason, int Version, string Notes);

/// <summary>
/// What the import does, or would do, for one posting.
/// </summary>
internal abstract record ImportStep
{
    /// <summary>
    /// Registers the posting in Catalog, from which Funnel creates its Opportunity.
    /// </summary>
    public sealed record Register : ImportStep;

    public sealed record ChangeStatus(string Status, string? DiscardReason) : ImportStep;

    public sealed record ReplaceNotes(string Notes) : ImportStep;

    /// <summary>
    /// Something the owner changed since stays as it is; the reason says what.
    /// </summary>
    public sealed record Keep(string Reason) : ImportStep;
}

/// <summary>
/// Decides, from a posting of the file and its Opportunity, the steps that bring the Opportunity
/// to the prototype's Status and notes. Nothing is decided twice: once an Opportunity has them,
/// the plan is empty, so running the import again changes nothing. What the owner changed in this
/// system after an earlier import, a later Status or other notes, is kept.
/// </summary>
internal static class ImportPlan
{
    /// <summary>
    /// The posting's id, as Catalog derives it from its link, or null for a link Catalog refuses.
    /// </summary>
    public static string? PostingIdOf(ImportedPosting posting) =>
        NormalizedLink.TryOf(posting.Url, out var link) ? link.PostingId : null;

    /// <summary>
    /// Why the posting cannot be imported as written, or null.
    /// </summary>
    public static string? Problem(ImportedPosting posting)
    {
        ArgumentNullException.ThrowIfNull(posting);
        if (PostingIdOf(posting) is null)
        {
            return "its link is not an absolute http or https link";
        }

        if (Statuses.Rank(posting.Status) < 0)
        {
            return $"{posting.Status} is not a status";
        }

        if (posting.Status == Statuses.Discarded != (posting.DiscardReason is not null))
        {
            return "a discard reason goes with Discarded, and only with it";
        }

        if (posting.DiscardReason is { } reason && !Statuses.DiscardReasons.Contains(reason))
        {
            return $"{reason} is not a discard reason";
        }

        return null;
    }

    /// <summary>
    /// The steps for <paramref name="posting"/>, given its Opportunity, null when Funnel has none
    /// yet. Without an Opportunity the plan starts with registering the posting, and the rest is
    /// planned once Funnel has created it.
    /// </summary>
    public static IReadOnlyList<ImportStep> For(ImportedPosting posting, OpportunityState? current)
    {
        ArgumentNullException.ThrowIfNull(posting);
        if (current is null)
        {
            return [new ImportStep.Register()];
        }

        var steps = new List<ImportStep>();
        var target = posting.Status;
        if (current.Status == target)
        {
            if (target == Statuses.Discarded && current.DiscardReason != posting.DiscardReason)
            {
                steps.Add(new ImportStep.Keep($"discarded as {current.DiscardReason}, not {posting.DiscardReason}"));
            }
        }
        else if (current.Status == Statuses.Discarded)
        {
            steps.Add(new ImportStep.Keep($"discarded since, as {current.DiscardReason}; the file says {target}"));
        }
        else if (target == Statuses.Discarded || Statuses.Rank(target) > Statuses.Rank(current.Status))
        {
            steps.Add(new ImportStep.ChangeStatus(target, posting.DiscardReason));
        }
        else
        {
            steps.Add(new ImportStep.Keep($"already {current.Status}, past the file's {target}"));
        }

        var notes = posting.Notes?.Trim() ?? "";
        if (notes.Length > 0 && current.Notes != notes)
        {
            steps.Add(current.Notes.Length == 0
                ? new ImportStep.ReplaceNotes(notes)
                : new ImportStep.Keep("has other notes, which are kept"));
        }

        return steps;
    }
}
