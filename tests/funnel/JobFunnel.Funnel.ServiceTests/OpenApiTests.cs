using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace JobFunnel.Funnel.ServiceTests;

public class OpenApiTests(FunnelService service)
{
    [Fact]
    public async Task The_v1_contract_describes_the_opportunity_list_with_plain_numbers()
    {
        using var client = service.Factory.CreateClient();

        var document = await client.GetFromJsonAsync<JsonObject>("/openapi/v1.json", TestContext.Current.CancellationToken);

        document!["info"]!["version"]!.GetValue<string>().ShouldBe("v1");
        document["paths"]!.AsObject().ShouldContainKey("/v1/opportunities");
        var fitScore = document["components"]!["schemas"]!["OpportunitySummary"]!["properties"]!["fitScore"]!;
        fitScore["type"]!.AsArray().Select(t => (string?)t).ShouldBe(["null", "integer"], ignoreOrder: true);
    }

    [Fact]
    public async Task The_contract_has_no_posting_registration_since_postings_enter_through_Catalog()
    {
        using var client = service.Factory.CreateClient();

        var document = await client.GetFromJsonAsync<JsonObject>("/openapi/v1.json", TestContext.Current.CancellationToken);

        document!["paths"]!["/v1/opportunities"]!.AsObject().ShouldNotContainKey("post");
        var schemas = document["components"]!["schemas"]!.AsObject();
        schemas.ShouldNotContainKey("RegisterPostingRequest");
        schemas.ShouldNotContainKey("RegisteredOpportunity");
    }

    [Fact]
    public async Task The_contract_describes_how_a_status_change_can_be_refused()
    {
        using var client = service.Factory.CreateClient();

        var document = await client.GetFromJsonAsync<JsonObject>("/openapi/v1.json", TestContext.Current.CancellationToken);

        var change = document!["paths"]!["/v1/opportunities/{id}/transitions"]!["post"]!;
        change["responses"]!.AsObject().Select(r => r.Key).ShouldBe(["200", "400", "404", "409", "422"], ignoreOrder: true);
        var schemas = document["components"]!["schemas"]!;
        schemas["OpportunitySummary"]!["properties"]!.AsObject().ShouldContainKey("version");
        schemas["ChangeStatusRequest"]!["properties"]!.AsObject().Select(p => p.Key).ShouldBe(["status", "discardReason", "version"], ignoreOrder: true);
    }

    [Fact]
    public async Task The_contract_describes_follow_ups_and_the_reminder_settings()
    {
        using var client = service.Factory.CreateClient();

        var document = await client.GetFromJsonAsync<JsonObject>("/openapi/v1.json", TestContext.Current.CancellationToken);

        var followUp = document!["paths"]!["/v1/opportunities/{id}/follow-ups"]!["post"]!;
        followUp["responses"]!.AsObject().Select(r => r.Key).ShouldBe(["200", "404", "422"], ignoreOrder: true);
        var settings = document["paths"]!["/v1/reminder-settings"]!.AsObject();
        settings.Select(o => o.Key).ShouldBe(["get", "put"], ignoreOrder: true);
        var schemas = document["components"]!["schemas"]!;
        var summary = schemas["OpportunitySummary"]!["properties"]!.AsObject();
        foreach (var field in new[] { "followUpDue", "followUpDueAt", "lastFollowUpAt", "statusEnteredAt" })
        {
            summary.ShouldContainKey(field);
        }

        schemas["ReminderSettingsView"]!["properties"]!.AsObject().Select(p => p.Key).ShouldBe(["followUpDays", "noResponseDays"], ignoreOrder: true);
        document["paths"]!["/v1/deadlines"]!["post"]!["responses"]!.AsObject().ShouldContainKey("403");
    }
}
