using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace JobFunnel.Funnel.ServiceTests;

/// <summary>
/// The owner keeps notes on each opportunity: contacts, agreed salary, next steps.
/// </summary>
public class OpportunityNotesTests(FunnelService service)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_new_opportunity_has_no_notes()
    {
        using var client = service.SignedInAs(Opportunities.NewTenant());
        var opportunity = await FunnelApi.RegisterAsync(client);

        var notes = await FunnelApi.ReadNotesAsync(client, opportunity);

        notes.ShouldBe("");
    }

    [Fact]
    public async Task The_owner_replaces_an_opportunitys_notes_and_reads_the_latest_back()
    {
        using var client = service.SignedInAs(Opportunities.NewTenant());
        var opportunity = await FunnelApi.RegisterAsync(client);
        using var first = await FunnelApi.ReplaceNotesAsync(client, opportunity, "Recruiter: Ana. Salary agreed at EUR 80k.");

        using var second = await FunnelApi.ReplaceNotesAsync(client, opportunity, "Second round on Friday with the CTO.");

        first.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        second.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await FunnelApi.ReadNotesAsync(client, opportunity)).ShouldBe("Second round on Friday with the CTO.");
    }

    [Fact]
    public async Task Editing_notes_leaves_the_opportunity_where_it_stands_in_the_funnel()
    {
        using var client = service.SignedInAs(Opportunities.NewTenant());
        var opportunity = await FunnelApi.RegisterAsync(client);

        using var response = await FunnelApi.ReplaceNotesAsync(client, opportunity, "Recruiter: Ana.");

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var item = (await FunnelApi.ListAsync(client)).ShouldHaveSingleItem()!;
        ((string?)item["status"]).ShouldBe("ToApply");
        item["appliedAt"].ShouldBeNull();
    }

    [Fact]
    public async Task The_notes_of_an_opportunity_the_tenant_does_not_have_are_not_found()
    {
        using var client = service.SignedInAs(Opportunities.NewTenant());
        var unknown = Guid.NewGuid().ToString();

        using var read = await client.GetAsync(FunnelApi.NotesOf(unknown), Cancellation);
        using var replace = await FunnelApi.ReplaceNotesAsync(client, unknown, "Recruiter: Ana.");

        read.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        replace.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_visitor_reads_the_demonstrations_notes_but_cannot_edit_them()
    {
        using var client = service.Factory.CreateClient();
        var list = await client.GetFromJsonAsync<JsonObject>("/v1/opportunities", Cancellation);
        var opportunity = (string)list!["items"]!.AsArray()[0]!["id"]!;
        var before = await FunnelApi.ReadNotesAsync(client, opportunity);

        using var response = await FunnelApi.ReplaceNotesAsync(client, opportunity, "Vandalized");

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await FunnelApi.ReadNotesAsync(client, opportunity)).ShouldBe(before);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"notes\": null}")]
    public async Task Notes_are_required_to_replace_them(string body)
    {
        using var client = service.SignedInAs(Opportunities.NewTenant());
        var opportunity = await FunnelApi.RegisterAsync(client);
        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");

        using var response = await client.PutAsync(FunnelApi.NotesOf(opportunity), content, Cancellation);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
    }

    [Fact]
    public async Task Notes_longer_than_20000_characters_are_rejected_and_the_old_ones_kept()
    {
        using var client = service.SignedInAs(Opportunities.NewTenant());
        var opportunity = await FunnelApi.RegisterAsync(client);
        using var kept = await FunnelApi.ReplaceNotesAsync(client, opportunity, "Recruiter: Ana.");
        kept.StatusCode.ShouldBe(HttpStatusCode.NoContent);

        using var response = await FunnelApi.ReplaceNotesAsync(client, opportunity, new string('a', 20_001));

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await FunnelApi.ReadNotesAsync(client, opportunity)).ShouldBe("Recruiter: Ana.");
    }

    [Fact]
    public async Task Replacing_the_notes_from_several_places_at_once_fails_none_and_keeps_one_of_them()
    {
        using var client = service.SignedInAs(Opportunities.NewTenant());
        var opportunity = await FunnelApi.RegisterAsync(client);
        // Warmed up, so the requests race to the database instead of queueing behind start-up.
        using (await FunnelApi.ReplaceNotesAsync(client, opportunity, "Recruiter: Ana."))
        {
        }

        string[] texts = [.. Enumerable.Range(1, 16).Select(i => $"Draft {i}")];
        var responses = await Task.WhenAll(texts.Select(text => FunnelApi.ReplaceNotesAsync(client, opportunity, text)));

        try
        {
            responses.Select(r => r.StatusCode).ShouldAllBe(status => status == HttpStatusCode.NoContent);
            texts.ShouldContain(await FunnelApi.ReadNotesAsync(client, opportunity));
        }
        finally
        {
            foreach (var response in responses)
            {
                response.Dispose();
            }
        }
    }
}
