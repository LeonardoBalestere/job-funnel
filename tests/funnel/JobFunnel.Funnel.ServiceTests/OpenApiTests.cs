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
    public async Task The_contract_marks_the_posting_registration_as_provisional()
    {
        using var client = service.Factory.CreateClient();

        var document = await client.GetFromJsonAsync<JsonObject>("/openapi/v1.json", TestContext.Current.CancellationToken);

        var register = document!["paths"]!["/v1/opportunities"]!["post"]!;
        ((bool?)register["x-provisional"]).ShouldBe(true);
        ((string?)register["summary"]).ShouldStartWith("Provisional:");
        register["requestBody"]!["content"]!["application/json"].ShouldNotBeNull();
    }

    [Fact]
    public async Task The_contract_describes_how_the_posting_id_is_derived_from_the_link()
    {
        using var client = service.Factory.CreateClient();

        var document = await client.GetFromJsonAsync<JsonObject>("/openapi/v1.json", TestContext.Current.CancellationToken);

        var register = document!["paths"]!["/v1/opportunities"]!["post"]!;
        var description = register["description"]!.GetValue<string>();
        description.ShouldContain("SHA-1");
        description.ShouldContain("docs/domain-model.md#link-normalization");
        var schemas = document["components"]!["schemas"]!;
        schemas["RegisterPostingRequest"]!["properties"]!.AsObject().ShouldNotContainKey("postingId");
        schemas["RegisteredOpportunity"]!["properties"]!.AsObject().ShouldContainKey("postingId");
    }
}
