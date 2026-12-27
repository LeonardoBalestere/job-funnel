using System.Security.Claims;
using JobFunnel.Funnel.Api.Tenancy;
using JobFunnel.Funnel.Application.Tenancy;
using JobFunnel.Funnel.Domain.Tenancy;
using JobFunnel.Hosting;
using Microsoft.AspNetCore.Authentication;

namespace JobFunnel.Funnel.Api.Reminders;

/// <summary>
/// The scheduled Reminders function (ADR 0012) calls Funnel with a token of its own, which the user
/// pool issues to its app client with the client credentials grant and the reminders scope. Such a
/// token has no user, so it acts for the owner's tenant, and only on the two calls the function
/// makes: processing the deadlines and listing the opportunities. Every other token, and this one on
/// any other call, goes through <see cref="TenantResolution"/> as usual, which refuses it.
/// </summary>
internal static class ReminderClient
{
    public const string Section = "Reminders";
    public const string Scheme = "Reminders";
    public const string DefaultScope = "job-funnel/reminders";

    public static AuthenticationBuilder AddReminderClient(
        this AuthenticationBuilder authentication,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        var clientId = configuration[$"{Section}:ClientId"];
        var scope = configuration[$"{Section}:Scope"] is { Length: > 0 } configured ? configured : DefaultScope;
        return authentication.AddCognitoAccessToken(
            Scheme,
            configuration[$"{OwnerSignIn.Section}:Authority"],
            environment,
            localIssuer: null,
            principal => string.IsNullOrWhiteSpace(clientId) || principal.FindFirst("client_id")?.Value != clientId
                ? "The token was not issued to the Reminders function."
                : !HasScope(principal, scope)
                    ? "The token does not carry the reminders scope."
                    : null);
    }

    /// <summary>
    /// The calls the function makes, and the only ones its token may.
    /// </summary>
    public static bool IsReminderCall(HttpRequest request) =>
        (HttpMethods.IsPost(request.Method) && request.Path.Equals("/v1/deadlines", StringComparison.OrdinalIgnoreCase))
        || (HttpMethods.IsGet(request.Method) && request.Path.Equals("/v1/opportunities", StringComparison.OrdinalIgnoreCase));

    private static bool HasScope(ClaimsPrincipal principal, string scope) =>
        principal.FindFirst("scope")?.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(scope, StringComparer.Ordinal) == true;
}

/// <summary>
/// Binds a reminder call made with the function's token to the owner's tenant; anything else passes
/// on untouched, to <see cref="TenantResolution"/>.
/// </summary>
internal sealed class ReminderClientResolution(RequestDelegate next, IConfiguration configuration)
{
    private readonly Guid? _owner =
        Guid.TryParse(configuration[TenantResolutionMiddleware.OwnerSubjectKey], out var owner) ? owner : null;

    public async Task InvokeAsync(HttpContext context)
    {
        if (_owner is { } owner && context.Request.Headers.Authorization.Count > 0 && ReminderClient.IsReminderCall(context.Request))
        {
            var authentication = await context.AuthenticateAsync(ReminderClient.Scheme);
            if (authentication.Succeeded)
            {
                context.User = authentication.Principal;
                var tenant = new TenantId(owner);
                context.RequestServices.GetRequiredService<TenantScope>().Bind(tenant);
                context.Features.Set(new TenantFeature(tenant));
            }
        }

        await next(context);
    }
}
