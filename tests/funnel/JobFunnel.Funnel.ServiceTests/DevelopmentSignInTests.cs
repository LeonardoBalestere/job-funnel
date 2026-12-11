using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;

namespace JobFunnel.Funnel.ServiceTests;

/// <summary>
/// On a developer's machine, with no Cognito pool configured, the API issues and trusts its own
/// owner tokens; anywhere else it offers none.
/// </summary>
public class DevelopmentSignInTests(FunnelService service)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Without_a_pool_the_development_environment_issues_a_token_the_api_accepts_as_the_owner()
    {
        var owner = Guid.NewGuid();
#pragma warning disable CA2000 // A derived factory is disposed with the one it derives from.
        using var client = service.Factory
            .WithWebHostBuilder(builder => builder
                .UseEnvironment("Development")
                .UseSetting("ConnectionStrings:Funnel", service.ConnectionString)
                .UseSetting("Authentication:Authority", "")
                .UseSetting("Authentication:ClientId", "funnel-local")
                .UseSetting("Authentication:Development:SigningKey", "a-development-key-of-at-least-32-bytes")
                .UseSetting("Tenancy:OwnerSubject", owner.ToString()))
            .CreateClient();
#pragma warning restore CA2000

        using var issued = await client.PostAsync(new Uri("/dev/token", UriKind.Relative), null, Cancellation);
        issued.StatusCode.ShouldBe(HttpStatusCode.OK);
        var token = (await issued.Content.ReadFromJsonAsync<JsonObject>(Cancellation))!["access_token"]!.GetValue<string>();

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var list = await client.GetFromJsonAsync<JsonObject>("/v1/opportunities", Cancellation);

        // The owner's tenant, new and empty: the demonstration's opportunities are not listed.
        list!["items"]!.AsArray().ShouldBeEmpty();
    }

    [Fact]
    public async Task Outside_the_development_environment_no_token_is_issued()
    {
        using var client = service.Factory.CreateClient();

        using var response = await client.PostAsync(new Uri("/dev/token", UriKind.Relative), null, Cancellation);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }
}
