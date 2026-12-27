using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using JobFunnel.Funnel.Domain.Tenancy;

namespace JobFunnel.Funnel.ServiceTests;

/// <summary>
/// The Reminders function's own token (client credentials, reminders scope) acts for the owner, on
/// the two calls the function makes and on no other (ADR 0012).
/// </summary>
public class ReminderClientTests(FunnelService service)
{
    private const string ClientId = "reminders-test-client";
    private const string Scope = "job-funnel/reminders";

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private HttpClient FunctionOf(TenantId owner, string clientId = ClientId, string scope = Scope)
    {
#pragma warning disable CA2000 // A derived factory is disposed with the one it derives from.
        var client = service.Factory
            .WithWebHostBuilder(builder => builder
                .UseSetting("Tenancy:OwnerSubject", owner.ToString())
                .UseSetting("Reminders:ClientId", ClientId))
            .CreateClient();
#pragma warning restore CA2000
        // A client credentials token has no user: its subject is the client, not the owner.
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", IdentityProvider.AccessToken(subject: Guid.NewGuid(), clientId: clientId, scope: scope));
        return client;
    }

    [Fact]
    public async Task The_function_lists_the_owners_opportunities_and_processes_the_deadlines()
    {
        var owner = Opportunities.NewTenant();
        await service.ArrangeAsync(owner, Opportunities.Register(owner));
        using var function = FunctionOf(owner);

        (await FunnelApi.ListAsync(function)).Count.ShouldBe(1);
        using var deadlines = await function.PostAsync(new Uri("/v1/deadlines", UriKind.Relative), null, Cancellation);
        deadlines.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await deadlines.Content.ReadFromJsonAsync<JsonObject>(Cancellation)).ShouldNotBeNull();
    }

    [Theory]
    [InlineData("GET", "/v1/reminder-settings")]
    [InlineData("PUT", "/v1/reminder-settings")]
    public async Task The_functions_token_does_nothing_else(string method, string path)
    {
        using var function = FunctionOf(Opportunities.NewTenant());
        using var request = new HttpRequestMessage(new HttpMethod(method), new Uri(path, UriKind.Relative))
        {
            Content = method == "GET" ? null : JsonContent.Create(new { followUpDays = 7, noResponseDays = 30 }),
        };

        using var response = await function.SendAsync(request, Cancellation);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("another-client", Scope)]
    [InlineData(ClientId, "openid")]
    public async Task Another_clients_token_or_one_without_the_scope_is_refused(string clientId, string scope)
    {
        using var function = FunctionOf(Opportunities.NewTenant(), clientId, scope);

        using var response = await function.GetAsync(new Uri("/v1/opportunities", UriKind.Relative), Cancellation);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }
}
