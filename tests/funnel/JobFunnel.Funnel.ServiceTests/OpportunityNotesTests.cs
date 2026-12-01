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

    internal static async Task<string> RegisterAsync(HttpClient client)
    {
        using var response = await client.PostAsJsonAsync(Postings.Register, Postings.Manual(), Cancellation);
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (string)(await response.Content.ReadFromJsonAsync<JsonObject>(Cancellation))!["id"]!;
    }

    internal static Task<HttpResponseMessage> ReplaceAsync(HttpClient client, string opportunityId, string? notes) =>
        client.PutAsJsonAsync(Postings.NotesOf(opportunityId), new JsonObject { ["notes"] = notes }, Cancellation);

    internal static async Task<string?> ReadAsync(HttpClient client, string opportunityId) =>
        (string?)(await client.GetFromJsonAsync<JsonObject>(Postings.NotesOf(opportunityId), Cancellation))!["notes"];

    [Fact]
    public async Task A_new_opportunity_has_no_notes()
    {
        using var client = service.SignedInAs(Opportunities.NewTenant());
        var opportunity = await RegisterAsync(client);

        var notes = await ReadAsync(client, opportunity);

        notes.ShouldBe("");
    }

    [Fact]
    public async Task The_owner_replaces_an_opportunitys_notes_and_reads_the_latest_back()
    {
        using var client = service.SignedInAs(Opportunities.NewTenant());
        var opportunity = await RegisterAsync(client);
        using var first = await ReplaceAsync(client, opportunity, "Recruiter: Ana. Salary agreed at EUR 80k.");

        using var second = await ReplaceAsync(client, opportunity, "Second round on Friday with the CTO.");

        first.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        second.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await ReadAsync(client, opportunity)).ShouldBe("Second round on Friday with the CTO.");
    }

    [Fact]
    public async Task Editing_notes_leaves_the_opportunity_where_it_stands_in_the_funnel()
    {
        using var client = service.SignedInAs(Opportunities.NewTenant());
        var opportunity = await RegisterAsync(client);

        using var response = await ReplaceAsync(client, opportunity, "Recruiter: Ana.");

        var item = (await client.GetFromJsonAsync<JsonObject>("/v1/opportunities", Cancellation))!["items"]!.AsArray().ShouldHaveSingleItem()!;
        ((string?)item["status"]).ShouldBe("ToApply");
        item["appliedAt"].ShouldBeNull();
    }

    [Fact]
    public async Task The_notes_of_an_opportunity_the_tenant_does_not_have_are_not_found()
    {
        using var client = service.SignedInAs(Opportunities.NewTenant());
        var unknown = Guid.NewGuid().ToString();

        using var read = await client.GetAsync(Postings.NotesOf(unknown), Cancellation);
        using var replace = await ReplaceAsync(client, unknown, "Recruiter: Ana.");

        read.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        replace.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_visitor_reads_the_demonstrations_notes_but_cannot_edit_them()
    {
        using var client = service.Factory.CreateClient();
        var list = await client.GetFromJsonAsync<JsonObject>("/v1/opportunities", Cancellation);
        var opportunity = (string)list!["items"]!.AsArray()[0]!["id"]!;
        var before = await ReadAsync(client, opportunity);

        using var response = await ReplaceAsync(client, opportunity, "Vandalized");

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await ReadAsync(client, opportunity)).ShouldBe(before);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"notes\": null}")]
    public async Task Notes_are_required_to_replace_them(string body)
    {
        using var client = service.SignedInAs(Opportunities.NewTenant());
        var opportunity = await RegisterAsync(client);
        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");

        using var response = await client.PutAsync(Postings.NotesOf(opportunity), content, Cancellation);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
    }

    [Fact]
    public async Task Notes_longer_than_20000_characters_are_rejected_and_the_old_ones_kept()
    {
        using var client = service.SignedInAs(Opportunities.NewTenant());
        var opportunity = await RegisterAsync(client);
        using var kept = await ReplaceAsync(client, opportunity, "Recruiter: Ana.");

        using var response = await ReplaceAsync(client, opportunity, new string('a', 20_001));

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ReadAsync(client, opportunity)).ShouldBe("Recruiter: Ana.");
    }
}
