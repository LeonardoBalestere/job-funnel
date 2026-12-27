using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;

namespace JobFunnel.Hosting;

/// <summary>
/// The owner signs in through the Cognito user pool and calls an API with the access token the
/// pool issues to the web app's client (ADR 0009). The pool's published keys, its issuer, the
/// token's expiry and the app client it was issued to are all checked.
/// </summary>
public static class OwnerSignIn
{
    public const string Section = "Authentication";

    /// <summary>
    /// The owner's sign-in, as the default scheme. A <paramref name="localIssuer"/> replaces the
    /// pool, for development without one: its key signs the tokens and its name is their issuer.
    /// </summary>
    public static AuthenticationBuilder AddOwnerSignIn(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment,
        (string Name, SecurityKey Key)? localIssuer = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        // The pool's issuer, https://cognito-idp.<region>.amazonaws.com/<pool id>, which also
        // publishes the signing keys. Without it, no token is valid and every request is anonymous.
        var authority = configuration[$"{Section}:Authority"];
        var clientId = configuration[$"{Section}:ClientId"];

        return services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddCognitoAccessToken(JwtBearerDefaults.AuthenticationScheme, authority, environment, localIssuer, principal =>
                string.IsNullOrWhiteSpace(clientId) || principal.FindFirst("client_id")?.Value != clientId
                    ? "The token was issued to another app client."
                    : null);
    }

    /// <summary>
    /// A scheme that accepts the pool's access tokens for which <paramref name="refusal"/>, given
    /// the token's claims, names no reason to refuse it.
    /// </summary>
    public static AuthenticationBuilder AddCognitoAccessToken(
        this AuthenticationBuilder authentication,
        string scheme,
        string? authority,
        IHostEnvironment environment,
        (string Name, SecurityKey Key)? localIssuer,
        Func<ClaimsPrincipal, string?> refusal,
        Action<JwtBearerOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(authentication);
        ArgumentNullException.ThrowIfNull(environment);
        return authentication.AddJwtBearer(scheme, options =>
        {
            options.Authority = localIssuer is not null || string.IsNullOrWhiteSpace(authority) ? null : authority;
            // LocalStack's pool issues tokens under an http address, which only Development accepts.
            options.RequireHttpsMetadata = !environment.IsDevelopment();
            options.MapInboundClaims = false;
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidIssuer = localIssuer?.Name ?? authority,
                ValidateLifetime = true,
                RequireExpirationTime = true,
                ClockSkew = TimeSpan.FromMinutes(1),
                ValidateIssuerSigningKey = true,
                // Development without a pool: the local key replaces the pool's published keys.
                IssuerSigningKey = localIssuer?.Key,
                // A Cognito access token names its app client in client_id and has no aud,
                // so the audience is checked by the refusal.
                ValidateAudience = false,
            };
            options.Events = new JwtBearerEvents
            {
                OnTokenValidated = context =>
                {
                    var principal = context.Principal!;
                    var reason = principal.FindFirst("token_use")?.Value != "access"
                        ? "Only access tokens are accepted."
                        : refusal(principal);
                    if (reason is not null)
                    {
                        context.Fail(reason);
                    }

                    return Task.CompletedTask;
                },
            };
            configure?.Invoke(options);
        });
    }
}
