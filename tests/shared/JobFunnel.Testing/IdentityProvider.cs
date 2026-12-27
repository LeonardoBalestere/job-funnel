using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace JobFunnel.Testing;

/// <summary>
/// Stands in for the Cognito user pool: issues access tokens shaped like Cognito's, signed with a
/// key the service is configured to trust instead of the pool's published keys.
/// </summary>
public static class IdentityProvider
{
    public const string Issuer = "https://cognito-idp.us-east-1.amazonaws.com/us-east-1_TestPool";
    public const string ClientId = "web-app-test-client";

    // The owner's Cognito subject; the owner's tenant has the same id.
    public static readonly Guid OwnerSubject = Guid.Parse("0f1e2d3c-4b5a-4968-8776-a5b4c3d2e1f0");

    private static readonly RSA Key = RSA.Create(2048);

    public static SecurityKey SigningKey { get; } = new RsaSecurityKey(Key) { KeyId = "test-key" };

    /// <summary>
    /// An access token for <paramref name="subject"/>, the owner by default. Each argument
    /// replaces one property of a valid token, so a test can break exactly one.
    /// </summary>
    public static string AccessToken(
        Guid? subject = null,
        string issuer = Issuer,
        string clientId = ClientId,
        string tokenUse = "access",
        DateTime? expires = null,
        SecurityKey? signingKey = null,
        string scope = "openid email")
    {
        var now = DateTime.UtcNow;
        var expiry = expires ?? now.AddMinutes(30);
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = issuer,
            // Cognito's access tokens carry the app client in client_id, not in aud.
            Subject = new ClaimsIdentity(
            [
                new Claim("sub", (subject ?? OwnerSubject).ToString()),
                new Claim("client_id", clientId),
                new Claim("token_use", tokenUse),
                new Claim("scope", scope),
            ]),
            NotBefore = expiry < now ? expiry.AddMinutes(-60) : now.AddMinutes(-1),
            IssuedAt = expiry < now ? expiry.AddMinutes(-60) : now.AddMinutes(-1),
            Expires = expiry,
            SigningCredentials = new SigningCredentials(signingKey ?? SigningKey, SecurityAlgorithms.RsaSha256),
        };
        return new JsonWebTokenHandler().CreateToken(descriptor);
    }

    public static SecurityKey UntrustedKey() => new RsaSecurityKey(RSA.Create(2048)) { KeyId = "test-key" };
}
