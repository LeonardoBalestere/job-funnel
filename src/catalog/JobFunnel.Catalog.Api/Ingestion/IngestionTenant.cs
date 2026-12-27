using JobFunnel.Catalog.Api.Tenancy;
using JobFunnel.Catalog.Domain.Tenancy;

namespace JobFunnel.Catalog.Api.Ingestion;

/// <summary>
/// Binds an authorized call of the MCP server to the owner's tenant, the only one the
/// <see cref="IngestionSignIn.Policy"/> lets through.
/// </summary>
internal sealed class IngestionTenant(RequestDelegate next)
{
    public Task InvokeAsync(HttpContext context)
    {
        if (Guid.TryParse(context.User.FindFirst("sub")?.Value, out var owner)
            && context.User.Identity?.AuthenticationType is not null)
        {
            context.Features.Set(new TenantFeature(new TenantId(owner)));
        }

        return next(context);
    }
}
