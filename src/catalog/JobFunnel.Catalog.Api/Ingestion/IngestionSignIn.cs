using System.Security.Claims;
using JobFunnel.Hosting;
using Microsoft.AspNetCore.Authentication;
using ModelContextProtocol.AspNetCore.Authentication;
using ModelContextProtocol.Authentication;

namespace JobFunnel.Catalog.Api.Ingestion;

/// <summary>
/// The search agent calls the MCP server with an access token the user pool issues to its own app
/// client, the connector, once the owner has signed it in (ADR 0004, ADR 0009). Only that client's
/// tokens are accepted, only with the ingestion scope, and only the owner's: the web app's tokens
/// and every other client's are refused. A request without a valid token is answered 401 with the
/// protected resource metadata (RFC 9728), which names the pool as the authorization server.
/// </summary>
internal static class IngestionSignIn
{
    public const string Section = "Ingestion";
    public const string Scheme = "Ingestion";
    public const string Policy = "Ingestion";
    public const string DefaultScope = "job-funnel/ingest";

    public static AuthenticationBuilder AddIngestionSignIn(
        this AuthenticationBuilder authentication,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        var authority = configuration[$"{OwnerSignIn.Section}:Authority"];
        var clientId = configuration[$"{Section}:ClientId"];
        var scope = Scope(configuration);
        var resource = configuration[$"{Section}:ResourceUrl"];

        authentication.AddCognitoAccessToken(
            Scheme,
            authority,
            environment,
            localIssuer: null,
            principal => string.IsNullOrWhiteSpace(clientId) || principal.FindFirst("client_id")?.Value != clientId
                ? "The token was not issued to the search agent's connector."
                : null,
            options => options.ForwardChallenge = McpAuthenticationDefaults.AuthenticationScheme);

        authentication.AddMcp(options =>
        {
            options.ResourceMetadata = new ProtectedResourceMetadata
            {
                Resource = string.IsNullOrWhiteSpace(resource) ? null : resource,
                AuthorizationServers = string.IsNullOrWhiteSpace(authority) ? [] : [authority],
                ScopesSupported = [scope],
                ResourceName = "Job Funnel: Catalog",
            };
        });

        // The owner's subject is the owner's tenant (TenantResolution).
        var owner = configuration[TenantResolutionMiddleware.OwnerSubjectKey];
        authentication.Services.AddAuthorizationBuilder().AddPolicy(Policy, policy => policy
            .AddAuthenticationSchemes(Scheme)
            .RequireAuthenticatedUser()
            .RequireAssertion(context => HasScope(context.User, scope) && IsOwner(context.User, owner)));
        return authentication;
    }

    public static string Scope(IConfiguration configuration) =>
        configuration[$"{Section}:Scope"] is { Length: > 0 } configured ? configured : DefaultScope;

    private static bool HasScope(ClaimsPrincipal user, string scope) =>
        user.FindFirst("scope")?.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(scope, StringComparer.Ordinal) == true;

    private static bool IsOwner(ClaimsPrincipal user, string? owner) =>
        Guid.TryParse(owner, out var ownerSubject)
        && Guid.TryParse(user.FindFirst("sub")?.Value, out var subject)
        && subject == ownerSubject;
}
