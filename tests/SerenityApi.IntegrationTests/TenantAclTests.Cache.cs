using Microsoft.Data.SqlClient;
using Microsoft.AspNetCore.WebUtilities;
using Serenity.Data;
using System.Net;
using System.Text.Json;
using Xunit;
using static SerenityApi.IntegrationTests.AuthenticationProofTests;

namespace SerenityApi.IntegrationTests;

public sealed partial class TenantAclTests
{
    [Fact]
    public async Task GrantRevokeCacheLookupReferenceAndAuditStayTenantBound()
    {
        await using var fixture = new TenantAuthenticationFixture();
        await fixture.InitializeAsync();
        await using var pair = new TenantTestDatabases(fixture.ConnectionString);
        await pair.InitializeAsync();
        await using var control = new SqlConnection(fixture.ConnectionString);
        await control.OpenAsync(Cancellation);
        var a = pair.Tenants[0];
        var b = pair.Tenants[1];
        var admin = await CreateUser(fixture, "admin-cache", allowRead: false);
        var member = await CreateUser(fixture, "member-cache", allowRead: false);
        foreach (var tenant in pair.Tenants)
        {
            AddMembership(control, tenant.TenantId, admin.Id);
            AddMembership(control, tenant.TenantId, member.Id);
            AllowClient(control, tenant.TenantId);
            GrantDirect(control, tenant.TenantId, admin.Id, "TenantAdministration:Manage");
            GrantDirect(control, tenant.TenantId, admin.Id, "Warehouse:Read");
        }
        var roleA = CreateRole(control, a.TenantId, "Private Role A");
        var roleB = CreateRole(control, b.TenantId, "Private Role B");
        SqlMapper.Execute(control, "INSERT platform.TenantUserRoles (TenantId, UserId, RoleId) VALUES (@TenantId, @Id, @roleA)",
            new { a.TenantId, member.Id, roleA });
        GrantDirect(control, b.TenantId, member.Id, "Warehouse:Read");

        using var adminA = fixture.CreateClient();
        using var adminB = fixture.CreateClient();
        using var memberA = fixture.CreateClient();
        using var memberB = fixture.CreateClient();
        var tokenA = await AccessAsync(adminA, admin, a.TenantId);
        var tokenB = await AccessAsync(adminB, admin, b.TenantId);
        var userA = await AccessAsync(memberA, member, a.TenantId);
        var userB = await AccessAsync(memberB, member, b.TenantId);
        Assert.Empty(await ReadPermissionsAsync(memberA, userA, b.TenantId));
        Assert.Equal(new[] { "Warehouse:Read" }, await ReadPermissionsAsync(memberB, userB, a.TenantId));

        using var lookup = await GetAsync(adminA, tokenA, "Roles/Lookup?search=Private");
        Assert.Equal("Private Role A", Assert.Single(lookup.RootElement.GetProperty("Data").GetProperty("Entities")
            .EnumerateArray()).GetProperty("RoleName").GetString());
        using var reference = await GetAsync(adminA, tokenA, "Roles/Reference");
        var known = reference.RootElement.GetProperty("Data").GetProperty("Revision").GetString()!;
        using var repeated = await GetAsync(adminA, tokenA, "Roles/Reference?knownRevision=" + Uri.EscapeDataString(known));
        Assert.True(repeated.RootElement.GetProperty("Data").GetProperty("Unchanged").GetBoolean());
        using var other = await GetAsync(adminB, tokenB, "Roles/Reference?knownRevision=" + Uri.EscapeDataString(known));
        var otherData = other.RootElement.GetProperty("Data");
        Assert.False(otherData.GetProperty("Unchanged").GetBoolean());
        Assert.Equal("Private Role B", Assert.Single(otherData.GetProperty("Entities").EnumerateArray()).GetProperty("RoleName").GetString());
        using var tree = await GetAsync(adminA, tokenA, "Permissions/Tree");
        var leaves = tree.RootElement.GetProperty("Data").GetProperty("Roots").EnumerateArray()
            .SelectMany(node => node.GetProperty("Children").EnumerateArray()).ToDictionary(node => node.GetProperty("Key").GetString()!);
        Assert.True(leaves["Warehouse:Read"].GetProperty("CanGrant").GetBoolean());
        Assert.False(leaves["Warehouse:Create"].GetProperty("CanGrant").GetBoolean());
        Assert.False(leaves["TenantAdministration:Manage"].GetProperty("CanGrant").GetBoolean());
        Assert.DoesNotContain("Administration:Credentials", leaves.Keys);

        var revision = ReadRevision(control, a.TenantId);
        using var forgedRole = await SendAsync(adminA, tokenA, $"{Prefix}/Roles/{roleB}/Permissions", HttpMethod.Post,
            new { ExpectedRevision = revision, PermissionKey = "Warehouse:Read", Effect = "Grant" });
        Assert.Equal(HttpStatusCode.NotFound, forgedRole.StatusCode);
        using var granted = await SendAsync(adminA, tokenA, $"{Prefix}/Roles/{roleA}/Permissions", HttpMethod.Post,
            new { ExpectedRevision = revision, PermissionKey = "Warehouse:Read", Effect = "Grant" });
        Assert.Equal(HttpStatusCode.OK, granted.StatusCode);
        Assert.Equal(new[] { "Warehouse:Read" }, await ReadPermissionsAsync(memberA, userA, b.TenantId));

        using var denied = await SendAsync(adminA, tokenA, $"{Prefix}/Members/{member.Id}/Permissions", HttpMethod.Post,
            new { ExpectedRevision = ReadRevision(control, a.TenantId), PermissionKey = "Warehouse:Read", Effect = "Deny" });
        Assert.Equal(HttpStatusCode.OK, denied.StatusCode);
        Assert.Empty(await ReadPermissionsAsync(memberA, userA, b.TenantId));
        Assert.Equal(new[] { "Warehouse:Read" }, await ReadPermissionsAsync(memberB, userB, a.TenantId));

        // Hold the epoch row until both HTTP requests are waiting on the same SQL key lock.
        revision = ReadRevision(control, a.TenantId);
        await using var gate = (SqlTransaction)await control.BeginTransactionAsync(Cancellation);
        using var lockCommand = control.CreateCommand();
        lockCommand.Transaction = gate;
        lockCommand.CommandText = "SELECT Revision FROM platform.TenantAclVersions WITH (XLOCK, HOLDLOCK) WHERE TenantId = @tenant";
        lockCommand.Parameters.AddWithValue("@tenant", a.TenantId);
        await lockCommand.ExecuteScalarAsync(Cancellation);
        var first = SendAsync(adminA, tokenA, $"{Prefix}/Roles/{roleA}/Update", HttpMethod.Post,
            new { ExpectedRevision = revision, Name = "First" });
        var second = SendAsync(adminA, tokenA, $"{Prefix}/Roles/{roleA}/Update", HttpMethod.Post,
            new { ExpectedRevision = revision, Name = "Second" });
        using var overlap = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        overlap.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            using var observe = control.CreateCommand();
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
        Assert.Equal(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict }, new[] { one.StatusCode, two.StatusCode }.Order().ToArray());
        using var refreshed = await GetAsync(adminA, tokenA, "Roles/Reference?knownRevision=" + Uri.EscapeDataString(known));
        Assert.False(refreshed.RootElement.GetProperty("Data").GetProperty("Unchanged").GetBoolean());

        using var removeDeny = await SendAsync(adminA, tokenA, $"{Prefix}/Members/{member.Id}/Permissions", HttpMethod.Post,
            new { ExpectedRevision = ReadRevision(control, a.TenantId), PermissionKey = "Warehouse:Read", Effect = "Remove" });
        Assert.Equal(HttpStatusCode.OK, removeDeny.StatusCode);
        Assert.Equal(new[] { "Warehouse:Read" }, await ReadPermissionsAsync(memberA, userA, b.TenantId));

        using var revoked = await SendAsync(adminA, tokenA, $"{Prefix}/Roles/{roleA}/Permissions", HttpMethod.Post,
            new { ExpectedRevision = ReadRevision(control, a.TenantId), PermissionKey = "Warehouse:Read", Effect = "Remove" });
        Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);
        Assert.Empty(await ReadPermissionsAsync(memberA, userA, b.TenantId));
        Assert.Equal(new[] { "Warehouse:Read" }, await ReadPermissionsAsync(memberB, userB, a.TenantId));
        Assert.Equal(new[] { "RolePermission", "UserPermission", "UpdateRole", "UserPermission", "RolePermission" },
            SqlMapper.Query<string>(control, """
                SELECT Operation FROM platform.TenantAclAudit WHERE TenantId = @TenantId AND ActorUserId = @Id ORDER BY AuditId
                """, new { a.TenantId, admin.Id }).ToArray());
        Assert.Equal(0, SqlMapper.Query<int>(control, """
            SELECT COUNT(*) FROM platform.TenantAclAudit WHERE TenantId = @TenantId
            """, b).Single());
        Assert.Equal(new[] { 1, 2 }, await pair.ReadMarkersAsync());

        revision = ReadRevision(control, a.TenantId);
        using var ready = await adminA.GetAsync("/health/ready", Cancellation);
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        SqlMapper.Execute(control, "DISABLE TRIGGER platform.TenantRolePermissions_AdvanceAclVersion ON platform.TenantRolePermissions");
        try
        {
            using var unready = await adminA.GetAsync("/health/ready", Cancellation);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, unready.StatusCode);
            using var failedAudit = await SendAsync(adminA, tokenA, $"{Prefix}/Roles/{roleA}/Permissions", HttpMethod.Post,
                new { ExpectedRevision = revision, PermissionKey = "Warehouse:Read", Effect = "Grant" });
            Assert.Equal(HttpStatusCode.ServiceUnavailable, failedAudit.StatusCode);
            Assert.Equal(0, SqlMapper.Query<int>(control, """
                SELECT COUNT(*) FROM platform.TenantRolePermissions WHERE TenantId = @TenantId AND RoleId = @roleA
                """, new { a.TenantId, roleA }).Single());
        }
        finally
        {
            SqlMapper.Execute(control, "ENABLE TRIGGER platform.TenantRolePermissions_AdvanceAclVersion ON platform.TenantRolePermissions");
        }

        var family = SqlMapper.Query<Guid>(control, """
            SELECT Id FROM auth.TokenFamilies WHERE TenantId = @TenantId AND Subject = @subject
            """, new { a.TenantId, subject = admin.Id.ToString() }).Single();
        await using var revokeGate = (SqlTransaction)await control.BeginTransactionAsync(Cancellation);
        lockCommand.Transaction = revokeGate;
        await lockCommand.ExecuteScalarAsync(Cancellation);
        var queued = SendAsync(adminA, tokenA, $"{Prefix}/Roles/{roleA}/Update", HttpMethod.Post,
            new { ExpectedRevision = revision, Name = "Must Not Commit" });
        using var revokeOverlap = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        revokeOverlap.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            using var observe = control.CreateCommand();
            observe.Transaction = revokeGate;
            observe.CommandText = """
                SELECT COUNT(*) FROM sys.dm_tran_locks
                WHERE resource_database_id = DB_ID() AND resource_type = 'KEY' AND request_status = 'WAIT'
                """;
            while ((int)(await observe.ExecuteScalarAsync(revokeOverlap.Token))! < 1)
                await Task.Delay(25, revokeOverlap.Token);
            using var revoke = await SendAsync(adminA, tokenA, "/api/v1/sessions/revoke", HttpMethod.Post, new { SessionId = family });
            Assert.Equal(HttpStatusCode.OK, revoke.StatusCode);
        }
        finally
        {
            await revokeGate.RollbackAsync(CancellationToken.None);
        }
        using var rejected = await queued;
        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
        Assert.Equal(revision, ReadRevision(control, a.TenantId));

        var switchRequest = AuthorizationRequest.Create(scope: "warehouse.read administration.read administration.write");
        using var consentB = await adminA.GetAsync(QueryHelpers.AddQueryString(switchRequest.Path,
            "tenant", b.TenantId.ToString("D")), Cancellation);
        Assert.Equal(b.TenantId.ToString("D"), (await ReadForm(consentB))["tenant"]);
    }

    private static async Task<JsonDocument> GetAsync(HttpClient client, string token, string path)
    {
        using var response = await SendAsync(client, token, $"{Prefix}/{path}", HttpMethod.Get);
        return await ReadAsync(response);
    }

    private static async Task<string[]> ReadPermissionsAsync(HttpClient client, string token, Guid otherTenant)
    {
        using var response = await TenantTokenTests.MeAsync(client, token, otherTenant);
        using var profile = await ReadAsync(response);
        return profile.RootElement.GetProperty("Permissions").EnumerateArray().Select(item => item.GetString()!).ToArray();
    }
}
