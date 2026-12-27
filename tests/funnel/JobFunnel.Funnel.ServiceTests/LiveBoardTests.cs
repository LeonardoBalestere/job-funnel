using JobFunnel.Funnel.Application.Opportunities;
using JobFunnel.Funnel.Domain.Tenancy;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace JobFunnel.Funnel.ServiceTests;

/// <summary>
/// An open board connects to <c>/v1/live</c> as any request does, resolved to one tenant, and
/// hears of the new Opportunities of that tenant only.
/// </summary>
public class LiveBoardTests(FunnelService service)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private WebApplicationFactory<Program> OwnedBy(TenantId owner) =>
        service.Factory.WithWebHostBuilder(builder => builder.UseSetting("Tenancy:OwnerSubject", owner.ToString()));

    private static Task TellAsync(WebApplicationFactory<Program> host, TenantId tenant, OpportunityCreated created) =>
        host.Services.GetRequiredService<IOpportunityFeed>().OpportunityCreatedAsync(tenant, created, Cancellation);

    private static OpportunityCreated NewOpportunity() => new(Guid.CreateVersion7(), Opportunities.NewPostingId());

    [Fact]
    public async Task The_owners_board_hears_only_the_owners_new_opportunities()
    {
        var owner = Opportunities.NewTenant();
        var host = OwnedBy(owner);
        await using var board = await Boards.OpenAsync(host, IdentityProvider.AccessToken(subject: owner.Value));
        await board.JoinedAsync(() => TellAsync(host, owner, NewOpportunity()));
        var created = NewOpportunity();

        await TellAsync(host, Opportunities.NewTenant(), NewOpportunity());
        await TellAsync(host, TenantId.Demonstration, NewOpportunity());
        await TellAsync(host, owner, created);

        (await board.HearsAsync()).ShouldBeTrue();
        board.Heard.ShouldBe([created]);
    }

    [Fact]
    public async Task A_board_with_no_token_hears_the_demonstration_only()
    {
        var owner = Opportunities.NewTenant();
        var host = OwnedBy(owner);
        await using var board = await Boards.OpenAsync(host);
        await board.JoinedAsync(() => TellAsync(host, TenantId.Demonstration, NewOpportunity()));
        var created = NewOpportunity();

        await TellAsync(host, owner, NewOpportunity());
        await TellAsync(host, TenantId.Demonstration, created);

        (await board.HearsAsync()).ShouldBeTrue();
        board.Heard.ShouldBe([created]);
    }

    [Fact]
    public async Task A_board_with_a_token_that_is_not_valid_is_refused()
    {
        var host = OwnedBy(Opportunities.NewTenant());

        await Should.ThrowAsync<Exception>(() => Boards.OpenAsync(host, IdentityProvider.AccessToken(expires: DateTime.UtcNow.AddMinutes(-10))));
    }

    [Fact]
    public async Task Someone_signed_in_who_is_not_the_owner_is_refused()
    {
        var host = OwnedBy(Opportunities.NewTenant());

        await Should.ThrowAsync<Exception>(() => Boards.OpenAsync(host, IdentityProvider.AccessToken(subject: Guid.NewGuid())));
    }
}
