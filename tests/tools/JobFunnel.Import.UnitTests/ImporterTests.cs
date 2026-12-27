namespace JobFunnel.Import.UnitTests;

public sealed class ImporterTests : IDisposable
{
    private readonly FakeJobFunnel _funnel = new();

    public void Dispose() => _funnel.Dispose();

    private static ImportedPosting Posting(string path, string status = "New", string? discardReason = null, string? notes = null, string origin = "AutomatedSearch") => new()
    {
        Url = new Uri($"https://jobs.example.com/{path}?utm_source=feed"),
        Title = $"Engineer {path}",
        Company = "Acme",
        WorkMode = "Remote",
        Channel = "LinkedIn",
        Origin = origin,
        Status = status,
        DiscardReason = discardReason,
        Notes = notes,
    };

    private async Task<IReadOnlyList<ImportOutcome>> ImportAsync(bool dryRun, params ImportedPosting[] postings)
    {
        using var http = new HttpClient(_funnel, disposeHandler: false) { BaseAddress = new Uri("https://api.example.com") };
        return await new Importer(new JobFunnelApi(http), TimeProvider.System, TimeSpan.FromSeconds(2))
            .RunAsync(postings, dryRun, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Each_posting_reaches_its_status_with_its_notes_and_discard_reason()
    {
        var outcomes = await ImportAsync(
            dryRun: false,
            Posting("1", "Interview", notes: "Second round on Monday"),
            Posting("2", "Discarded", "RejectedByCompany"),
            Posting("3", "ToApply", origin: "Manual"));

        outcomes.ShouldAllBe(o => o.Problem == null);
        var first = _funnel.Opportunities[outcomes[0].PostingId!];
        first.Status.ShouldBe("Interview");
        first.Notes.ShouldBe("Second round on Monday");
        _funnel.Opportunities[outcomes[1].PostingId!].DiscardReason.ShouldBe("RejectedByCompany");
        _funnel.Opportunities[outcomes[2].PostingId!].Version.ShouldBe(1, "a manual posting already starts in ToApply");
    }

    [Fact]
    public async Task Running_it_twice_changes_nothing_the_second_time()
    {
        ImportedPosting[] postings = [Posting("1", "Applied", notes: "Sent CV"), Posting("2", "Discarded", "NoResponse")];
        await ImportAsync(dryRun: false, postings);
        var writes = _funnel.Writes.Count;

        var again = await ImportAsync(dryRun: false, postings);

        _funnel.Writes.Count.ShouldBe(writes);
        again.ShouldAllBe(o => o.Done.Count == 0);
    }

    [Fact]
    public async Task A_dry_run_reports_what_would_change_and_changes_nothing()
    {
        _funnel.Seed(ImportPlan.PostingIdOf(Posting("1"))!, "New");

        var outcomes = await ImportAsync(dryRun: true, Posting("1", "Offer", notes: "Verbal offer"), Posting("2", "Applied"));

        _funnel.Writes.ShouldBeEmpty();
        outcomes[0].Done.ShouldBe(["would change New to Offer", "would set the notes"]);
        outcomes[1].Done.ShouldBe(["would register the posting", "would change New to Applied"]);
    }

    [Fact]
    public async Task What_the_owner_changed_since_is_kept()
    {
        _funnel.Seed(ImportPlan.PostingIdOf(Posting("1"))!, "Offer", notes: "Mine");
        _funnel.Seed(ImportPlan.PostingIdOf(Posting("2"))!, "Discarded", "NotInterested");

        var outcomes = await ImportAsync(dryRun: false, Posting("1", "Applied", notes: "Prototype's"), Posting("2", "Interview"));

        _funnel.Writes.ShouldBeEmpty();
        outcomes[0].Done.ShouldBe(["kept: already Offer, past the file's Applied", "kept: has other notes, which are kept"]);
        outcomes[1].Done.ShouldBe(["kept: discarded since, as NotInterested; the file says Interview"]);
    }

    [Fact]
    public async Task A_posting_that_cannot_be_imported_is_skipped_and_the_rest_imported()
    {
        var outcomes = await ImportAsync(
            dryRun: false,
            Posting("1", "Discarded"),
            Posting("2", "Hired"),
            Posting("3", "Applied", "NoResponse"),
            Posting("4", "Discarded", "Bored"),
            Posting("5", "Applied"),
            Posting("5", "Interview"));

        outcomes.Select(o => o.Problem).ShouldBe([
            "a discard reason goes with Discarded, and only with it",
            "Hired is not a status",
            "a discard reason goes with Discarded, and only with it",
            "Bored is not a discard reason",
            null,
            "an earlier posting of the file has the same link, once normalized",
        ]);
        _funnel.Opportunities.Values.Single().Status.ShouldBe("Applied");
    }

    [Fact]
    public async Task A_refused_token_stops_the_import_and_says_why()
    {
        _funnel.Refusing = System.Net.HttpStatusCode.Unauthorized;

        var failure = await Should.ThrowAsync<InvalidOperationException>(() => ImportAsync(dryRun: false, Posting("1")));

        failure.Message.ShouldBe("Funnel refused the list of opportunities: 401. Is the token the owner's, and current?");
    }

    [Fact]
    public async Task A_posting_whose_opportunity_never_comes_stops_the_import_and_says_to_run_it_again()
    {
        _funnel.Consuming = false;

        var failure = await Should.ThrowAsync<TimeoutException>(() => ImportAsync(dryRun: false, Posting("1", "Applied")));

        failure.Message.ShouldContain("Running the import again resumes it");
        _funnel.Writes.ShouldBe([$"register {ImportPlan.PostingIdOf(Posting("1"))}"]);
    }

    [Fact]
    public async Task A_change_made_meanwhile_stops_the_import_with_funnels_answer()
    {
        var opportunity = _funnel.Seed(ImportPlan.PostingIdOf(Posting("1"))!, "New");
        opportunity.Version = 7;
        using var http = new HttpClient(_funnel, disposeHandler: false) { BaseAddress = new Uri("https://api.example.com") };
        var stale = new OpportunityState(opportunity.Id, "New", null, Version: 6, Notes: "");

        var failure = await Should.ThrowAsync<InvalidOperationException>(
            () => new JobFunnelApi(http).ChangeStatusAsync(stale, "Applied", null, TestContext.Current.CancellationToken));

        failure.Message.ShouldBe("Funnel refused the change to Applied: 409 changed meanwhile");
    }
}
