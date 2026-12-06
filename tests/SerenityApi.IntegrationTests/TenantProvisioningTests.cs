using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Serenity.Data;
using SerenityApi.Multitenancy;
using Xunit;

namespace SerenityApi.IntegrationTests;

[Collection("Serenity host")]
public sealed class TenantProvisioningTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task VerificationFailureKeepsTenantInactiveAndRestartResumesTheOriginalOperation()
    {
        await using var fixture = new TenantAuthenticationFixture();
        await fixture.InitializeAsync();
        await using var pair = new TenantTestDatabases(fixture.ConnectionString);
        await pair.InitializeAsync(createProbes: false, state: "PENDING", createCatalogs: false);
        var a = pair.Tenants[0];
        var b = pair.Tenants[1];
        var operationA = Guid.NewGuid();
        var operationB = Guid.NewGuid();
        await using var control = new SqlConnection(fixture.ConnectionString);
        await control.OpenAsync(Cancellation);
        Assert.Equal(0, SqlMapper.Query<int>(control, "SELECT COUNT(*) FROM platform.TenantProvisioning").Single());
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:TenantProvisioningOperator"] = fixture.ConnectionString,
            [$"MultiTenancy:Provisioning:{a.TenantId:D}:Key"] = a.ConnectionKey,
            [$"MultiTenancy:Provisioning:{b.TenantId:D}:Key"] = b.ConnectionKey,
            [$"MultiTenancy:Provisioning:{a.TenantId:D}:CreateCatalog"] = "true",
            [$"MultiTenancy:Provisioning:{b.TenantId:D}:CreateCatalog"] = "true",
            [$"MultiTenancy:ProvisioningDatabases:{a.ConnectionKey}"] = pair.For(a),
            [$"MultiTenancy:ProvisioningDatabases:{b.ConnectionKey}"] = pair.For(b),
            [$"MultiTenancy:Databases:{a.ConnectionKey}"] = pair.For(a),
            [$"MultiTenancy:Databases:{b.ConnectionKey}"] = pair.For(a)
        }).Build();

        var concurrent = await Task.WhenAll(RunAsync(config, a, operationA), RunAsync(config, a, operationA));
        Assert.All(concurrent, receipt => Assert.Equal(0, receipt.ExitCode));
        Assert.Equal(concurrent[0].Output, concurrent[1].Output);
        Assert.Equal("ACTIVE", State(a));
        Assert.Equal(1, Attempts(a));

        var failed = await RunAsync(config, b, operationB);
        Assert.Equal(1, failed.ExitCode);
        Assert.Equal("TenantDatabaseIdentityMismatch", failed.Error.Trim());
        Assert.Equal("ACTIVE", State(a));
        Assert.Equal("FAILED", State(b));
        Assert.Equal("MIGRATED", SqlMapper.Query<string>(control, """
            SELECT Phase FROM platform.TenantProvisioning WHERE TenantId = @TenantId
            """, b).Single());

        config[$"MultiTenancy:Databases:{b.ConnectionKey}"] = pair.For(b);
        Assert.Equal(1, (await RunAsync(config, b, Guid.NewGuid())).ExitCode);
        var recovered = await RunAsync(config, b, operationB);
        Assert.Equal(0, recovered.ExitCode);
        Assert.Equal("ACTIVE", State(b));
        Assert.Equal(2, Attempts(b));
        Assert.DoesNotContain(b.Catalog, recovered.Output);
        Assert.Equal(recovered.Output, (await RunAsync(config, b, operationB)).Output);

        await using var catalog = new SqlConnection(pair.For(b));
        await catalog.OpenAsync(Cancellation);
        Assert.Equal(1, SqlMapper.Query<int>(catalog, """
            SELECT COUNT(*) FROM dbo.VersionInfo WHERE Version = 20261206180000
            """).Single());
        Assert.Equal(b.TenantId, SqlMapper.Query<Guid>(catalog, "SELECT TenantId FROM dbo.TenantDatabaseIdentity").Single());

        string State(TenantTestDatabase tenant) => SqlMapper.Query<string>(control,
            "SELECT State FROM platform.Tenants WHERE TenantId = @TenantId", tenant).Single();
        int Attempts(TenantTestDatabase tenant) => SqlMapper.Query<int>(control,
            "SELECT Attempts FROM platform.TenantProvisioning WHERE TenantId = @TenantId", tenant).Single();
    }

    private static async Task<(int ExitCode, string Output, string Error)> RunAsync(IConfiguration configuration,
        TenantTestDatabase tenant, Guid operation)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var result = await TenantProvisioningCommand.RunAsync(
            [tenant.OrganizationId.ToString("D"), tenant.TenantId.ToString("D"), operation.ToString("D")],
            configuration, output, error, Cancellation);
        return (result, output.ToString(), error.ToString());
    }
}
