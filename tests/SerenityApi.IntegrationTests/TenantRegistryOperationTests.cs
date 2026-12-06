using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Serenity.Data;
using SerenityApi.Initialization;
using SerenityApi.Multitenancy;
using System.Data;
using System.Net;
using System.Text.Json;
using Xunit;

namespace SerenityApi.IntegrationTests;

[Collection("Serenity host")]
public sealed class TenantRegistryOperationTests
{
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task CreateAndSuspendUseDurableReceiptsAndLeaveTwoTenantCatalogsUnchanged()
    {
        await using var fixture = new AuthenticationFixture();
        await fixture.InitializeAsync();
        await using var control = await OpenAsync(fixture.ConnectionString);
        var adminSettings = new SqlConnectionStringBuilder(fixture.ConnectionString) { InitialCatalog = "master", Pooling = false };
        await using var admin = await OpenAsync(adminSettings.ConnectionString);
        var catalogs = new[] { $"SapiTenantA_{Guid.NewGuid():N}", $"SapiTenantB_{Guid.NewGuid():N}" };
        try
        {
            foreach (var catalog in catalogs)
            {
                await ExecuteAsync(admin, $"CREATE DATABASE [{catalog}]");
                await ExecuteAsync(admin, $"CREATE TABLE [{catalog}].dbo.IsolationProbe (Id int PRIMARY KEY); INSERT [{catalog}].dbo.IsolationProbe VALUES (1)");
            }

            var a = await CreateOrganizationAsync(control);
            var b = await CreateOrganizationAsync(control);
            var registry = new TenantRegistry(fixture.ConnectionString);
            var createKey = Guid.NewGuid();

            await using var gate = (SqlTransaction)await control.BeginTransactionAsync(TestToken);
            using var lockCommand = control.CreateCommand();
            lockCommand.Transaction = gate;
            lockCommand.CommandText = """
                EXEC sys.sp_getapplock @Resource = @Resource, @LockMode = 'Exclusive',
                    @LockOwner = 'Transaction', @DbPrincipal = N'TenantRegistryOperator';
                """;
            lockCommand.Parameters.AddWithValue("@Resource", $"SerenityApi.TenantRegistry:{a:D}".ToUpperInvariant());
            await lockCommand.ExecuteNonQueryAsync(TestToken);
            var first = registry.CreateAsync(a, createKey, "store", "Store A", TestToken);
            var concurrentRetry = registry.CreateAsync(a, createKey, "store", "Store A", TestToken);
            using var overlap = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
            overlap.CancelAfter(TimeSpan.FromSeconds(15));
            try
            {
                await using var observer = await OpenAsync(fixture.ConnectionString);
                while (SqlMapper.Query<int>(observer, """
                    SELECT COUNT(*) FROM sys.dm_tran_locks
                    WHERE resource_type = 'APPLICATION' AND resource_database_id = DB_ID() AND request_status = 'WAIT'
                    """).Single() < 2)
                    await Task.Delay(25, overlap.Token);
            }
            finally
            {
                await gate.RollbackAsync(CancellationToken.None);
                await Task.WhenAll(first, concurrentRetry);
            }
            var createdA = await first;
            Assert.Equal(createdA, await concurrentRetry);
            Assert.Equal(("PENDING", 1L, true), (createdA.State, createdA.SecurityRevision, createdA.Changed));
            Assert.Equal(createdA, await new TenantRegistry(fixture.ConnectionString)
                .CreateAsync(a, createKey, "store", "Store A", TestToken));
            var createdB = await registry.CreateAsync(b, createKey, "store", "Store B", TestToken);
            Assert.NotEqual(createdA.TenantId, createdB.TenantId);
            Assert.Equal(2, SqlMapper.Query<int>(control, "SELECT COUNT(*) FROM platform.Tenants WHERE ConnectionKey IS NULL").Single());
            Assert.Equal("RegistryConflict", (await Assert.ThrowsAsync<TenantRegistryException>(() =>
                registry.CreateAsync(a, createKey, "store", "Different payload", TestToken))).Code);
            Assert.Equal("RegistryConflict", (await Assert.ThrowsAsync<TenantRegistryException>(() =>
                registry.CreateAsync(a, Guid.NewGuid(), "STORE", "Duplicate slug", TestToken))).Code);
            Assert.Equal("RegistryConflict", (await Assert.ThrowsAsync<TenantRegistryException>(() =>
                registry.SuspendAsync(a, Guid.NewGuid(), createdA.TenantId, TestToken))).Code);

            // MT-03 owns provisioning. Seed ACTIVE states with server-owned mapping keys for this lifecycle test.
            await ExecuteAsync(control, """
                UPDATE platform.Tenants SET State = 'ACTIVE', ConnectionKey = @Key WHERE TenantId = @Tenant;
                """, ("@Key", catalogs[0]), ("@Tenant", createdA.TenantId));
            await ExecuteAsync(control, """
                UPDATE platform.Tenants SET State = 'ACTIVE', ConnectionKey = @Key WHERE TenantId = @Tenant;
                """, ("@Key", catalogs[1]), ("@Tenant", createdB.TenantId));
            Assert.Equal("RegistryNotFound", (await Assert.ThrowsAsync<TenantRegistryException>(() =>
                registry.SuspendAsync(a, Guid.NewGuid(), createdB.TenantId, TestToken))).Code);

            var suspendKey = Guid.NewGuid();
            var suspended = await registry.SuspendAsync(a, suspendKey, createdA.TenantId, TestToken);
            Assert.Equal(("SUSPENDED", 2L, true), (suspended.State, suspended.SecurityRevision, suspended.Changed));
            Assert.Equal(suspended, await registry.SuspendAsync(a, suspendKey, createdA.TenantId, TestToken));
            Assert.False((await registry.SuspendAsync(a, Guid.NewGuid(), createdA.TenantId, TestToken)).Changed);
            Assert.Equal(createdA, await registry.CreateAsync(a, createKey, "store", "Store A", TestToken));
            Assert.Equal("RegistryConflict", (await Assert.ThrowsAsync<TenantRegistryException>(() =>
                registry.SuspendAsync(a, createKey, createdA.TenantId, TestToken))).Code);
            Assert.Equal(new[] { "ACTIVE:1", "SUSPENDED:2" }, SqlMapper.Query<string>(control, """
                SELECT CONCAT(State, ':', SecurityRevision) FROM platform.Tenants ORDER BY State
                """).ToArray());
            Assert.Equal(4, SqlMapper.Query<int>(control, "SELECT COUNT(*) FROM platform.TenantRegistryAudit WHERE ActorLogin = ORIGINAL_LOGIN()").Single());
            Assert.Equal(1, SqlMapper.Query<int>(control, "SELECT COUNT(*) FROM platform.TenantRegistryAudit WHERE Operation = 2 AND Changed = 1").Single());
            var json = JsonSerializer.Serialize(suspended);
            Assert.DoesNotContain("ConnectionKey", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(catalogs[0], json, StringComparison.Ordinal);

            foreach (var catalog in catalogs)
            {
                admin.ChangeDatabase(catalog);
                Assert.Equal(catalog, SqlMapper.Query<string>(admin, "SELECT DB_NAME()").Single());
                Assert.Equal(1, SqlMapper.Query<int>(admin, "SELECT Id FROM dbo.IsolationProbe").Single());
                Assert.Equal(0, SqlMapper.Query<int>(admin, "SELECT COUNT(*) FROM sys.schemas WHERE name = 'platform'").Single());
            }
            using var client = fixture.CreateClient();
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/TenantRegistry/Create");
            request.Headers.Add("X-Tenant-Id", createdB.TenantId.ToString());
            using var response = await client.SendAsync(request, TestToken);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
        finally
        {
            admin.ChangeDatabase("master");
            foreach (var catalog in catalogs)
                await ExecuteAsync(admin, $"IF DB_ID(N'{catalog}') IS NOT NULL DROP DATABASE [{catalog}]");
        }
    }

    [Fact]
    public async Task RegistryAuditFailureRollsBackCreateAndSuspend()
    {
        await using var fixture = new ApiFixture();
        await fixture.InitializeAsync();
        await using var control = await OpenAsync(fixture.ConnectionString);
        var org = await CreateOrganizationAsync(control);
        var registry = new TenantRegistry(fixture.ConnectionString);
        var createKey = Guid.NewGuid();
        await ExecuteAsync(control, "ALTER TABLE platform.TenantRegistryAudit ADD CONSTRAINT CK_TestAuditFailure CHECK (1 = 0)");
        Assert.Equal("RegistryUnavailable", (await Assert.ThrowsAsync<TenantRegistryException>(() =>
            registry.CreateAsync(org, createKey, "recovery", "Recovery", TestToken))).Code);
        Assert.Equal(0, SqlMapper.Query<int>(control, "SELECT COUNT(*) FROM platform.Tenants").Single());
        await ExecuteAsync(control, "ALTER TABLE platform.TenantRegistryAudit DROP CONSTRAINT CK_TestAuditFailure");
        var created = await registry.CreateAsync(org, createKey, "recovery", "Recovery", TestToken);
        await ExecuteAsync(control, "UPDATE platform.Tenants SET State = 'ACTIVE', ConnectionKey = N'opaque-a'");
        await ExecuteAsync(control, "ALTER TABLE platform.TenantRegistryAudit ADD CONSTRAINT CK_TestAuditFailure CHECK (Operation = 1)");
        var suspendKey = Guid.NewGuid();
        Assert.Equal("RegistryUnavailable", (await Assert.ThrowsAsync<TenantRegistryException>(() =>
            registry.SuspendAsync(org, suspendKey, created.TenantId, TestToken))).Code);
        Assert.Equal("ACTIVE:1", SqlMapper.Query<string>(control, "SELECT CONCAT(State, ':', SecurityRevision) FROM platform.Tenants").Single());
        Assert.Equal(1, SqlMapper.Query<int>(control, "SELECT COUNT(*) FROM platform.TenantRegistryAudit").Single());
        await ExecuteAsync(control, "ALTER TABLE platform.TenantRegistryAudit DROP CONSTRAINT CK_TestAuditFailure");
        Assert.Equal(2L, (await registry.SuspendAsync(org, suspendKey, created.TenantId, TestToken)).SecurityRevision);
    }

    [Fact]
    public async Task OnlyRegistryOperatorsCanExecuteAndTheyCannotReadOrSetMappings()
    {
        await using var fixture = new ApiFixture();
        await fixture.InitializeAsync();
        await using var control = await OpenAsync(fixture.ConnectionString);
        var org = await CreateOrganizationAsync(control);
        await ExecuteAsync(control, """
            CREATE USER RegistryUnprivileged WITHOUT LOGIN;
            CREATE USER RegistryOperator WITHOUT LOGIN;
            ALTER ROLE TenantRegistryOperator ADD MEMBER RegistryOperator;
            """);
        const string create = """
            EXEC platform.ApplyTenantRegistryCommand @OrganizationId = @Org, @OperationId = @Key,
                @Operation = 1, @Code = N'operator-test', @DisplayName = N'Operator test';
            """;
        await ExecuteAsync(control, "EXECUTE AS USER = N'RegistryUnprivileged'");
        try
        {
            var denial = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(control, create,
                ("@Org", org), ("@Key", Guid.NewGuid())));
            Assert.Equal(229, denial.Number);
            var lockResult = SqlMapper.Query<int>(control, """
                DECLARE @Result int;
                BEGIN TRANSACTION;
                BEGIN TRY
                    EXEC @Result = sys.sp_getapplock @Resource = @Resource, @LockMode = 'Exclusive',
                        @LockOwner = 'Transaction', @DbPrincipal = N'TenantRegistryOperator';
                END TRY
                BEGIN CATCH
                    SET @Result = -ERROR_NUMBER();
                END CATCH;
                ROLLBACK TRANSACTION;
                SELECT @Result;
                """, new { Resource = $"SerenityApi.TenantRegistry:{org:D}".ToUpperInvariant() }).Single();
            Assert.True(lockResult < 0);
        }
        finally
        {
            await ExecuteAsync(control, "REVERT");
        }
        await ExecuteAsync(control, "EXECUTE AS USER = N'RegistryOperator'");
        try
        {
            await ExecuteAsync(control, create, ("@Org", org), ("@Key", Guid.NewGuid()));
            foreach (var statement in new[]
            {
                "SELECT ConnectionKey FROM platform.Tenants",
                "UPDATE platform.Tenants SET ConnectionKey = N'untrusted'",
                "DELETE FROM platform.TenantRegistryAudit"
            })
                Assert.Equal(229, (await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(control, statement))).Number);
        }
        finally
        {
            await ExecuteAsync(control, "REVERT");
        }
        Assert.Equal(1, SqlMapper.Query<int>(control, "SELECT COUNT(*) FROM platform.Tenants WHERE ConnectionKey IS NULL").Single());
    }

    [Fact]
    public async Task CliRequiresSeparateConnectionAndEmitsOnlyReceipt()
    {
        await using var fixture = new ApiFixture();
        await fixture.InitializeAsync();
        await using var control = await OpenAsync(fixture.ConnectionString);
        var org = await CreateOrganizationAsync(control);
        var configuration = new ConfigurationManager();
        configuration["ConnectionStrings:Default:ConnectionString"] = fixture.ConnectionString;
        using var output = new StringWriter();
        using var error = new StringWriter();
        string[] args = ["create", org.ToString(), Guid.NewGuid().ToString(), "east", "East"];
        Assert.Equal(1, await TenantRegistryCommand.RunAsync(args, configuration, output, error, TestToken));
        Assert.Empty(output.ToString());
        Assert.Contains("TenantRegistryOperator", error.ToString());
        configuration["ConnectionStrings:TenantRegistryOperator"] = fixture.ConnectionString;
        Assert.Equal(0, await TenantRegistryCommand.RunAsync(args, configuration, output, error, TestToken));
        using var receipt = JsonDocument.Parse(output.ToString());
        Assert.Equal("PENDING", receipt.RootElement.GetProperty("State").GetString());
        Assert.Equal(6, receipt.RootElement.EnumerateObject().Count());
        Assert.DoesNotContain(fixture.DatabaseName, output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvalidRequestsAndIneligibleLifecycleStatesDoNotWriteAudit()
    {
        await using var fixture = new ApiFixture();
        await fixture.InitializeAsync();
        await using var control = await OpenAsync(fixture.ConnectionString);
        var organization = await CreateOrganizationAsync(control);
        var registry = new TenantRegistry(fixture.ConnectionString);
        var operation = Guid.NewGuid();

        foreach (var code in new[] { "", "padded ", new string('x', 65) })
            Assert.Equal("InvalidRegistryCommand", (await Assert.ThrowsAsync<TenantRegistryException>(() =>
                registry.CreateAsync(organization, operation, code, "Valid name", TestToken))).Code);
        Assert.Equal("RegistryNotFound", (await Assert.ThrowsAsync<TenantRegistryException>(() =>
            registry.CreateAsync(Guid.NewGuid(), operation, "store", "Valid name", TestToken))).Code);
        Assert.Equal(0, SqlMapper.Query<int>(control, "SELECT COUNT(*) FROM platform.TenantRegistryAudit").Single());
        var created = await registry.CreateAsync(organization, operation, "store", "Valid name", TestToken);
        await ExecuteAsync(control, "UPDATE platform.Organizations SET State = 'SUSPENDED' WHERE OrganizationId = @Org",
            ("@Org", organization));
        Assert.Equal(created, await registry.CreateAsync(organization, operation, "store", "Valid name", TestToken));
        Assert.Equal("RegistryConflict", (await Assert.ThrowsAsync<TenantRegistryException>(() =>
            registry.CreateAsync(organization, Guid.NewGuid(), "new-store", "New store", TestToken))).Code);
        foreach (var state in new[] { "PROVISIONING", "FAILED", "DECOMMISSIONED" })
        {
            await ExecuteAsync(control, "UPDATE platform.Tenants SET State = @State WHERE TenantId = @Tenant",
                ("@State", state), ("@Tenant", created.TenantId));
            Assert.Equal("RegistryConflict", (await Assert.ThrowsAsync<TenantRegistryException>(() =>
                registry.SuspendAsync(organization, Guid.NewGuid(), created.TenantId, TestToken))).Code);
        }
        Assert.Equal(1, SqlMapper.Query<int>(control, "SELECT COUNT(*) FROM platform.TenantRegistryAudit").Single());
        Assert.Equal(1, SqlMapper.Query<int>(control, "SELECT COUNT(*) FROM platform.Tenants").Single());
    }

    [Fact]
    public async Task InvalidTenantLabelsAreRejectedByCommandAndTableWithoutWritingReceipts()
    {
        await using var fixture = new ApiFixture();
        await fixture.InitializeAsync();
        await using var control = await OpenAsync(fixture.ConnectionString);
        var organization = await CreateOrganizationAsync(control);
        var registry = new TenantRegistry(fixture.ConnectionString);
        var operation = Guid.NewGuid();
        const string insert = """
            INSERT platform.Tenants (TenantId, OrganizationId, Code, DisplayName)
            VALUES (NEWID(), @Org, @Code, @Name);
            """;

        (string Code, string Name)[] invalid =
        [
            ("\t", "Valid name"), ("\r\n", "Valid name"), ("\testore", "Valid name"),
            ("store\t", "Valid name"), ("st\0ore", "Valid name"), ("store room", "Valid name"),
            ("stóre", "Valid name"), ("-store", "Valid name"), ("store-", "Valid name"),
            ("store--room", "Valid name"), ("store", "\n"), ("store", "\tStore"),
            ("store", "Store\r"), ("store", "Store\0Room"), ("store", "Store\u0085Room"), ("store", "Store\u2028Room"),
            ("store", " \u00A0\u2003\u3000"), ("store", "\u200B\uFEFF")
        ];
        foreach (var (code, name) in invalid)
        {
            Assert.Equal("InvalidRegistryCommand", (await Assert.ThrowsAsync<TenantRegistryException>(() =>
                registry.CreateAsync(organization, operation, code, name, TestToken))).Code);
            Assert.Equal(547, (await Assert.ThrowsAsync<SqlException>(() =>
                ExecuteAsync(control, insert, ("@Org", organization), ("@Code", code), ("@Name", name)))).Number);
        }
        Assert.Equal(0, SqlMapper.Query<int>(control, "SELECT COUNT(*) FROM platform.Tenants").Single());
        Assert.Equal(0, SqlMapper.Query<int>(control, "SELECT COUNT(*) FROM platform.TenantRegistryAudit").Single());

        var created = await registry.CreateAsync(organization, operation, "North-2", "Kho Hà Nội 🏬", TestToken);
        Assert.Equal("PENDING", created.State);
        Assert.Equal("North-2", SqlMapper.Query<string>(control, "SELECT Code FROM platform.Tenants").Single());
        Assert.Equal("Kho Hà Nội 🏬", SqlMapper.Query<string>(control, "SELECT DisplayName FROM platform.Tenants").Single());
        Assert.Equal(547, (await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(control,
            "UPDATE platform.Tenants SET DisplayName = NCHAR(9) WHERE TenantId = @Tenant",
            ("@Tenant", created.TenantId)))).Number);
    }

    [Fact]
    public async Task UpgradeRejectsExistingInvalidTenantLabelsWithoutRewritingData()
    {
        await using var fixture = new Mt01aFixture();
        await fixture.InitializeAsync();
        await using var control = await OpenAsync(fixture.ConnectionString);
        var organization = await CreateOrganizationAsync(control);
        await ExecuteAsync(control, """
            INSERT platform.Tenants (TenantId, OrganizationId, Code, DisplayName)
            VALUES (NEWID(), @Org, NCHAR(9), N'Existing tenant');
            """, ("@Org", organization));

        var error = Assert.ThrowsAny<Exception>(() => BootstrapMigrations.Apply(fixture.Host.Services));
        Assert.Contains("CK_PlatformTenants_RegistryLabels", error.ToString(), StringComparison.Ordinal);
        Assert.Equal(9, SqlMapper.Query<int>(control, "SELECT UNICODE(Code) FROM platform.Tenants").Single());
        Assert.Equal(0, SqlMapper.Query<int>(control, "SELECT COUNT(*) FROM VersionInfo WHERE Version = 20261206150000").Single());
        Assert.Null(SqlMapper.Query<int?>(control, "SELECT OBJECT_ID(N'platform.TenantRegistryAudit')").Single());
        Assert.Null(SqlMapper.Query<int?>(control, "SELECT OBJECT_ID(N'platform.AreTenantLabelsValid')").Single());
    }

    [Fact]
    public async Task UpgradeFromMt01aPreservesExistingTenantAndRepeatedMigrationPreservesReceipt()
    {
        await using var fixture = new Mt01aFixture();
        await fixture.InitializeAsync();
        await using var control = await OpenAsync(fixture.ConnectionString);
        var org = await CreateOrganizationAsync(control);
        var tenant = Guid.NewGuid();
        await ExecuteAsync(control, """
            INSERT platform.Tenants (TenantId, OrganizationId, Code, DisplayName, State, ConnectionKey, SecurityRevision)
            VALUES (@Tenant, @Org, N'existing', N'Existing tenant', 'ACTIVE', N'opaque-existing', 7);
            """, ("@Tenant", tenant), ("@Org", org));
        Assert.Null(SqlMapper.Query<int?>(control, "SELECT OBJECT_ID(N'platform.TenantRegistryAudit')").Single());
        BootstrapMigrations.Apply(fixture.Host.Services);
        var registry = new TenantRegistry(fixture.ConnectionString);
        var operation = Guid.NewGuid();
        var receipt = await registry.SuspendAsync(org, operation, tenant, TestToken);
        Assert.Equal(("SUSPENDED", 8L), (receipt.State, receipt.SecurityRevision));
        BootstrapMigrations.Apply(fixture.Host.Services);
        Assert.Equal(receipt, await registry.SuspendAsync(org, operation, tenant, TestToken));
        Assert.Equal("opaque-existing", SqlMapper.Query<string>(control, "SELECT ConnectionKey FROM platform.Tenants").Single());
        Assert.Equal(1, SqlMapper.Query<int>(control, "SELECT COUNT(*) FROM VersionInfo WHERE Version = 20261206150000").Single());
        Assert.Equal(1, SqlMapper.Query<int>(control, "SELECT COUNT(*) FROM platform.TenantRegistryAudit").Single());
    }

    private sealed class Mt01aFixture : ApiFixture
    {
        protected override long? BusinessMigrationVersion => 20261206140000;
    }

    private static async Task<Guid> CreateOrganizationAsync(SqlConnection connection)
    {
        var id = Guid.NewGuid();
        await ExecuteAsync(connection, """
            INSERT platform.Organizations (OrganizationId, Code, DisplayName) VALUES (@Id, @Code, N'Synthetic');
            """, ("@Id", id), ("@Code", id.ToString("N")));
        return id;
    }

    private static async Task<SqlConnection> OpenAsync(string connectionString)
    {
        var connection = new SqlConnection(connectionString);
        try
        {
            await connection.OpenAsync(TestToken);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private static async Task ExecuteAsync(SqlConnection connection, string sql, params (string Name, object Value)[] parameters)
    {
        using var command = connection.CreateCommand();
        command.CommandType = CommandType.Text;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
        await command.ExecuteNonQueryAsync(TestToken);
    }
}
