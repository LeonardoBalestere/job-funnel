using JobFunnel.Funnel.Application.Tenancy;
using JobFunnel.Funnel.Domain.Tenancy;
using Microsoft.AspNetCore.Authentication;

namespace JobFunnel.Funnel.Api.Tenancy;

/// <summary>
/// Resolves every API request to exactly one tenant before it reaches an endpoint (ADR 0008):
/// the owner's token to the owner's tenant, no token to the read-only demonstration tenant. A
/// token that is not valid is refused rather than treated as anonymous, and a valid token of
/// anyone but the owner resolves to no tenant at all.
/// </summary>
internal sealed class TenantResolution(RequestDelegate next, IConfiguration configuration)
{
    // The owner's Cognito subject. The owner's tenant has the same id, so no mapping is stored.
    private readonly Guid? _ownerSubject =
        Guid.TryParse(configuration["Tenancy:OwnerSubject"], out var subject) ? subject : null;

    public async Task InvokeAsync(HttpContext context)
    {
        var authentication = await context.AuthenticateAsync();
        if (authentication.None)
        {
            if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method)
                && !HttpMethods.IsOptions(context.Request.Method))
            {
                await RefuseAsync(context, StatusCodes.Status403Forbidden, "The demonstration is read-only.");
                return;
            }

            await ContinueAsAsync(context, TenantId.Demonstration);
            return;
        }

        if (!authentication.Succeeded)
        {
            await context.ChallengeAsync();
            return;
        }

        context.User = authentication.Principal;
        if (_ownerSubject is { } owner
            && Guid.TryParse(authentication.Principal.FindFirst("sub")?.Value, out var signedIn)
            && signedIn == owner)
        {
            await ContinueAsAsync(context, new TenantId(owner));
            return;
        }

        await RefuseAsync(context, StatusCodes.Status403Forbidden, "The signed-in user has no tenant.");
    }

    // The scope's tenant is what data access binds every connection to; the feature is what the
    // demonstration rate limit reads.
    private Task ContinueAsAsync(HttpContext context, TenantId tenant)
    {
        context.RequestServices.GetRequiredService<TenantScope>().Bind(tenant);
        context.Features.Set(new TenantFeature(tenant));
        return next(context);
    }

    private static Task RefuseAsync(HttpContext context, int status, string detail) =>
        Results.Problem(statusCode: status, detail: detail).ExecuteAsync(context);
}
