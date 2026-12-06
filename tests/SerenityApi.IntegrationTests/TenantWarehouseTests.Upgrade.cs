using Serenity.Data;
using SerenityApi.Multitenancy;
using System.Net;
using System.Text.Json;
using Xunit;
using static SerenityApi.IntegrationTests.AuthenticationProofTests;
using static SerenityApi.IntegrationTests.TenantAclTests;

namespace SerenityApi.IntegrationTests;

public sealed partial class TenantWarehouseTests
{
    [Fact]
    public async Task UpgradingAnExistingCatalogEnablesWritesOnlyForThatTenant()
    {
        await using var fixture = new TenantWarehouseFixture(TenantMigrations.InitialVersion);
        await fixture.InitializeAsync();
        var (a, b) = (fixture.Pair.Tenants[0], fixture.Pair.Tenants[1]);
        var writer = await CreateUser(fixture, "warehouse-upgrade", allowRead: false);
        await using var control = await fixture.OpenControlAsync(Cancellation);
        PermitWriter(control, a, writer.Id);
        PermitWriter(control, b, writer.Id);
        var id = Guid.NewGuid();
        await fixture.SeedAsync(a, id, "SAME", "Legacy A", null, Cancellation);
        await fixture.SeedAsync(b, id, "SAME", "Legacy B", null, Cancellation);
        using var apiA = fixture.CreateClient();
        using var apiB = fixture.CreateClient();
        var tokenA = await AccessAsync(apiA, writer, a.TenantId, WriteScope);
        var tokenB = await AccessAsync(apiB, writer, b.TenantId, WriteScope);
        var create = new { Entity = new { Code = "POST-UPGRADE", Name = "After migration" } };

        using var denied = await PostAsync(apiB, tokenB, "Create", create);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, denied.StatusCode);
        fixture.Settings[$"MultiTenancy:Provisioning:{b.TenantId:D}:Key"] = b.ConnectionKey;
        fixture.Settings[$"MultiTenancy:ProvisioningDatabases:{b.ConnectionKey}"] = fixture.Pair.For(a);
        var wrongTarget = await UpgradeAsync();
        Assert.Equal(1, wrongTarget.ExitCode);
        Assert.Equal("TenantDatabaseIdentityMismatch", wrongTarget.Error.Trim());

        await using var dbA = await fixture.OpenTenantAsync(a, Cancellation);
        SqlMapper.Execute(dbA, "UPDATE dbo.TenantDatabaseIdentity SET TenantId = @TenantId", new { b.TenantId });
        try
        {
            var clone = await UpgradeAsync();
            Assert.Equal(1, clone.ExitCode);
            Assert.Equal("TenantDatabaseTargetMismatch", clone.Error.Trim());
        }
        finally
        {
            SqlMapper.Execute(dbA, "UPDATE dbo.TenantDatabaseIdentity SET TenantId = @TenantId", new { a.TenantId });
        }

        fixture.Settings[$"MultiTenancy:ProvisioningDatabases:{b.ConnectionKey}"] = fixture.Pair.For(b);
        var upgraded = await UpgradeAsync();
        Assert.Equal(0, upgraded.ExitCode);
        using var receipt = JsonDocument.Parse(upgraded.Output);
        Assert.Equal(b.TenantId, receipt.RootElement.GetProperty("TenantId").GetGuid());
        Assert.Equal(20261206220000, receipt.RootElement.GetProperty("SchemaVersion").GetInt64());
        Assert.Equal(upgraded, await UpgradeAsync());
        await using var dbB = await fixture.OpenTenantAsync(b, Cancellation);
        Assert.Equal(0, SqlMapper.Query<int>(dbA, """
            SELECT COUNT(*) FROM dbo.VersionInfo WHERE Version = 20261206220000
            """).Single());
        Assert.Equal(1, SqlMapper.Query<int>(dbB, """
            SELECT COUNT(*) FROM dbo.VersionInfo WHERE Version = 20261206220000
            """).Single());
        Assert.Equal("Legacy B", WarehouseState(dbB, id).Name);
        using var readA = await PostAsync(apiA, tokenA, "Retrieve", new { EntityId = id });
        Assert.Equal(HttpStatusCode.OK, readA.StatusCode);
        using var stillDenied = await PostAsync(apiA, tokenA, "Create", create);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, stillDenied.StatusCode);
        using var nowAllowed = await PostAsync(apiB, tokenB, "Create", create);
        Assert.Equal(HttpStatusCode.OK, nowAllowed.StatusCode);
        Assert.Equal(b.TenantId, Assert.Single(Audit(dbB)).TenantId);

        async Task<(int ExitCode, string Output, string Error)> UpgradeAsync()
        {
            using var output = new StringWriter();
            using var error = new StringWriter();
            var result = await TenantProvisioningCommand.RunAsync(
                ["upgrade", b.TenantId.ToString("D")], fixture.Settings, output, error, Cancellation);
            return (result, output.ToString(), error.ToString());
        }
    }
}
