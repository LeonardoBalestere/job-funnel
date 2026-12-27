using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;

namespace JobFunnel.Hosting;

/// <summary>
/// Resolves every API request to exactly one tenant before it reaches an endpoint (ADR 0008):
/// the owner's token to the owner's tenant, no token to the read-only demonstration tenant. A
/// token that is not valid is refused rather than treated as anonymous, and a valid token of
/// anyone but the owner resolves to no tenant at all. A service says what its demonstration tenant
/// is and how a request is bound to a tenant.
/// </summary>
public abstract class TenantResolutionMiddleware(RequestDelegate next, IConfiguration configuration)
{
    public const string OwnerSubjectKey = "Tenancy:OwnerSubject";

    /// <summary>
    /// The owner's Cognito subject, from <see cref="OwnerSubjectKey"/>. The owner's tenant has the
    /// same id, so no mapping is stored.
    /// </summary>
    protected Guid? OwnerSubject { get; } =
        Guid.TryParse(configuration?[OwnerSubjectKey], out var subject) ? subject : null;

    protected abstract Guid DemonstrationTenant { get; }

    /// <summary>
    /// Binds the request to <paramref name="tenant"/>, before the endpoint runs.
    /// </summary>
    protected abstract void Bind(HttpContext context, Guid tenant);

    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var authentication = await context.AuthenticateAsync();
        if (authentication.None)
        {
            if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method)
                && !HttpMethods.IsOptions(context.Request.Method))
            {
                await RefuseAsync(context, StatusCodes.Status403Forbidden, "The demonstration is read-only.");
                return;
            }

            await ContinueAsAsync(context, DemonstrationTenant);
            return;
        }

        if (!authentication.Succeeded)
        {
            await context.ChallengeAsync();
            return;
        }

        context.User = authentication.Principal;
        if (IsOwner(authentication.Principal))
        {
            await ContinueAsAsync(context, OwnerSubject!.Value);
            return;
        }

        await RefuseAsync(context, StatusCodes.Status403Forbidden, "The signed-in user has no tenant.");
    }

    /// <summary>
    /// Whether <paramref name="principal"/> is the owner.
    /// </summary>
    public bool IsOwner(System.Security.Claims.ClaimsPrincipal principal) =>
        OwnerSubject is { } owner
        && Guid.TryParse(principal?.FindFirst("sub")?.Value, out var signedIn)
        && signedIn == owner;

    private Task ContinueAsAsync(HttpContext context, Guid tenant)
    {
        Bind(context, tenant);
        return next(context);
    }

    private static Task RefuseAsync(HttpContext context, int status, string detail) =>
        Results.Problem(statusCode: status, detail: detail).ExecuteAsync(context);
}
