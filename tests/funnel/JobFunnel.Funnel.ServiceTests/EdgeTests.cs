using System.Net;
using System.Net.Http.Headers;

namespace JobFunnel.Funnel.ServiceTests;

/// <summary>
/// What the API lets through from the outside: which origins a browser may call it from, and how
/// often the demonstration tenant may be asked.
/// </summary>
public class EdgeTests(FunnelService service)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static readonly Uri Opportunities = new("/v1/opportunities", UriKind.Relative);

    private static HttpRequestMessage Preflight(string origin)
    {
        var request = new HttpRequestMessage(HttpMethod.Options, Opportunities);
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Access-Control-Request-Method", "GET");
        request.Headers.Add("Access-Control-Request-Headers", "authorization");
        return request;
    }

    [Fact]
    public async Task The_personal_site_may_call_the_api_from_a_browser_with_a_token()
    {
        using var client = service.Factory.CreateClient();
        using var preflight = Preflight(FunnelService.PersonalSite);

        var response = await client.SendAsync(preflight, Cancellation);

        response.Headers.GetValues("Access-Control-Allow-Origin").ShouldBe([FunnelService.PersonalSite]);
        response.Headers.GetValues("Access-Control-Allow-Headers").Single().ShouldContain("authorization", Case.Insensitive);
    }

    [Fact]
    public async Task No_other_origin_may_call_the_api_from_a_browser()
    {
        using var client = service.Factory.CreateClient();
        using var preflight = Preflight("https://elsewhere.example");

        var response = await client.SendAsync(preflight, Cancellation);

        response.Headers.Contains("Access-Control-Allow-Origin").ShouldBeFalse();
    }

    [Fact]
    public async Task The_demonstration_tenant_is_rate_limited()
    {
        using var factory = service.Factory.WithWebHostBuilder(builder =>
            builder.UseSetting("RateLimiting:Demonstration:PermitLimit", "2"));
        using var client = factory.CreateClient();

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 3; i++)
        {
            statuses.Add((await client.GetAsync(Opportunities, Cancellation)).StatusCode);
        }

        statuses.ShouldBe([HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests]);
    }

    [Fact]
    public async Task The_owner_is_not_held_to_the_demonstrations_rate_limit()
    {
        using var factory = service.Factory.WithWebHostBuilder(builder =>
            builder.UseSetting("RateLimiting:Demonstration:PermitLimit", "2"));
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", IdentityProvider.AccessToken());

        for (var i = 0; i < 3; i++)
        {
            (await client.GetAsync(Opportunities, Cancellation)).StatusCode.ShouldBe(HttpStatusCode.OK);
        }
    }
}
