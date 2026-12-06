using Microsoft.Data.SqlClient;
using Serenity.Data;
using SerenityApi.Initialization;
using Xunit;

namespace SerenityApi.IntegrationTests;

[Collection("Serenity host")]
public sealed class TenantControlPlaneSchemaTests
{
    [Fact]
    public async Task ControlPlaneHasSingletonSystemAndIndependentOrgTenantKeys()
    {
        // Each test owns a synthetic database; results must not depend on test order.
        await using var fixture = new ApiFixture();
        await fixture.InitializeAsync();
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = new SqlConnection(fixture.ConnectionString);
        await connection.OpenAsync(cancellationToken);

        Assert.Equal(1, SqlMapper.Query<int>(connection,
            "SELECT COUNT(*) FROM platform.Systems WHERE SystemId = 1").Single());
        Assert.Equal(0, SqlMapper.Query<int>(connection,
            "SELECT COUNT(*) FROM platform.Organizations").Single());
        Assert.Equal(0, SqlMapper.Query<int>(connection,
            "SELECT COUNT(*) FROM platform.Tenants").Single());

        var orgA = Guid.NewGuid();
        var orgB = Guid.NewGuid();
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();

        const string createOrg = """
            INSERT INTO platform.Organizations (OrganizationId, Code, DisplayName)
            VALUES (@Id, @Code, @Name);
            """;
        SqlMapper.Execute(connection, createOrg, new { Id = orgA, Code = "org-a", Name = "Organization A" });
        SqlMapper.Execute(connection, createOrg, new { Id = orgB, Code = "org-b", Name = "Organization B" });

        Assert.Throws<SqlException>(() => SqlMapper.Execute(connection, createOrg,
            new { Id = Guid.NewGuid(), Code = "ORG-A", Name = "Duplicate organization" }));
        Assert.Throws<SqlException>(() => SqlMapper.Execute(connection, createOrg,
            new { Id = Guid.NewGuid(), Code = "org-trailing ", Name = "Padded organization code" }));
        Assert.Throws<SqlException>(() => SqlMapper.Execute(connection, createOrg,
            new { Id = Guid.NewGuid(), Code = " org-leading", Name = "Prefixed organization code" }));

        const string createTenant = """
            INSERT INTO platform.Tenants (TenantId, OrganizationId, Code, DisplayName, ConnectionKey)
            VALUES (@Id, @Org, @Code, @Name, @DbKey);
            """;
        // A tenant slug can repeat in different organizations; the DB mapping may not.
        SqlMapper.Execute(connection, createTenant,
            new { Id = tenantA, Org = orgA, Code = "store", Name = "Store A", DbKey = "tenant-a" });
        SqlMapper.Execute(connection, createTenant,
            new { Id = tenantB, Org = orgB, Code = "store", Name = "Store B", DbKey = "tenant-b" });

        var tenantCatalogs = SqlMapper.Query<string>(connection,
            "SELECT ConnectionKey FROM platform.Tenants ORDER BY ConnectionKey").ToArray();
        Assert.Equal(new[] { "tenant-a", "tenant-b" }, tenantCatalogs);

        Assert.Throws<SqlException>(() => SqlMapper.Execute(connection, createTenant,
            new { Id = Guid.NewGuid(), Org = orgA, Code = "padded ", Name = "Padded tenant code", DbKey = "key-padded" }));
        Assert.Throws<SqlException>(() => SqlMapper.Execute(connection, createTenant,
            new { Id = Guid.NewGuid(), Org = orgA, Code = "empty-key", Name = "Empty DB key", DbKey = "" }));
        Assert.Throws<SqlException>(() => SqlMapper.Execute(connection, createTenant,
            new { Id = Guid.NewGuid(), Org = orgA, Code = "blank-key", Name = "Blank DB key", DbKey = "   " }));
        Assert.Throws<SqlException>(() => SqlMapper.Execute(connection, createTenant,
            new { Id = Guid.NewGuid(), Org = orgA, Code = "trailing-key", Name = "Padded DB key", DbKey = "key-trailing " }));

        Assert.Throws<SqlException>(() => SqlMapper.Execute(connection, createTenant,
            new { Id = Guid.NewGuid(), Org = orgA, Code = "STORE", Name = "Duplicate A", DbKey = "tenant-c" }));
        Assert.Throws<SqlException>(() => SqlMapper.Execute(connection, createTenant,
            new { Id = Guid.NewGuid(), Org = orgB, Code = "other", Name = "Reused DB", DbKey = "tenant-a" }));
        Assert.Throws<SqlException>(() => SqlMapper.Execute(connection, createTenant,
            new { Id = Guid.NewGuid(), Org = Guid.NewGuid(), Code = "orphan", Name = "Orphan", DbKey = "other-db" }));

        var before = SqlMapper.Query<string>(connection,
            "SELECT CONVERT(varchar(18), Version, 1) FROM platform.Tenants WHERE TenantId = @Id",
            new { Id = tenantA }).Single();
        SqlMapper.Execute(connection,
            "UPDATE platform.Tenants SET State = 'SUSPENDED' WHERE TenantId = @Id",
            new { Id = tenantA });
        var after = SqlMapper.Query<string>(connection,
            "SELECT CONVERT(varchar(18), Version, 1) FROM platform.Tenants WHERE TenantId = @Id",
            new { Id = tenantA }).Single();
        Assert.NotEqual(before, after);

        // A pending tenant cannot become active with no server-managed connection mapping.
        SqlMapper.Execute(connection, createTenant,
            new { Id = Guid.NewGuid(), Org = orgA, Code = "pending", Name = "Pending", DbKey = (string?)null });
        Assert.Throws<SqlException>(() => SqlMapper.Execute(connection,
            "UPDATE platform.Tenants SET State = 'ACTIVE' WHERE Code = 'pending' AND OrganizationId = @Org",
            new { Org = orgA }));

        // A repeat migration on a populated catalog preserves all tenant metadata.
        BootstrapMigrations.Apply(fixture.Host.Services);
        Assert.Equal(3, SqlMapper.Query<int>(connection,
            "SELECT COUNT(*) FROM platform.Tenants").Single());
        Assert.Equal(1, SqlMapper.Query<int>(connection,
            "SELECT COUNT(*) FROM VersionInfo WHERE Version = 20261206140000").Single());
    }

    [Fact]
    public async Task InvalidLifecycleAndSecondSystemAreRejectedBySql()
    {
        await using var fixture = new ApiFixture();
        await fixture.InitializeAsync();
        await using var connection = new SqlConnection(fixture.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);

        Assert.Throws<SqlException>(() => SqlMapper.Execute(connection,
            "INSERT INTO platform.Systems (SystemId, DisplayName) VALUES (2, N'Extra System')"));

        var org = Guid.NewGuid();
        SqlMapper.Execute(connection, """
            INSERT INTO platform.Organizations (OrganizationId, Code, DisplayName)
            VALUES (@Id, @Code, N'Organization');
            """, new { Id = org, Code = $"org-{org:N}" });

        Assert.Throws<SqlException>(() => SqlMapper.Execute(connection,
            "UPDATE platform.Organizations SET State = 'DELETED' WHERE OrganizationId = @Id",
            new { Id = org }));
        Assert.Throws<SqlException>(() => SqlMapper.Execute(connection,
            "UPDATE platform.Organizations SET State = 'active' WHERE OrganizationId = @Id",
            new { Id = org }));
        Assert.Throws<SqlException>(() => SqlMapper.Execute(connection,
            "UPDATE platform.Organizations SET State = 'ACTIVE ' WHERE OrganizationId = @Id",
            new { Id = org }));

        var tenant = Guid.NewGuid();
        SqlMapper.Execute(connection, """
            INSERT INTO platform.Tenants (TenantId, OrganizationId, Code, DisplayName)
            VALUES (@Id, @Org, N'one', N'Tenant');
            """, new { Id = tenant, Org = org });

        Assert.Throws<SqlException>(() => SqlMapper.Execute(connection,
            "UPDATE platform.Tenants SET State = 'UNKNOWN' WHERE TenantId = @Id",
            new { Id = tenant }));
        Assert.Throws<SqlException>(() => SqlMapper.Execute(connection,
            "UPDATE platform.Tenants SET State = 'active' WHERE TenantId = @Id",
            new { Id = tenant }));
        Assert.Throws<SqlException>(() => SqlMapper.Execute(connection,
            "UPDATE platform.Tenants SET State = 'ACTIVE ' WHERE TenantId = @Id",
            new { Id = tenant }));
    }
}
