using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using JobFunnel.Funnel.Domain.Tenancy;

namespace JobFunnel.Funnel.ServiceTests;

/// <summary>
/// Every request resolves to exactly one tenant: the owner's with the owner's token, the
/// demonstration tenant without a token, and none at all with a token that is not valid.
/// </summary>
public class SignInTests(FunnelService service)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static TenantId OwnerTenant => new(IdentityProvider.OwnerSubject);

    private HttpClient ClientWith(string? token)
    {
        var client = service.Factory.CreateClient();
        if (token is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return client;
    }

    private static async Task<string?[]> PostingIdsAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonObject>("/v1/opportunities", Cancellation))!["items"]!
            .AsArray().Select(item => (string?)item!["postingId"]).ToArray();

    [Fact]
    public async Task The_owners_token_lists_the_owners_opportunities_and_never_the_demonstration()
    {
        var own = Opportunities.Register(OwnerTenant);
        await service.ArrangeAsync(OwnerTenant, own);
        using var client = ClientWith(IdentityProvider.AccessToken());

        var ids = await PostingIdsAsync(client);

        ids.ShouldContain(own.PostingId);
        ids.ShouldNotContain("d3e0a1b2c3d4e5f6"); // A seeded demonstration posting.
    }

    [Fact]
    public async Task An_anonymous_request_never_sees_the_owners_opportunities()
    {
        var own = Opportunities.Register(OwnerTenant, Opportunities.Snapshot("The owner's private posting"));
        await service.ArrangeAsync(OwnerTenant, own);
        using var client = ClientWith(null);

        var ids = await PostingIdsAsync(client);

        ids.ShouldContain("d3e0a1b2c3d4e5f6");
        ids.ShouldNotContain(own.PostingId);
    }

    public static TheoryData<string, string> InvalidTokens => new()
    {
        { "expired", IdentityProvider.AccessToken(expires: DateTime.UtcNow.AddMinutes(-10)) },
        { "another issuer", IdentityProvider.AccessToken(issuer: "https://cognito-idp.us-east-1.amazonaws.com/us-east-1_Other") },
        { "another app client", IdentityProvider.AccessToken(clientId: "another-client") },
        { "an id token", IdentityProvider.AccessToken(tokenUse: "id") },
        { "an untrusted signature", IdentityProvider.AccessToken(signingKey: IdentityProvider.UntrustedKey()) },
        { "not a token", "not-a-token" },
    };

    [Theory]
    [MemberData(nameof(InvalidTokens))]
    public async Task A_token_that_is_not_valid_is_refused_rather_than_treated_as_anonymous(string why, string token)
    {
        using var client = ClientWith(token);

        var response = await client.GetAsync(new Uri("/v1/opportunities", UriKind.Relative), Cancellation);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, why);
    }

    [Fact]
    public async Task A_signed_in_user_who_is_not_the_owner_has_no_tenant()
    {
        using var client = ClientWith(IdentityProvider.AccessToken(subject: Guid.NewGuid()));

        var response = await client.GetAsync(new Uri("/v1/opportunities", UriKind.Relative), Cancellation);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    public async Task The_demonstration_tenant_is_read_only(string method)
    {
        using var client = ClientWith(null);
        using var request = new HttpRequestMessage(new HttpMethod(method), "/v1/opportunities");

        var response = await client.SendAsync(request, Cancellation);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task The_owner_is_not_held_to_the_demonstrations_read_only_rule()
    {
        using var client = ClientWith(IdentityProvider.AccessToken());
        var posting = Postings.Manual();

        using var response = await client.PostAsJsonAsync(FunnelApi.OpportunitiesUri, posting, Cancellation);

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var registered = await response.Content.ReadFromJsonAsync<JsonObject>(Cancellation);
        (await PostingIdsAsync(client)).ShouldContain((string?)registered!["postingId"]);
    }
}
