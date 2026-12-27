using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json.Serialization;
using JobFunnel.Hosting;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace JobFunnel.Funnel.Api.Identity;

/// <summary>
/// Stands in for the Cognito user pool on a developer's machine, so the owner's operations can be
/// exercised without AWS. It is on only in the Development environment and only when no pool is
/// configured (<c>Authentication:Authority</c> empty): it then trusts tokens signed with
/// a key made at start-up and never stored, and issues them, shaped like Cognito's access
/// tokens, at <c>POST /dev/token</c>. Every other check of <see cref="OwnerSignIn"/> still applies.
/// </summary>
internal static class DevelopmentSignIn
{
    public const string Issuer = "https://localhost/job-funnel-development";
    public const string TokenPath = "/dev/token";
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(8);

    // Made per process, so no key is ever committed; tokens issued before a restart stop working.
    private static readonly SymmetricSecurityKey ProcessKey = new(RandomNumberGenerator.GetBytes(32));

    public static bool IsEnabled(IConfiguration configuration, IHostEnvironment environment) =>
        environment.IsDevelopment() && string.IsNullOrWhiteSpace(configuration[$"{OwnerSignIn.Section}:Authority"]);

    public static SymmetricSecurityKey SigningKey => ProcessKey;

    public static IEndpointRouteBuilder MapDevelopmentSignIn(this IEndpointRouteBuilder endpoints, IConfiguration configuration)
    {
        endpoints.MapPost(TokenPath, () => IssueOwnerToken(configuration))
            .ExcludeFromDescription();
        return endpoints;
    }

    private static IResult IssueOwnerToken(IConfiguration configuration)
    {
        var owner = configuration["Tenancy:OwnerSubject"];
        var clientId = configuration[$"{OwnerSignIn.Section}:ClientId"];
        if (!Guid.TryParse(owner, out _) || string.IsNullOrWhiteSpace(clientId))
        {
            return Results.Problem(
                statusCode: StatusCodes.Status500InternalServerError,
                detail: "Tenancy:OwnerSubject and Authentication:ClientId must be set to issue a development token.");
        }

        var now = DateTime.UtcNow;
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Subject = new ClaimsIdentity(
            [
                new Claim("sub", owner!),
                new Claim("client_id", clientId),
                new Claim("token_use", "access"),
                new Claim("scope", "openid email"),
            ]),
            NotBefore = now,
            IssuedAt = now,
            Expires = now.Add(Lifetime),
            SigningCredentials = new SigningCredentials(SigningKey, SecurityAlgorithms.HmacSha256),
        };

        return Results.Ok(new DevelopmentToken(
            new JsonWebTokenHandler().CreateToken(descriptor),
            "Bearer",
            (int)Lifetime.TotalSeconds));
    }
}

internal sealed record DevelopmentToken(
    [property: JsonPropertyName("access_token")] string AccessToken,
    [property: JsonPropertyName("token_type")] string TokenType,
    [property: JsonPropertyName("expires_in")] int ExpiresIn);
