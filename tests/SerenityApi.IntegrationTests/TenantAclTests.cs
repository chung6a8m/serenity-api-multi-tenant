using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.SqlClient;
using Serenity.Data;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;
using static SerenityApi.IntegrationTests.AuthenticationProofTests;

namespace SerenityApi.IntegrationTests;

[Collection("Serenity host")]
public sealed partial class TenantAclTests
{
    private const string Prefix = "/api/v1/TenantAdministration";
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AdministrationAndEffectivePermissionsAreBoundToTheBearerTenant()
    {
        await using var fixture = new TenantAuthenticationFixture();
        await fixture.InitializeAsync();
        await using var pair = new TenantTestDatabases(fixture.ConnectionString);
        await pair.InitializeAsync();
        await using var control = new SqlConnection(fixture.ConnectionString);
        await control.OpenAsync(Cancellation);
        var a = pair.Tenants[0];
        var b = pair.Tenants[1];
        var admin = await CreateUser(fixture, "admin", allowRead: true, exactUsername: true);
        var member = await CreateUser(fixture, "tenant-member-a", allowRead: false);
        var foreign = await CreateUser(fixture, "tenant-member-b", allowRead: true);
        AddMembership(control, a.TenantId, admin.Id);
        AddMembership(control, a.TenantId, member.Id);
        AddMembership(control, b.TenantId, foreign.Id);
        AllowClient(control, a.TenantId);
        AllowClient(control, b.TenantId);

        using var adminApi = fixture.CreateClient();
        var token = await AccessAsync(adminApi, admin, a.TenantId);
        using var denied = await SendAsync(adminApi, token, $"{Prefix}/Members", HttpMethod.Get);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode); // Serene's default global super-admin has no tenant ACL bypass.
        using var warehouse = await SendAsync(adminApi, token, "/api/v1/Warehouse/List", HttpMethod.Post, new { });
        Assert.Equal(HttpStatusCode.Forbidden, warehouse.StatusCode);

        GrantDirect(control, a.TenantId, admin.Id, "TenantAdministration:Manage");
        GrantDirect(control, a.TenantId, admin.Id, "Warehouse:Read");
        using var list = await SendAsync(adminApi, token, $"{Prefix}/Members", HttpMethod.Get, otherTenant: b.TenantId);
        using var members = await ReadAsync(list);
        Assert.Equal(new[] { admin.Id, member.Id }, members.RootElement.GetProperty("Data")
            .EnumerateArray().Select(item => item.GetProperty("UserId").GetInt32()).ToArray());
        var revision = members.RootElement.GetProperty("Revision").GetInt64();

        using var other = await SendAsync(adminApi, token, $"{Prefix}/Members/{foreign.Id}", HttpMethod.Get);
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
        var roleB = CreateRole(control, b.TenantId, "Reader B");
        using var foreignRole = await SendAsync(adminApi, token, $"{Prefix}/Roles/{roleB}", HttpMethod.Get);
        Assert.Equal(HttpStatusCode.NotFound, foreignRole.StatusCode);
        using var foreignUpdate = await SendAsync(adminApi, token, $"{Prefix}/Roles/{roleB}/Update",
            HttpMethod.Post, new { ExpectedRevision = revision, Name = "Conflicting Edit" });
        Assert.Equal(HttpStatusCode.NotFound, foreignUpdate.StatusCode);
        using var foreignDelete = await SendAsync(adminApi, token, $"{Prefix}/Roles/{roleB}/Delete",
            HttpMethod.Post, new { ExpectedRevision = revision });
        Assert.Equal(HttpStatusCode.NotFound, foreignDelete.StatusCode);
        using var badAssignment = await SendAsync(adminApi, token, $"{Prefix}/Members/{member.Id}/Roles",
            HttpMethod.Post, new { ExpectedRevision = revision, RoleIds = new[] { roleB } });
        Assert.Equal(HttpStatusCode.NotFound, badAssignment.StatusCode);

        using var create = await SendAsync(adminApi, token, $"{Prefix}/Roles", HttpMethod.Post,
            new { ExpectedRevision = revision, Name = "Reader A" });
        using var created = await ReadAsync(create);
        var roleId = created.RootElement.GetProperty("Data").GetProperty("RoleId").GetInt32();
        SqlMapper.Execute(control, """
            INSERT platform.TenantRolePermissions (TenantId, RoleId, PermissionKey) VALUES (@TenantId, @roleId, 'Warehouse:Read')
            """, new { a.TenantId, roleId });
        revision = ReadRevision(control, a.TenantId);
        using var assigned = await SendAsync(adminApi, token, $"{Prefix}/Members/{member.Id}/Roles", HttpMethod.Post,
            new { ExpectedRevision = revision, RoleIds = new[] { roleId } });
        Assert.Equal(HttpStatusCode.OK, assigned.StatusCode);

        using var memberApi = fixture.CreateClient();
        var memberToken = await AccessAsync(memberApi, member, a.TenantId);
        using var memberMe = await TenantTokenTests.MeAsync(memberApi, memberToken, b.TenantId);
        using var profile = await ReadAsync(memberMe);
        Assert.Equal("Warehouse:Read", Assert.Single(profile.RootElement.GetProperty("Permissions").EnumerateArray()).GetString());
        using var forbidden = await SendAsync(memberApi, memberToken, $"{Prefix}/Roles", HttpMethod.Post,
            new { ExpectedRevision = ReadRevision(control, a.TenantId), Name = "Unauthorized" });
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        using var badTarget = await SendAsync(adminApi, token, $"{Prefix}/Members/{foreign.Id}/Roles",
            HttpMethod.Post, new { ExpectedRevision = ReadRevision(control, a.TenantId), RoleIds = new[] { roleId } });
        Assert.Equal(HttpStatusCode.NotFound, badTarget.StatusCode);
        Assert.Equal(new[] { 1, 2 }, await pair.ReadMarkersAsync());
    }

    internal static void AddMembership(SqlConnection sql, Guid tenantId, int userId) =>
        SqlMapper.Execute(sql, "INSERT platform.TenantMemberships (TenantId, UserId) VALUES (@tenantId, @userId)",
            new { tenantId, userId });

    internal static void AllowClient(SqlConnection sql, Guid tenantId) =>
        SqlMapper.Execute(sql, "INSERT platform.TenantClients (TenantId, ClientId) VALUES (@tenantId, 'sapi-proof')",
            new { tenantId });

    internal static void GrantDirect(SqlConnection sql, Guid tenantId, int userId, string key) =>
        SqlMapper.Execute(sql, """
            INSERT platform.TenantUserPermissions (TenantId, UserId, PermissionKey, Granted) VALUES (@tenantId, @userId, @key, 1)
            """, new { tenantId, userId, key });

    private static int CreateRole(SqlConnection sql, Guid tenantId, string name) =>
        SqlMapper.Query<int>(sql, "INSERT platform.TenantRoles (TenantId, Name) VALUES (@tenantId, @name); SELECT CONVERT(int, SCOPE_IDENTITY());",
            new { tenantId, name }).Single();

    private static long ReadRevision(SqlConnection sql, Guid tenantId) =>
        SqlMapper.Query<long>(sql, "SELECT Revision FROM platform.TenantAclVersions WHERE TenantId = @tenantId", new { tenantId }).Single();

    internal static async Task<string> AccessAsync(HttpClient client, FixtureUser user, Guid tenant,
        string scope = "warehouse.read administration.read administration.write")
    {
        var request = AuthorizationRequest.Create(scope: scope);
        request = request with { Path = QueryHelpers.AddQueryString(request.Path, "tenant", tenant.ToString("D")) };
        var code = await GrantCode(client, user, request);
        using var exchange = await ExchangeCode(client, code, request.Verifier);
        using var response = await ReadAsync(exchange);
        return response.RootElement.GetProperty("access_token").GetString()!;
    }

    internal static async Task<HttpResponseMessage> SendAsync(HttpClient client, string token, string path,
        HttpMethod method, object? json = null, Guid? otherTenant = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (json is not null)
            request.Content = JsonContent.Create(json);
        if (otherTenant.HasValue)
            request.Headers.Add("X-Tenant-Id", otherTenant.Value.ToString("D"));
        return await client.SendAsync(request, Cancellation);
    }

    internal static async Task<JsonDocument> ReadAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(Cancellation));
    }
}
