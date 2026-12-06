using Microsoft.Data.SqlClient;
using Serenity.Data;
using SerenityApi.Initialization;
using SerenityApi.Multitenancy;
using System.Data;
using Xunit;

namespace SerenityApi.IntegrationTests;

public sealed partial class TenantLifecycleTests
{
    [Fact]
    public async Task UpgradedRegistrySeparatesOperatorRolesAndFencesAStaleRestoreVerification()
    {
        await using var fixture = new BeforeLifecycleFixture();
        await fixture.InitializeAsync();
        await using var pair = new TenantTestDatabases(fixture.ConnectionString);
        await pair.InitializeAsync();
        var (a, b) = (pair.Tenants[0], pair.Tenants[1]);
        var registry = new TenantRegistry(fixture.ConnectionString);
        var suspendId = Guid.NewGuid();
        var suspended = await registry.SuspendAsync(a.OrganizationId, suspendId, a.TenantId, Cancellation);
        BootstrapMigrations.Apply(fixture.Host.Services);
        Assert.Equal(suspended, await registry.SuspendAsync(a.OrganizationId, suspendId, a.TenantId, Cancellation));

        await using var control = new SqlConnection(fixture.ConnectionString);
        await control.OpenAsync(Cancellation);
        SqlMapper.Execute(control, """
            CREATE USER lifecycle_registry WITHOUT LOGIN;
            CREATE USER lifecycle_restore WITHOUT LOGIN;
            CREATE USER lifecycle_verifier WITHOUT LOGIN;
            CREATE USER lifecycle_approval WITHOUT LOGIN;
            CREATE USER lifecycle_decommission WITHOUT LOGIN;
            ALTER ROLE TenantRegistryOperator ADD MEMBER lifecycle_registry;
            ALTER ROLE TenantRestoreOperator ADD MEMBER lifecycle_restore;
            ALTER ROLE TenantRestoreVerifier ADD MEMBER lifecycle_verifier;
            ALTER ROLE TenantDecommissionApprover ADD MEMBER lifecycle_approval;
            ALTER ROLE TenantDecommissionOperator ADD MEMBER lifecycle_decommission;
            """);

        var change = Guid.NewGuid();
        foreach (var (role, operation) in new[]
        {
            ("lifecycle_registry", (byte)4), ("lifecycle_restore", (byte)5),
            ("lifecycle_approval", (byte)5), ("lifecycle_decommission", (byte)7)
        })
        {
            var denied = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsAsync(role, operation, a, Guid.NewGuid(), change));
            Assert.Equal(51103, denied.Number);
        }

        var restoreId = Guid.NewGuid();
        var verifiedVersion = await ExecuteAsAsync("lifecycle_restore", 4, a, restoreId, change);
        Assert.NotNull(verifiedVersion);
        var forged = await Assert.ThrowsAsync<SqlException>(() =>
            ExecuteAsAsync("lifecycle_restore", 4, a, restoreId, change, verifiedVersion));
        Assert.Equal(51103, forged.Number);
        SqlMapper.Execute(control, "UPDATE platform.Tenants SET DisplayName = DisplayName WHERE TenantId = @TenantId",
            new { a.TenantId });
        var stale = await Assert.ThrowsAsync<SqlException>(() =>
            ExecuteAsAsync("lifecycle_verifier", 4, a, restoreId, change, verifiedVersion));
        Assert.Equal(51102, stale.Number);
        Assert.Null(await ExecuteAsAsync("lifecycle_registry", 3, a, Guid.NewGuid(), null));
        await using (var hold = (SqlTransaction)await control.BeginTransactionAsync(Cancellation))
        {
            using var tenantLock = new SqlCommand("SELECT State FROM platform.Tenants WITH (XLOCK, HOLDLOCK) WHERE TenantId = @id",
                control, hold);
            tenantLock.Parameters.AddWithValue("@id", b.TenantId);
            await tenantLock.ExecuteScalarAsync(Cancellation);
            var suspendB = registry.SuspendAsync(b.OrganizationId, Guid.NewGuid(), b.TenantId, Cancellation);
            await WaitForRegistryLockAsync(control, b.OrganizationId, hold);
            var retireB = new TenantLifecycle(fixture.ConnectionString,
                new TenantDatabaseMap(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build()), null)
                .ExecuteAsync(TenantLifecycleOperation.Retire, b.OrganizationId, Guid.NewGuid(), b.TenantId, null, Cancellation);
            using var observe = new SqlCommand("""
                SELECT COUNT(*) FROM sys.dm_tran_locks WHERE resource_database_id = DB_ID()
                  AND resource_type = 'APPLICATION' AND request_status = 'WAIT'
                """, control, hold);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            while (await observe.ExecuteScalarAsync(timeout.Token) is 0)
                await Task.Delay(TimeSpan.FromMilliseconds(25), timeout.Token);
            await hold.CommitAsync(Cancellation);
            Assert.Equal("SUSPENDED", (await suspendB).State);
            Assert.Equal("RETIRED", Assert.IsType<TenantRegistryReceipt>(await retireB).State);
        }
        Assert.Null(await ExecuteAsAsync("lifecycle_approval", 7, a, Guid.NewGuid(), change));
        var unapprovedTenant = await Assert.ThrowsAsync<SqlException>(() =>
            ExecuteAsAsync("lifecycle_decommission", 5, b, Guid.NewGuid(), change));
        Assert.Equal(51105, unapprovedTenant.Number);
        Assert.Null(await ExecuteAsAsync("lifecycle_decommission", 5, a, Guid.NewGuid(), change));
        Assert.Equal(new[] { 1, 2 }, await pair.ReadMarkersAsync());

        async Task<byte[]?> ExecuteAsAsync(string user, byte operation, TenantTestDatabase tenant, Guid operationId,
            Guid? changeId, byte[]? version = null)
        {
            SqlMapper.Execute(control, $"EXECUTE AS USER = N'{user}'");
            try
            {
                using var command = new SqlCommand("platform.ApplyTenantLifecycleCommand", control) { CommandType = CommandType.StoredProcedure };
                command.Parameters.Add("@OrganizationId", SqlDbType.UniqueIdentifier).Value = tenant.OrganizationId;
                command.Parameters.Add("@TenantId", SqlDbType.UniqueIdentifier).Value = tenant.TenantId;
                command.Parameters.Add("@OperationId", SqlDbType.UniqueIdentifier).Value = operationId;
                command.Parameters.Add("@Operation", SqlDbType.TinyInt).Value = operation;
                command.Parameters.Add("@ChangeId", SqlDbType.UniqueIdentifier).Value = (object?)changeId ?? DBNull.Value;
                command.Parameters.Add("@ExpectedVersion", SqlDbType.Binary, 8).Value = (object?)version ?? DBNull.Value;
                command.Parameters.Add("@VerifiedSchemaVersion", SqlDbType.BigInt).Value =
                    version is null ? DBNull.Value : TenantMigrations.WarehouseAuditVersion;
                await using var reader = await command.ExecuteReaderAsync(Cancellation);
                Assert.True(await reader.ReadAsync(Cancellation));
                return reader.IsDBNull(7) ? null : reader.GetFieldValue<byte[]>(7);
            }
            finally
            {
                SqlMapper.Execute(control, "REVERT");
            }
        }
    }

    private sealed class BeforeLifecycleFixture : TenantAuthenticationFixture
    {
        protected override long? BusinessMigrationVersion => 20261206210000;
    }
}
