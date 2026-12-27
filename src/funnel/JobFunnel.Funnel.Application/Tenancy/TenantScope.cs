using JobFunnel.Funnel.Domain.Tenancy;

namespace JobFunnel.Funnel.Application.Tenancy;

/// <summary>
/// The tenant a scope acts for, bound once by whoever opens the scope: <c>TenantResolution</c> for
/// an HTTP request, a consumer for an event. A scope read before it is bound fails rather than
/// reading anything, and a scope cannot be moved to another tenant once bound.
/// </summary>
public sealed class TenantScope : ITenantContext
{
    private TenantId? _tenant;

    public TenantId TenantId =>
        _tenant ?? throw new InvalidOperationException("The scope was not bound to a tenant.");

    public void Bind(TenantId tenant)
    {
        if (_tenant is { } bound)
        {
            throw new InvalidOperationException($"The scope is already bound to tenant {bound}.");
        }

        _tenant = tenant;
    }
}
