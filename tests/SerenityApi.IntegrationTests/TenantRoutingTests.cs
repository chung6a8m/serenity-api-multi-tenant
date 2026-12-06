using Microsoft.Data.SqlClient;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Serenity.Data;
using SerenityApi.Multitenancy;
using Xunit;

namespace SerenityApi.IntegrationTests;

[Collection("Serenity host")]
public sealed class TenantRoutingTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TenantModeControlMigrationDoesNotCreateWarehouseTables()
    {
        await using var fixture = new TenantAuthenticationFixture();
        await fixture.InitializeAsync();
        await using var control = new SqlConnection(fixture.ConnectionString);
        await control.OpenAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, SqlMapper.Query<int>(control, """
            SELECT CASE WHEN OBJECT_ID('dbo.Users', 'U') IS NOT NULL
                      AND OBJECT_ID('auth.OpenIddictApplications', 'U') IS NOT NULL
                      AND OBJECT_ID('dbo.Warehouses', 'U') IS NULL THEN 1 ELSE 0 END
            """).Single());
    }

    [Fact]
    public async Task RoutingUsesVerifiedCatalogIdentityAndNeverFallsBack()
    {
        await using var fixture = new TenantAuthenticationFixture();
        await fixture.InitializeAsync();
        await using var pair = new TenantTestDatabases(fixture.ConnectionString);
        await pair.InitializeAsync(createProbes: false);
        var a = pair.Tenants[0];
        var b = pair.Tenants[1];
        var warehouseId = Guid.NewGuid();
        foreach (var tenant in pair.Tenants)
        {
            await TenantMigrations.ApplyAsync(pair.For(tenant), tenant.TenantId, Cancellation);
            await using var catalog = new SqlConnection(pair.For(tenant));
            await catalog.OpenAsync(Cancellation);
            Assert.Equal(0, SqlMapper.Query<int>(catalog, """
                SELECT COUNT(*) FROM sys.tables WHERE name IN ('Users', 'Roles', 'TenantMemberships', 'OpenIddictApplications')
                """).Single());
            SqlMapper.Execute(catalog, """
                INSERT dbo.Warehouses (WarehouseId, Code, Name) VALUES (@warehouseId, 'SAME', @ConnectionKey)
                """, new { warehouseId, tenant.ConnectionKey });
        }

        var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["MultiTenancy:Databases:tenant-a"] = pair.For(a),
            ["MultiTenancy:Databases:tenant-b"] = pair.For(b),
            ["MultiTenancy:Databases:swapped"] = pair.For(b),
            ["MultiTenancy:Databases:control"] = fixture.ConnectionString
        }).Build();
        var context = new DefaultHttpContext();
        var accessor = new HttpContextAccessor { HttpContext = context };
        var resolver = new TenantConnectionResolver(accessor, new TenantDatabaseMap(settings));
        await Assert.ThrowsAsync<TenantDatabaseException>(() => resolver.OpenAsync(Cancellation));

        TenantContext ContextFor(TenantTestDatabase tenant, string? key = null) =>
            new(tenant.TenantId, tenant.OrganizationId, 1, key ?? tenant.ConnectionKey, 1, 1, 1);

        async Task AssertCatalog(TenantTestDatabase tenant)
        {
            context.Features.Set(ContextFor(tenant));
            await using var opened = await resolver.OpenAsync(Cancellation);
            Assert.Equal(tenant.Catalog, opened.Database);
            Assert.Equal(tenant.ConnectionKey, SqlMapper.Query<string>(opened,
                "SELECT Name FROM dbo.Warehouses WHERE WarehouseId = @warehouseId", new { warehouseId }).Single());
        }

        await AssertCatalog(a);
        await AssertCatalog(b);
        foreach (var invalidKey in new[] { "unmapped", "swapped", "control" })
        {
            context.Features.Set(ContextFor(a, invalidKey));
            await Assert.ThrowsAsync<TenantDatabaseException>(() => resolver.OpenAsync(Cancellation));
        }

        await using var admin = new SqlConnection(new SqlConnectionStringBuilder(fixture.ConnectionString)
            { InitialCatalog = "master" }.ConnectionString);
        await admin.OpenAsync(Cancellation);
        try
        {
            SqlMapper.Execute(admin, $"ALTER DATABASE [{b.Catalog}] SET OFFLINE WITH ROLLBACK IMMEDIATE");
            context.Features.Set(ContextFor(b));
            await Assert.ThrowsAsync<TenantDatabaseException>(() => resolver.OpenAsync(Cancellation));
            await AssertCatalog(a);
        }
        finally
        {
            SqlMapper.Execute(admin, $"ALTER DATABASE [{b.Catalog}] SET ONLINE");
            accessor.HttpContext = null;
        }
    }
}
