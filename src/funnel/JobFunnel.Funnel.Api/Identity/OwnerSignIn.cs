using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;

namespace JobFunnel.Funnel.Api.Identity;

/// <summary>
/// The owner signs in through the Cognito user pool and calls the API with the access token the
/// pool issues to the web app's client (ADR 0009). The pool's published keys, its issuer, the
/// token's expiry and the app client it was issued to are all checked.
/// </summary>
internal static class OwnerSignIn
{
    public const string Section = "Authentication";

    public static IServiceCollection AddOwnerSignIn(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        // The pool's issuer, https://cognito-idp.<region>.amazonaws.com/<pool id>, which also
        // publishes the signing keys. Without it, no token is valid and every request is anonymous.
        var authority = configuration[$"{Section}:Authority"];
        var clientId = configuration[$"{Section}:ClientId"];
        var development = DevelopmentSignIn.IsEnabled(configuration, environment);
        var developmentKey = development ? DevelopmentSignIn.SigningKey(configuration) : null;

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                options.Authority = development || string.IsNullOrWhiteSpace(authority) ? null : authority;
                // LocalStack's pool issues tokens under an http address, which only Development accepts.
                options.RequireHttpsMetadata = !environment.IsDevelopment();
                options.MapInboundClaims = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = development ? DevelopmentSignIn.Issuer : authority,
                    ValidateLifetime = true,
                    RequireExpirationTime = true,
                    ClockSkew = TimeSpan.FromMinutes(1),
                    ValidateIssuerSigningKey = true,
                    // Development without a pool: the local key replaces the pool's published keys.
                    IssuerSigningKey = developmentKey,
                    // A Cognito access token names its app client in client_id and has no aud,
                    // so the audience is checked below.
                    ValidateAudience = false,
                };
                options.Events = new JwtBearerEvents
                {
                    OnTokenValidated = context =>
                    {
                        var principal = context.Principal!;
                        if (principal.FindFirst("token_use")?.Value != "access")
                        {
                            context.Fail("Only access tokens are accepted.");
                        }
                        else if (string.IsNullOrWhiteSpace(clientId) || principal.FindFirst("client_id")?.Value != clientId)
                        {
                            context.Fail("The token was issued to another app client.");
                        }

                        return Task.CompletedTask;
                    },
                };
            });

        return services;
    }
}
