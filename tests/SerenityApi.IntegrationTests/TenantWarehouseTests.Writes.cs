using Microsoft.Data.SqlClient;
using Serenity.Data;
using System.Net;
using System.Text.Json;
using Xunit;
using static SerenityApi.IntegrationTests.AuthenticationProofTests;
using static SerenityApi.IntegrationTests.TenantAclTests;

namespace SerenityApi.IntegrationTests;

public sealed partial class TenantWarehouseTests
{
    private const string WriteScope = "warehouse.read warehouse.write";

    [Fact]
    public async Task WriteRoutesUseOnlyTheBearerTenantAndAuditAllCommittedChanges()
    {
        await using var fixture = new TenantWarehouseFixture();
        await fixture.InitializeAsync();
        var (a, b) = (fixture.Pair.Tenants[0], fixture.Pair.Tenants[1]);
        var writer = await CreateUser(fixture, "warehouse-tenant-writer", allowRead: false);
        var owner = await CreateUser(fixture, "warehouse-other-owner", allowRead: false);
        await using var control = await fixture.OpenControlAsync(Cancellation);
        PermitWriter(control, a, writer.Id);
        AddMembership(control, a.TenantId, owner.Id);
        AddMembership(control, b.TenantId, writer.Id);
        GrantDirect(control, b.TenantId, writer.Id, "Warehouse:Read");
        GrantDirect(control, b.TenantId, writer.Id, "Warehouse:Create");

        var id = Guid.NewGuid();
        var onlyB = Guid.NewGuid();
        var otherOwned = Guid.NewGuid();
        await fixture.SeedAsync(a, id, "SAME", "Original A", writer.Id, Cancellation);
        await fixture.SeedAsync(b, id, "SAME", "Original B", writer.Id, Cancellation);
        await fixture.SeedAsync(b, onlyB, "ONLYB", "Only B", writer.Id, Cancellation);
        await fixture.SeedAsync(a, otherOwned, "OTHER", "Other owner", owner.Id, Cancellation);
        await using var dbA = await fixture.OpenTenantAsync(a, Cancellation);
        await using var dbB = await fixture.OpenTenantAsync(b, Cancellation);
        var originalA = WarehouseState(dbA, id);
        var originalB = WarehouseState(dbB, id);

        using var apiA = fixture.CreateClient();
        using var apiB = fixture.CreateClient();
        using var readOnly = fixture.CreateClient();
        var tokenA = await AccessAsync(apiA, writer, a.TenantId, WriteScope);
        var tokenB = await AccessAsync(apiB, writer, b.TenantId, WriteScope);
        var read = await AccessAsync(readOnly, writer, a.TenantId, "warehouse.read");
        using var missingScope = await PostAsync(readOnly, read, "Create", new { Entity = new { Code = "DENIED", Name = "No scope" } });
        Assert.Equal(HttpStatusCode.Forbidden, missingScope.StatusCode);
        fixture.Settings[$"MultiTenancy:Databases:{b.ConnectionKey}"] = fixture.Pair.For(a);
        try
        {
            using var missingGrant = await PostAsync(apiB, tokenB, "Update",
                new { EntityId = id, originalB.Version, Entity = new { Name = "No grant" } });
            Assert.Equal(HttpStatusCode.Forbidden, missingGrant.StatusCode);
        }
        finally
        {
            fixture.Settings[$"MultiTenancy:Databases:{b.ConnectionKey}"] = fixture.Pair.For(b);
        }

        using var bodyForgery = await PostAsync(apiA, tokenA, "Create",
            new { Entity = new { Code = "BAD", Name = "Wrong tenant", TenantId = b.TenantId } });
        Assert.Equal(HttpStatusCode.BadRequest, bodyForgery.StatusCode);
        using var crossId = await PostAsync(apiA, tokenA, "Delete", new { EntityId = onlyB, Version = WarehouseState(dbB, onlyB).Version });
        Assert.Equal(HttpStatusCode.NotFound, crossId.StatusCode);
        using var crossVersion = await PostAsync(apiA, tokenA, "Update",
            new { EntityId = id, originalB.Version, Entity = new { Name = "Wrong version" } }, b.TenantId);
        await AssertCodeAsync(crossVersion, HttpStatusCode.Conflict, "WarehouseVersionConflict");
        var privateRow = WarehouseState(dbA, otherOwned);
        using var privateUpdate = await PostAsync(apiA, tokenA, "Update",
            new { EntityId = otherOwned, privateRow.Version, Entity = new { Name = "Wrong owner" } });
        using var privateDelete = await PostAsync(apiA, tokenA, "Delete", new { EntityId = otherOwned, privateRow.Version });
        Assert.Equal(HttpStatusCode.NotFound, privateUpdate.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, privateDelete.StatusCode);
        Assert.Equal(privateRow, WarehouseState(dbA, otherOwned));

        using var createA = await PostAsync(apiA, tokenA, "Create", new { Entity = new { Code = "NEW", Name = "New A" } }, b.TenantId);
        using var createB = await PostAsync(apiB, tokenB, "Create", new { Entity = new { Code = "NEW", Name = "New B" } }, a.TenantId);
        using var createdA = await ReadAsync(createA);
        using var createdB = await ReadAsync(createB);
        var createdIdA = createdA.RootElement.GetProperty("EntityId").GetGuid();
        var createdIdB = createdB.RootElement.GetProperty("EntityId").GetGuid();
        Assert.Equal("New A", WarehouseState(dbA, createdIdA).Name);
        Assert.Equal("New B", WarehouseState(dbB, createdIdB).Name);

        using var edited = await PostAsync(apiA, tokenA, "Update",
            new { EntityId = id, originalA.Version, Entity = new { Name = "Edited A" } }, b.TenantId);
        using var updateResult = await ReadAsync(edited);
        var updated = WarehouseState(dbA, id);
        Assert.NotEqual(originalA.Version, updated.Version);
        Assert.Equal(updateResult.RootElement.GetProperty("Version").GetGuid(), updated.Version);
        Assert.Equal(writer.Id, updated.UpdatedByUserId);
        Assert.Equal(originalB, WarehouseState(dbB, id));

        using var deleted = await PostAsync(apiA, tokenA, "Delete", new { EntityId = id, updated.Version }, b.TenantId);
        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        Assert.Equal(0, SqlMapper.Query<int>(dbA, "SELECT COUNT(*) FROM dbo.Warehouses WHERE WarehouseId = @id", new { id }).Single());
        Assert.Equal(originalB, WarehouseState(dbB, id));
        Assert.Equal("Only B", WarehouseState(dbB, onlyB).Name);
        var auditA = Audit(dbA);
        Assert.Equal(new[] { "Create", "Update", "Delete" }, auditA.Select(item => item.Operation));
        Assert.All(auditA, item =>
        {
            Assert.Equal(a.TenantId, item.TenantId);
            Assert.Equal(a.OrganizationId, item.OrganizationId);
            Assert.Equal(writer.Id, item.ActorUserId);
            Assert.Equal(writer.Id, item.OwnerUserId);
            Assert.Equal("sapi-proof", item.ClientId);
            Assert.False(string.IsNullOrWhiteSpace(item.CorrelationId));
        });
        Assert.Equal((id, originalA.Version, updated.Version),
            (auditA[1].WarehouseId, auditA[1].PreviousVersion!.Value, auditA[1].ResultVersion!.Value));
        Assert.Equal((id, updated.Version), (auditA[2].WarehouseId, auditA[2].PreviousVersion!.Value));
        Assert.Null(auditA[2].ResultVersion);
        var auditB = Assert.Single(Audit(dbB));
        Assert.Equal((b.TenantId, b.OrganizationId, createdIdB, "Create"),
            (auditB.TenantId, auditB.OrganizationId, auditB.WarehouseId, auditB.Operation));
    }

    [Fact]
    public async Task CompetingWritersAndAuditFailureKeepChangesAtomicInTheBoundCatalog()
    {
        await using var fixture = new TenantWarehouseFixture();
        await fixture.InitializeAsync();
        var (a, b) = (fixture.Pair.Tenants[0], fixture.Pair.Tenants[1]);
        var writer = await CreateUser(fixture, "warehouse-tenant-race", allowRead: false);
        await using var control = await fixture.OpenControlAsync(Cancellation);
        PermitWriter(control, a, writer.Id);
        var id = Guid.NewGuid();
        await fixture.SeedAsync(a, id, "SAME", "Initial A", null, Cancellation);
        await fixture.SeedAsync(b, id, "SAME", "Initial B", null, Cancellation);
        await using var dbA = await fixture.OpenTenantAsync(a, Cancellation);
        await using var dbB = await fixture.OpenTenantAsync(b, Cancellation);
        var originalA = WarehouseState(dbA, id);
        var originalB = WarehouseState(dbB, id);
        using var api = fixture.CreateClient();
        var token = await AccessAsync(api, writer, a.TenantId, WriteScope);

        await using var gate = (SqlTransaction)await dbA.BeginTransactionAsync(Cancellation);
        using var hold = dbA.CreateCommand();
        hold.Transaction = gate;
        hold.CommandText = "SELECT Version FROM dbo.Warehouses WITH (XLOCK, HOLDLOCK) WHERE WarehouseId = @id";
        hold.Parameters.AddWithValue("@id", id);
        await hold.ExecuteScalarAsync(Cancellation);
        var first = PostAsync(api, token, "Update", new { EntityId = id, originalA.Version, Entity = new { Name = "First" } });
        var second = PostAsync(api, token, "Update", new { EntityId = id, originalA.Version, Entity = new { Name = "Second" } });
        using var overlap = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        overlap.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            using var observe = dbA.CreateCommand();
            observe.Transaction = gate;
            observe.CommandText = """
                SELECT COUNT(*) FROM sys.dm_tran_locks
                WHERE resource_database_id = DB_ID() AND resource_type = 'KEY' AND request_status = 'WAIT'
                """;
            while ((int)(await observe.ExecuteScalarAsync(overlap.Token))! < 2)
                await Task.Delay(25, overlap.Token);
        }
        finally
        {
            await gate.RollbackAsync(CancellationToken.None);
        }

        using var one = await first;
        using var two = await second;
        var winner = Assert.Single(new[] { one, two }, response => response.StatusCode == HttpStatusCode.OK);
        var loser = ReferenceEquals(winner, one) ? two : one;
        await AssertCodeAsync(loser, HttpStatusCode.Conflict, "WarehouseVersionConflict");
        var committed = WarehouseState(dbA, id);
        Assert.Equal(ReferenceEquals(winner, one) ? "First" : "Second", committed.Name);
        Assert.Equal(committed.Version, Assert.Single(Audit(dbA)).ResultVersion);

        SqlMapper.Execute(dbA, """
            CREATE TRIGGER dbo.WarehouseAuditTestFailure ON dbo.WarehouseMutationAudit AFTER INSERT AS
            BEGIN
                ROLLBACK TRANSACTION;
            END;
            """);
        try
        {
            using var failed = await PostAsync(api, token, "Update",
                new { EntityId = id, committed.Version, Entity = new { Name = "Must roll back" } });
            Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
            Assert.Equal(committed, WarehouseState(dbA, id));
            Assert.Single(Audit(dbA));
        }
        finally
        {
            SqlMapper.Execute(dbA, "DROP TRIGGER dbo.WarehouseAuditTestFailure");
        }

        using var recovered = await PostAsync(api, token, "Update",
            new { EntityId = id, committed.Version, Entity = new { Name = "Explicit recovery" } });
        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
        Assert.Equal("Explicit recovery", WarehouseState(dbA, id).Name);
        Assert.Equal(2, Audit(dbA).Length);
        Assert.Equal(originalB, WarehouseState(dbB, id));
        Assert.Empty(Audit(dbB));
    }

    [Fact]
    public async Task PermissionRevocationSerializesWithAnAuthorizedTenantWarehouseCommit()
    {
        await using var fixture = new TenantWarehouseFixture();
        await fixture.InitializeAsync();
        var (a, b) = (fixture.Pair.Tenants[0], fixture.Pair.Tenants[1]);
        var writer = await CreateUser(fixture, "warehouse-revocation", allowRead: false);
        await using var control = await fixture.OpenControlAsync(Cancellation);
        PermitWriter(control, a, writer.Id);
        var id = Guid.NewGuid();
        await fixture.SeedAsync(a, id, "SAME", "Initial A", null, Cancellation);
        await fixture.SeedAsync(b, id, "SAME", "Initial B", null, Cancellation);
        await using var dbA = await fixture.OpenTenantAsync(a, Cancellation);
        await using var dbB = await fixture.OpenTenantAsync(b, Cancellation);
        using var api = fixture.CreateClient();
        var token = await AccessAsync(api, writer, a.TenantId, WriteScope);
        var original = WarehouseState(dbA, id);

        await using var gate = (SqlTransaction)await dbA.BeginTransactionAsync(Cancellation);
        using var hold = dbA.CreateCommand();
        hold.Transaction = gate;
        hold.CommandText = "SELECT Version FROM dbo.Warehouses WITH (XLOCK, HOLDLOCK) WHERE WarehouseId = @id";
        hold.Parameters.AddWithValue("@id", id);
        await hold.ExecuteScalarAsync(Cancellation);
        var request = PostAsync(api, token, "Update", new { EntityId = id, original.Version, Entity = new { Name = "Authorized" } });
        using var overlap = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        overlap.CancelAfter(TimeSpan.FromSeconds(4));
        Task<int>? revoked = null;
        try
        {
            using var observeTenant = dbA.CreateCommand();
            observeTenant.Transaction = gate;
            observeTenant.CommandText = """
                SELECT COUNT(*) FROM sys.dm_tran_locks
                WHERE resource_database_id = DB_ID() AND resource_type = 'KEY' AND request_status = 'WAIT'
                """;
            await WaitForSqlLockAsync(observeTenant, minimum: 1, overlap.Token);

            using var revoke = control.CreateCommand();
            revoke.CommandText = """
                DELETE platform.TenantUserPermissions WHERE TenantId = @tenant AND UserId = @user
                    AND PermissionKey = 'Warehouse:Update'
                """;
            revoke.Parameters.AddWithValue("@tenant", a.TenantId);
            revoke.Parameters.AddWithValue("@user", writer.Id);
            await using var observerControl = await fixture.OpenControlAsync(overlap.Token);
            using var observeControl = observerControl.CreateCommand();
            observeControl.CommandText = """
                SELECT COUNT(*) FROM sys.dm_exec_requests
                WHERE session_id = @session AND blocking_session_id > 0 AND wait_type LIKE 'LCK[_]M[_]%'
                """;
            observeControl.Parameters.AddWithValue("@session", control.ServerProcessId);
            revoked = revoke.ExecuteNonQueryAsync(Cancellation);
            try
            {
                await WaitForSqlLockAsync(observeControl, minimum: 1, overlap.Token);
            }
            finally
            {
                await gate.RollbackAsync(CancellationToken.None);
                Assert.Equal(1, await revoked);
            }
        }
        finally
        {
            if (revoked is null)
                await gate.RollbackAsync(CancellationToken.None);
        }
        using var completed = await request;
        Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
        var current = WarehouseState(dbA, id);
        Assert.Equal("Authorized", current.Name);
        using var forbidden = await PostAsync(api, token, "Update",
            new { EntityId = id, current.Version, Entity = new { Name = "Revoked" } });
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Single(Audit(dbA));
        Assert.Equal("Initial B", WarehouseState(dbB, id).Name);
        Assert.Empty(Audit(dbB));
    }

    [Fact]
    public async Task DurableWarehouseFenceRejectsRevocationOnlyInItsScope()
    {
        await using var fixture = new TenantWarehouseFixture();
        await fixture.InitializeAsync();
        var (a, b) = (fixture.Pair.Tenants[0], fixture.Pair.Tenants[1]);
        var writer = await CreateUser(fixture, "warehouse-durable-fence", allowRead: false);
        await using var control = await fixture.OpenControlAsync(Cancellation);
        PermitWriter(control, a, writer.Id);
        PermitWriter(control, b, writer.Id);
        using var api = fixture.CreateClient();
        var bearer = await AccessAsync(api, writer, a.TenantId, WriteScope);
        var fence = Guid.NewGuid();
        var parameters = new { Fence = fence, A = a.TenantId, B = b.TenantId, User = writer.Id };
        // The INSERT auto-commits. No live authority transaction protects the fenced user.
        Assert.Equal(1, SqlMapper.Execute(control, """
            INSERT platform.WarehouseWriteFences
                (FenceId, TenantId, OrganizationId, UserId, ClientId, FamilyId, AuthorizationId, CorrelationId)
            SELECT @Fence, @A, tenant.OrganizationId, @User, family.ClientId, family.Id, family.AuthorizationId, 'durable-test'
            FROM auth.TokenFamilies AS family
            JOIN platform.Tenants AS tenant ON tenant.TenantId = family.TenantId
            WHERE family.TenantId = @A AND family.Subject = CONVERT(nvarchar(50), @User)
            """, parameters));

        var blocked = Assert.Throws<SqlException>(() => SqlMapper.Execute(control, """
            DELETE platform.TenantUserPermissions WHERE TenantId = @A AND UserId = @User
                AND PermissionKey = 'Warehouse:Create'
            """, parameters));
        Assert.Equal(51068, blocked.Number);
        Assert.Equal(1, SqlMapper.Execute(control, """
            DELETE platform.TenantUserPermissions WHERE TenantId = @B AND UserId = @User
                AND PermissionKey = 'Warehouse:Create'
            """, parameters));
        var credentialBlocked = Assert.Throws<SqlException>(() => SqlMapper.Execute(control, """
            UPDATE auth.TokenFamilies SET RevokedAt = SYSUTCDATETIME() WHERE TenantId = @A
                AND Subject = CONVERT(nvarchar(50), @User)
            """, parameters));
        Assert.Equal(51068, credentialBlocked.Number);

        Assert.Equal(1, SqlMapper.Execute(control, "DELETE platform.WarehouseWriteFences WHERE FenceId = @Fence", parameters));
        Assert.Equal(1, SqlMapper.Execute(control, """
            DELETE platform.TenantUserPermissions WHERE TenantId = @A AND UserId = @User
                AND PermissionKey = 'Warehouse:Create'
            """, parameters));
        using var denied = await PostAsync(api, bearer, "Create", new { Entity = new { Code = "DENIED", Name = "Denied" } });
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        await using var dbA = await fixture.OpenTenantAsync(a, Cancellation);
        await using var dbB = await fixture.OpenTenantAsync(b, Cancellation);
        Assert.Empty(Audit(dbA));
        Assert.Empty(Audit(dbB));
        Assert.Equal(0, SqlMapper.Query<int>(control, "SELECT COUNT(*) FROM platform.WarehouseWriteFences").Single());
    }

    private static async Task WaitForSqlLockAsync(SqlCommand command, int minimum, CancellationToken cancellation)
    {
        while ((int)(await command.ExecuteScalarAsync(cancellation))! < minimum)
            await Task.Delay(25, cancellation);
    }

    private static void PermitWriter(SqlConnection control, TenantTestDatabase tenant, int userId)
    {
        AddMembership(control, tenant.TenantId, userId);
        foreach (var key in new[] { "Warehouse:Read", "Warehouse:Create", "Warehouse:Update", "Warehouse:Delete" })
            GrantDirect(control, tenant.TenantId, userId, key);
    }

    private static WarehouseSnapshot WarehouseState(SqlConnection sql, Guid id) => SqlMapper.Query<WarehouseSnapshot>(sql,
        "SELECT Name, Version, UpdatedByUserId FROM dbo.Warehouses WHERE WarehouseId = @id", new { id }).Single();

    private static AuditSnapshot[] Audit(SqlConnection sql) => SqlMapper.Query<AuditSnapshot>(sql, """
        SELECT TenantId, OrganizationId, WarehouseId, Operation, ActorUserId, OwnerUserId, ClientId, CorrelationId, PreviousVersion, ResultVersion
        FROM dbo.WarehouseMutationAudit ORDER BY AuditId
        """).ToArray();

    private static async Task AssertCodeAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Cancellation));
        Assert.Equal(code, body.RootElement.GetProperty("Error").GetProperty("Code").GetString());
    }

    private sealed record WarehouseSnapshot(string Name, Guid Version, int? UpdatedByUserId);
    private sealed record AuditSnapshot(Guid TenantId, Guid OrganizationId, Guid WarehouseId, string Operation, int ActorUserId,
        int? OwnerUserId, string ClientId, string CorrelationId, Guid? PreviousVersion, Guid? ResultVersion);
}
