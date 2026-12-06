using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Serenity.Data;
using SerenityApi.Authentication;
using SerenityApi.Multitenancy;
using System.Security.Claims;
using Xunit;

namespace SerenityApi.IntegrationTests;

[Collection("Serenity host")]
public sealed class TenantIdentityTests
{
    [Fact]
    public async Task SelectionRequiresCurrentAccountAndMembershipInAnActiveTenantAndOrganization()
    {
        await using var fixture = new ApiFixture();
        await fixture.InitializeAsync();
        await using var pair = new TenantTestDatabases(fixture.ConnectionString);
        await pair.InitializeAsync();
        await using var control = new SqlConnection(fixture.ConnectionString);
        var cancellation = TestContext.Current.CancellationToken;
        await control.OpenAsync(cancellation);
        var user = (await AuthenticationProofTests.CreateUser(fixture, "tenant-member", allowRead: false)).Id;
        var first = pair.Tenants[0];
        var second = pair.Tenants[1];
        SqlMapper.Execute(control, """
            INSERT platform.TenantMemberships (TenantId, UserId) VALUES (@TenantId, @user)
            """, new { first.TenantId, user });

        var gate = fixture.Host.Services.GetRequiredService<TenantIdentity>();
        var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.ToString())], "test");
        AccountRevision.Attach(identity, 0);
        var principal = new ClaimsPrincipal(identity);

        Assert.Null(await gate.SelectAsync(new ClaimsPrincipal(), first.TenantId, cancellation));
        Assert.Null(await gate.SelectAsync(principal, Guid.Empty, cancellation));
        Assert.Null(await gate.SelectAsync(principal, second.TenantId, cancellation));
        var selected = Assert.IsType<TenantContext>(await gate.SelectAsync(principal, first.TenantId, cancellation));
        Assert.Equal((first.TenantId, first.OrganizationId, user, first.ConnectionKey),
            (selected.TenantId, selected.OrganizationId, selected.UserId, selected.ConnectionKey));
        Assert.Equal(new[] { 1, 2 }, await pair.ReadMarkersAsync());

        SqlMapper.Execute(control, """
            UPDATE platform.TenantMemberships SET IsActive = 0 WHERE TenantId = @TenantId AND UserId = @user
            """, new { first.TenantId, user });
        Assert.Null(await gate.SelectAsync(principal, first.TenantId, cancellation));
        SqlMapper.Execute(control, """
            UPDATE platform.TenantMemberships SET IsActive = 1 WHERE TenantId = @TenantId AND UserId = @user
            """, new { first.TenantId, user });
        var restored = Assert.IsType<TenantContext>(await gate.SelectAsync(principal, first.TenantId, cancellation));
        Assert.NotEqual(selected.MembershipRevision, restored.MembershipRevision);

        SqlMapper.Execute(control, "UPDATE platform.Tenants SET State = 'SUSPENDED' WHERE TenantId = @TenantId",
            new { first.TenantId });
        Assert.Null(await gate.SelectAsync(principal, first.TenantId, cancellation));
        SqlMapper.Execute(control, "UPDATE platform.Tenants SET State = 'ACTIVE' WHERE TenantId = @TenantId",
            new { first.TenantId });
        SqlMapper.Execute(control, """
            UPDATE platform.Organizations SET State = 'SUSPENDED' WHERE OrganizationId = @OrganizationId
            """, new { first.OrganizationId });
        Assert.Null(await gate.SelectAsync(principal, first.TenantId, cancellation));
        SqlMapper.Execute(control, """
            UPDATE platform.Organizations SET State = 'ACTIVE' WHERE OrganizationId = @OrganizationId
            """, new { first.OrganizationId });
        SqlMapper.Execute(control, "UPDATE dbo.Users SET SecurityRevision = SecurityRevision + 1 WHERE UserId = @user", new { user });
        Assert.Null(await gate.SelectAsync(principal, first.TenantId, cancellation));
    }
}
