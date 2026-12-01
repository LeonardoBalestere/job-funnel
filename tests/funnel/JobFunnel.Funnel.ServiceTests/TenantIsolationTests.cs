using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace JobFunnel.Funnel.ServiceTests;

public class TenantIsolationTests(FunnelService service)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_anonymous_visitor_never_sees_another_tenants_opportunities()
    {
        var owner = Opportunities.NewTenant();
        var opportunity = Opportunities.Register(owner, Opportunities.Snapshot("Private posting of another tenant"));
        await service.ArrangeAsync(owner, opportunity);
        using var client = service.Factory.CreateClient();

        var list = await client.GetFromJsonAsync<JsonObject>("/v1/opportunities", Cancellation);

        list!["items"]!.AsArray().ShouldNotContain(item => (string?)item!["postingId"] == opportunity.PostingId);
        list["items"]!.AsArray().ShouldNotContain(item => (string?)item!["title"] == "Private posting of another tenant");
    }

    [Fact]
    public async Task A_tenant_sees_only_its_own_opportunities_and_counts()
    {
        var tenant = Opportunities.NewTenant();
        var own = Opportunities.Register(tenant);
        await service.ArrangeAsync(tenant, own);
        var other = Opportunities.NewTenant();
        await service.ArrangeAsync(other, Opportunities.Register(other));
        using var client = service.ForTenant(tenant).CreateClient();

        var list = await client.GetFromJsonAsync<JsonObject>("/v1/opportunities", Cancellation);

        list!["items"]!.AsArray().Select(item => (string?)item!["postingId"]).ShouldBe([own.PostingId]);
        ((int?)list["countsByStatus"]!["new"]).ShouldBe(1);
        list["countsByStatus"]!.AsObject().Where(c => c.Key != "new").ShouldAllBe(c => c.Value!.GetValue<int>() == 0);
    }

    [Fact]
    public async Task A_posting_another_tenant_registered_still_enters_this_tenants_funnel()
    {
        var postingId = Opportunities.NewPostingId();
        using var other = service.SignedInAs(Opportunities.NewTenant());
        using var registeredByOther = await other.PostAsJsonAsync(Postings.Register, Postings.Manual(postingId), Cancellation);
        using var client = service.SignedInAs(Opportunities.NewTenant());

        using var response = await client.PostAsJsonAsync(Postings.Register, Postings.Manual(postingId), Cancellation);

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var list = await client.GetFromJsonAsync<JsonObject>("/v1/opportunities", Cancellation);
        list!["items"]!.AsArray().Select(item => (string?)item!["postingId"]).ShouldBe([postingId]);
        (await response.Content.ReadFromJsonAsync<JsonObject>(Cancellation))!["id"]!.GetValue<string>()
            .ShouldNotBe((await registeredByOther.Content.ReadFromJsonAsync<JsonObject>(Cancellation))!["id"]!.GetValue<string>());
    }

    [Fact]
    public async Task An_anonymous_visitor_never_reads_another_tenants_notes()
    {
        using var owner = service.SignedInAs(Opportunities.NewTenant());
        var opportunity = await OpportunityNotesTests.RegisterAsync(owner);
        using var written = await OpportunityNotesTests.ReplaceAsync(owner, opportunity, "Private: salary agreed at EUR 80k.");
        using var anonymous = service.Factory.CreateClient();

        using var response = await anonymous.GetAsync(Postings.NotesOf(opportunity), Cancellation);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await response.Content.ReadAsStringAsync(Cancellation)).ShouldNotContain("EUR 80k");
    }

    [Fact]
    public async Task A_tenant_can_neither_read_nor_replace_another_tenants_notes()
    {
        using var owner = service.SignedInAs(Opportunities.NewTenant());
        var opportunity = await OpportunityNotesTests.RegisterAsync(owner);
        using var written = await OpportunityNotesTests.ReplaceAsync(owner, opportunity, "Private: salary agreed at EUR 80k.");
        using var other = service.SignedInAs(Opportunities.NewTenant());

        using var read = await other.GetAsync(Postings.NotesOf(opportunity), Cancellation);
        using var replace = await OpportunityNotesTests.ReplaceAsync(other, opportunity, "Overwritten by another tenant");

        read.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        replace.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await OpportunityNotesTests.ReadAsync(owner, opportunity)).ShouldBe("Private: salary agreed at EUR 80k.");
    }

    [Fact]
    public async Task A_session_cannot_write_rows_for_another_tenant()
    {
        var tenant = Opportunities.NewTenant();

        var write = () => service.ArrangeAsync(tenant, Opportunities.Register(Opportunities.NewTenant()));

        var refused = await Should.ThrowAsync<DbUpdateException>(write);
        refused.InnerException.ShouldBeOfType<SqlException>().Message.ShouldContain("block predicate");
    }

    // Row-level security, not the queries, keeps tenants apart; a table outside the policy would
    // be readable by every tenant.
    [Fact]
    public async Task Every_table_carries_the_tenant_and_is_confined_by_row_level_security()
    {
        await using var connection = new SqlConnection(service.ConnectionString);
        await connection.OpenAsync(Cancellation);
        await using var command = new SqlCommand(
            """
            SELECT s.name + '.' + t.name,
                   CASE WHEN EXISTS (SELECT 1 FROM sys.columns c WHERE c.object_id = t.object_id AND c.name = 'TenantId') THEN 1 ELSE 0 END,
                   (SELECT COUNT(*) FROM sys.security_predicates p
                      JOIN sys.security_policies sp ON sp.object_id = p.object_id
                     WHERE p.target_object_id = t.object_id AND sp.is_enabled = 1)
              FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id
             WHERE t.name <> '__EFMigrationsHistory'
            """,
            connection);
        await using var reader = await command.ExecuteReaderAsync(Cancellation);

        var tables = new List<(string Name, bool HasTenant, int Predicates)>();
        while (await reader.ReadAsync(Cancellation))
        {
            tables.Add((reader.GetString(0), reader.GetInt32(1) == 1, reader.GetInt32(2)));
        }

        tables.Select(t => t.Name).ShouldBe(["funnel.Opportunities", "funnel.Transitions"], ignoreOrder: true);
        tables.ShouldAllBe(t => t.HasTenant && t.Predicates == 3);
    }

    [Fact]
    public async Task A_session_bound_to_no_tenant_reads_nothing()
    {
        await using var connection = new SqlConnection(service.ConnectionString);
        await connection.OpenAsync(Cancellation);
        await using var command = new SqlCommand("SELECT COUNT(*) FROM funnel.Opportunities", connection);

        var count = (int)(await command.ExecuteScalarAsync(Cancellation))!;

        count.ShouldBe(0);
    }
}
