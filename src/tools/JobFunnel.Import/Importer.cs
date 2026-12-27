namespace JobFunnel.Import;

/// <summary>
/// What the import did, or would do, for one posting of the file.
/// </summary>
internal sealed record ImportOutcome(int Line, string? PostingId, string Title, IReadOnlyList<string> Done, string? Problem = null);

/// <summary>
/// Imports the file posting by posting: registers in Catalog what Funnel does not have yet, waits
/// for Funnel to create its Opportunity from <c>PostingCataloged</c>, then applies its Status and
/// notes (<see cref="ImportPlan"/>). A dry run reads the same and reports the same, but changes
/// nothing.
/// </summary>
internal sealed class Importer(JobFunnelApi api, TimeProvider time, TimeSpan? waitForOpportunity = null)
{
    private readonly TimeSpan _wait = waitForOpportunity ?? TimeSpan.FromSeconds(60);

    public async Task<IReadOnlyList<ImportOutcome>> RunAsync(IReadOnlyList<ImportedPosting> postings, bool dryRun, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(postings);
        var opportunities = await api.OpportunitiesAsync(cancellationToken);
        var outcomes = new List<ImportOutcome>(postings.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < postings.Count; index++)
        {
            var posting = postings[index];
            var postingId = ImportPlan.PostingIdOf(posting);
            var problem = ImportPlan.Problem(posting)
                ?? (postingId is not null && !seen.Add(postingId) ? "an earlier posting of the file has the same link, once normalized" : null);
            if (problem is not null)
            {
                outcomes.Add(new ImportOutcome(index + 1, postingId, posting.Title, [], problem));
                continue;
            }

            outcomes.Add(new ImportOutcome(index + 1, postingId, posting.Title, await ImportAsync(posting, postingId!, opportunities, dryRun, cancellationToken)));
        }

        return outcomes;
    }

    private async Task<List<string>> ImportAsync(
        ImportedPosting posting,
        string postingId,
        Dictionary<string, OpportunityState> opportunities,
        bool dryRun,
        CancellationToken cancellationToken)
    {
        var done = new List<string>();
        var current = opportunities.GetValueOrDefault(postingId);
        if (current is null)
        {
            done.Add(dryRun ? "would register the posting" : "registered the posting");
            if (dryRun)
            {
                // Funnel would create it as the origin decides: a posting added by hand is ToApply.
                current = new OpportunityState(Guid.Empty, posting.Origin == "Manual" ? "ToApply" : "New", null, 1, "");
            }
            else
            {
                await api.RegisterAsync(posting, cancellationToken);
                current = await WaitForOpportunityAsync(postingId, cancellationToken);
            }
        }
        else
        {
            current = current with { Notes = await api.NotesAsync(current.Id, cancellationToken) };
        }

        foreach (var step in ImportPlan.For(posting, current))
        {
            switch (step)
            {
                case ImportStep.ChangeStatus change:
                    done.Add($"{(dryRun ? "would change" : "changed")} {current.Status} to {change.Status}{(change.DiscardReason is null ? "" : $" ({change.DiscardReason})")}");
                    if (!dryRun)
                    {
                        await api.ChangeStatusAsync(current, change.Status, change.DiscardReason, cancellationToken);
                    }

                    break;
                case ImportStep.ReplaceNotes notes:
                    done.Add(dryRun ? "would set the notes" : "set the notes");
                    if (!dryRun)
                    {
                        await api.ReplaceNotesAsync(current.Id, notes.Notes, cancellationToken);
                    }

                    break;
                case ImportStep.Keep keep:
                    done.Add($"kept: {keep.Reason}");
                    break;
            }
        }

        return done;
    }

    private async Task<OpportunityState> WaitForOpportunityAsync(string postingId, CancellationToken cancellationToken)
    {
        var deadline = time.GetUtcNow() + _wait;
        while (true)
        {
            if ((await api.OpportunitiesAsync(cancellationToken)).GetValueOrDefault(postingId) is { } created)
            {
                return created;
            }

            if (time.GetUtcNow() >= deadline)
            {
                throw new TimeoutException($"Funnel has no Opportunity for posting {postingId} after {_wait}; is the broker up? Running the import again resumes it.");
            }

            await Task.Delay(TimeSpan.FromSeconds(1), time, cancellationToken);
        }
    }
}
