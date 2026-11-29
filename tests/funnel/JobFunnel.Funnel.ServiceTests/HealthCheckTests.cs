using System.Net;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace JobFunnel.Funnel.ServiceTests;

public class HealthCheckTests(FunnelService service)
{
    [Theory]
    [InlineData("/health")]
    [InlineData("/health/live")]
    [InlineData("/health/ready")]
    public async Task Health_endpoint_reports_healthy(string path)
    {
        using var client = service.Factory.CreateClient();

        using var response = await client.GetAsync(new Uri(path, UriKind.Relative), TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldBe("Healthy");
    }

    [Fact]
    public async Task The_service_is_not_ready_while_SQL_Server_does_not_answer()
    {
        // A server that does not exist: nothing listens on this port.
        using var client = service.Factory
            .WithWebHostBuilder(builder => builder.UseSetting("ConnectionStrings:Funnel", "Server=127.0.0.1,1;Database=Funnel;Connect Timeout=1"))
            .CreateClient();

        using var ready = await client.GetAsync(new Uri("/health/ready", UriKind.Relative), TestContext.Current.CancellationToken);
        using var live = await client.GetAsync(new Uri("/health/live", UriKind.Relative), TestContext.Current.CancellationToken);

        ready.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        live.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("/health", HttpStatusCode.ServiceUnavailable)]
    [InlineData("/health/ready", HttpStatusCode.ServiceUnavailable)]
    [InlineData("/health/live", HttpStatusCode.OK)]
    public async Task A_failing_dependency_makes_the_service_unhealthy_but_not_dead(string path, HttpStatusCode expected)
    {
        using var client = service.Factory
            .WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services
                .AddHealthChecks()
                .AddCheck("dependency", () => HealthCheckResult.Unhealthy(), tags: ["ready"])))
            .CreateClient();

        using var response = await client.GetAsync(new Uri(path, UriKind.Relative), TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(expected);
    }
}
