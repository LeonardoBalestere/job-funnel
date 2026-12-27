using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using JobFunnel.Funnel.Application.Opportunities;
using JobFunnel.Funnel.Application.Tenancy;
using JobFunnel.Funnel.Domain.Opportunities;
using JobFunnel.Funnel.Domain.Tenancy;
using JobFunnel.Funnel.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Testcontainers.MsSql;

[assembly: AssemblyFixture(typeof(JobFunnel.Funnel.ServiceTests.FunnelService))]

namespace JobFunnel.Funnel.ServiceTests;

/// <summary>
/// The Funnel service as an outside observer sees it: its HTTP API, over a real SQL Server
/// migrated and seeded the way the deployment does it. One instance serves every test; tests
/// that need data of their own write it under a tenant of their own.
/// </summary>
public sealed class FunnelService : IAsyncLifetime
{
    // The image the cluster runs (deploy/environments/single-node/sql-server.yaml).
    private const string SqlServerImage = "mcr.microsoft.com/mssql/server:2025-CU11-ubuntu-24.04";

    private readonly MsSqlContainer _sqlServer = new MsSqlBuilder(SqlServerImage)
        .WithEnvironment("MSSQL_PID", "Express")
        .Build();

    /// <summary>
    /// The origin of the personal site the web app lives in (ADR 0011).
    /// </summary>
    public const string PersonalSite = "https://site.example";

    private WebApplicationFactory<Program>? _factory;

    public WebApplicationFactory<Program> Factory => _factory ?? throw new InvalidOperationException("The service has not started.");

    public string ConnectionString { get; private set; } = "";

    public async ValueTask InitializeAsync()
    {
        // Every derived factory is a host of its own; without this, each one watches its
        // appsettings files, and the tests' hosts exhaust the runner's inotify instances.
        Environment.SetEnvironmentVariable("DOTNET_hostBuilder__reloadConfigOnChange", "false");
        await _sqlServer.StartAsync();
        ConnectionString = new SqlConnectionStringBuilder(_sqlServer.GetConnectionString()) { InitialCatalog = "Funnel" }.ConnectionString;

#pragma warning disable CA2000 // Disposed in DisposeAsync.
        _factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder => builder
                // Not Development, so the developer's local settings and sign-in stay out of the tests.
                .UseEnvironment("Testing")
                .UseSetting("ConnectionStrings:Funnel", ConnectionString)
                .UseSetting("Authentication:Authority", IdentityProvider.Issuer)
                .UseSetting("Authentication:ClientId", IdentityProvider.ClientId)
                .UseSetting("Tenancy:OwnerSubject", IdentityProvider.OwnerSubject.ToString())
                .UseSetting("Cors:AllowedOrigin", PersonalSite)
                // High enough that the tests sharing this instance never reach it.
                .UseSetting("RateLimiting:Demonstration:PermitLimit", "100000")
                .ConfigureTestServices(services => services.PostConfigure<JwtBearerOptions>(
                    JwtBearerDefaults.AuthenticationScheme,
                    // The pool's published keys are replaced by the test identity provider's, so
                    // nothing is fetched; every other validation stays as configured.
                    options =>
                    {
                        var configuration = new OpenIdConnectConfiguration { Issuer = IdentityProvider.Issuer };
                        configuration.SigningKeys.Add(IdentityProvider.SigningKey);
                        options.Configuration = configuration;
                        options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(configuration);
                    })));
#pragma warning restore CA2000

        await using var scope = Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<FunnelDatabase>().MigrateAsync(CancellationToken.None);
    }

    /// <summary>
    /// The service as it is when every request resolves to <paramref name="tenant"/>.
    /// </summary>
    public WebApplicationFactory<Program> ForTenant(TenantId tenant) =>
        Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddScoped<ITenantContext>(_ => new FixedTenantContext(tenant))));

    /// <summary>
    /// A client signed in as the owner, with <paramref name="tenant"/> as the owner's tenant, so a
    /// test can write through the API without sharing the owner's data with other tests.
    /// </summary>
    public HttpClient SignedInAs(TenantId tenant) => SignedInAs(tenant, Factory);

    /// <summary>
    /// As <see cref="SignedInAs(TenantId)"/>, through a factory derived from <see cref="Factory"/>.
    /// </summary>
    public static HttpClient SignedInAs(TenantId tenant, WebApplicationFactory<Program> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
#pragma warning disable CA2000 // A derived factory is disposed with the one it derives from.
        var client = factory
            .WithWebHostBuilder(builder => builder.UseSetting("Tenancy:OwnerSubject", tenant.ToString()))
            .CreateClient();
#pragma warning restore CA2000
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", IdentityProvider.AccessToken(subject: tenant.Value));
        return client;
    }

    /// <summary>
    /// Stores opportunities for a tenant, as the commands that create them will.
    /// </summary>
    public async Task ArrangeAsync(TenantId tenant, params Opportunity[] opportunities)
    {
        await using var scope = ForTenant(tenant).Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FunnelDbContext>();
        db.Opportunities.AddRange(opportunities);
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Puts <paramref name="posting"/>, one added by hand by default, into the funnel of the tenant
    /// <paramref name="client"/> is signed in for, as consuming its <c>PostingCataloged</c> does,
    /// under <paramref name="postingId"/> or an id of its own; returns the new Opportunity's id.
    /// </summary>
    public async Task<string> RegisterAsync(HttpClient client, JsonObject? posting = null, string? postingId = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        var tenant = new TenantId(Guid.Parse(new JsonWebToken(client.DefaultRequestHeaders.Authorization!.Parameter).Subject));
        posting ??= Postings.Manual();
        var snapshot = new PostingSnapshot
        {
            Title = (string)posting["title"]!,
            Company = (string)posting["company"]!,
            Url = new Uri((string)posting["url"]!),
            Location = (string?)posting["location"] ?? "",
            WorkMode = Enum.Parse<WorkMode>((string)posting["workMode"]!),
            Level = (string?)posting["level"] ?? "",
            International = (bool?)posting["international"] ?? false,
            SalaryText = (string?)posting["salaryText"] ?? "",
            Channel = (string?)posting["channel"] ?? "",
            Origin = Enum.Parse<Origin>((string)posting["origin"]!),
            FitScore = (int?)posting["fitScore"],
            FitReason = (string?)posting["fitReason"],
            PublishedAt = posting["publishedAt"] is { } published ? DateOnly.Parse((string)published!, System.Globalization.CultureInfo.InvariantCulture) : null,
            PostingVersion = 1,
            Terms = posting["terms"]?.AsArray().Select(t => (string)t!).ToList() ?? [],
        };
        await using var scope = ForTenant(tenant).Services.CreateAsyncScope();
        var registration = await scope.ServiceProvider.GetRequiredService<RegisterPostingHandler>()
            .HandleAsync(new RegisterPosting(postingId ?? Opportunities.NewPostingId(), snapshot), CancellationToken.None);
        registration.AlreadyRegistered.ShouldBeFalse();
        return registration.OpportunityId.ToString();
    }

    /// <summary>
    /// Makes the opportunities look as they were stored before StatusEnteredAt was kept.
    /// </summary>
    public async Task ForgetStatusEnteredAtAsync(TenantId tenant, params Opportunity[] opportunities)
    {
        await using var scope = ForTenant(tenant).Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FunnelDbContext>();
        foreach (var opportunity in opportunities)
        {
            await db.Database.ExecuteSqlAsync($"UPDATE funnel.Opportunities SET StatusEnteredAt = NULL WHERE Id = {opportunity.Id}");
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        await _sqlServer.DisposeAsync();
    }
}
