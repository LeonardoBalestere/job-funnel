using JobFunnel.Funnel.Application.Tenancy;
using JobFunnel.Funnel.Domain.Tenancy;

namespace JobFunnel.Funnel.ServiceTests;

/// <summary>
/// A scope acts for one tenant, bound once, and fails closed before it is bound.
/// </summary>
public class TenantScopeTests
{
    [Fact]
    public void A_scope_used_before_it_is_bound_fails_instead_of_reading_anything() =>
        Should.Throw<InvalidOperationException>(() => new TenantScope().TenantId);

    [Fact]
    public void A_bound_scope_acts_for_its_tenant()
    {
        var tenant = new TenantId(Guid.NewGuid());
        var scope = new TenantScope();

        scope.Bind(tenant);

        scope.TenantId.ShouldBe(tenant);
    }

    [Fact]
    public void Binding_a_scope_twice_fails()
    {
        var scope = new TenantScope();
        scope.Bind(new TenantId(Guid.NewGuid()));

        Should.Throw<InvalidOperationException>(() => scope.Bind(new TenantId(Guid.NewGuid())));
    }
}
