using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.SqlClient;
using Serenity.Data;
using SerenityApi.Multitenancy;
using System.Net;
using Xunit;
using static SerenityApi.IntegrationTests.AuthenticationProofTests;
using static SerenityApi.IntegrationTests.TenantAclTests;

namespace SerenityApi.IntegrationTests;

public sealed partial class TenantLifecycleTests
{
    [Fact]
    public async Task ManagedSigningAndEncryptionRolloverPreservesCatalogBindingAndRetiresOldTokens()
    {
        await using var fixture = new RolloverFixture();
        await fixture.InitializeAsync();
        await using var pair = new TenantTestDatabases(fixture.ConnectionString);
        await pair.InitializeAsync(createProbes: false);
        var (a, b) = (pair.Tenants[0], pair.Tenants[1]);
        var user = await CreateUser(fixture, "tenant-key-rollover", allowRead: false);
        await using var control = new SqlConnection(fixture.ConnectionString);
        await control.OpenAsync(Cancellation);
        var id = Guid.NewGuid();
        const string clientId = ManagedClientAuthenticationFixture.ClientId;
        foreach (var tenant in pair.Tenants)
        {
            AddMembership(control, tenant.TenantId, user.Id);
            GrantDirect(control, tenant.TenantId, user.Id, "Warehouse:Read");
            SqlMapper.Execute(control, "INSERT platform.TenantClients (TenantId, ClientId) VALUES (@TenantId, @clientId)",
                new { tenant.TenantId, clientId });
            var target = pair.For(tenant);
            await TenantMigrations.ApplyAsync(target, tenant.TenantId, Cancellation);
            fixture.Targets[tenant.ConnectionKey] = target;
            await using var db = new SqlConnection(target);
            await db.OpenAsync(Cancellation);
            SqlMapper.Execute(db, "INSERT dbo.Warehouses (WarehouseId, Code, Name) VALUES (@id, 'SAME', @ConnectionKey)",
                new { id, tenant.ConnectionKey });
        }
        await fixture.RestartAsync(Cancellation);
        var beforeA = await IssueAsync(a);
        var beforeB = await IssueAsync(b);
        var unrotated = await IssueAsync(b);

        await fixture.RollTokenKeysAsync(Cancellation);
        await AssertReadAsync(beforeA.Access, a, HttpStatusCode.OK);
        await AssertReadAsync(beforeB.Access, b, HttpStatusCode.OK);
        var afterA = await RotateAsync(beforeA.Refresh);
        var afterB = await RotateAsync(beforeB.Refresh);

        await fixture.RemoveOverlapKeysAsync(Cancellation);
        await AssertReadAsync(beforeA.Access, a, HttpStatusCode.Unauthorized);
        await AssertReadAsync(beforeB.Access, b, HttpStatusCode.Unauthorized);
        using (var retiredRefresh = await RefreshAsync(unrotated.Refresh))
            Assert.Equal(HttpStatusCode.BadRequest, retiredRefresh.StatusCode);
        await AssertReadAsync(afterA, a, HttpStatusCode.OK);
        await AssertReadAsync(afterB, b, HttpStatusCode.OK);
        await new TenantRegistry(fixture.ConnectionString).SuspendAsync(a.OrganizationId, Guid.NewGuid(), a.TenantId, Cancellation);
        await AssertReadAsync(afterA, a, HttpStatusCode.Unauthorized);
        await AssertReadAsync(afterB, b, HttpStatusCode.OK);

        async Task<(string Access, string Refresh)> IssueAsync(TenantTestDatabase tenant)
        {
            using var browser = fixture.CreateClient();
            const string callback = ManagedClientAuthenticationFixture.Callback;
            var request = AuthorizationRequest.Create(clientId: clientId, redirectUri: callback, scope: "warehouse.read offline_access");
            request = request with { Path = QueryHelpers.AddQueryString(request.Path, "tenant", tenant.TenantId.ToString("D")) };
            var code = await GrantCode(browser, user, request);
            using var response = await ExchangeCode(browser, code, request.Verifier, clientId, callback);
            using var json = await ReadAsync(response);
            return (json.RootElement.GetProperty("access_token").GetString()!, json.RootElement.GetProperty("refresh_token").GetString()!);
        }

        async Task<HttpResponseMessage> RefreshAsync(string refresh)
        {
            using var http = fixture.CreateClient();
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token", ["client_id"] = clientId, ["refresh_token"] = refresh
            });
            return await http.PostAsync("/connect/token", form, Cancellation);
        }

        async Task<string> RotateAsync(string refresh)
        {
            using var response = await RefreshAsync(refresh);
            using var json = await ReadAsync(response);
            return json.RootElement.GetProperty("access_token").GetString()!;
        }

        async Task AssertReadAsync(string token, TenantTestDatabase tenant, HttpStatusCode expected)
        {
            using var http = fixture.CreateClient();
            using var response = await SendAsync(http, token, "/api/v1/Warehouse/Retrieve", HttpMethod.Post, new { EntityId = id });
            Assert.Equal(expected, response.StatusCode);
            if (expected == HttpStatusCode.OK)
            {
                using var json = await ReadAsync(response);
                Assert.Equal(tenant.ConnectionKey, json.RootElement.GetProperty("Entity").GetProperty("Name").GetString());
            }
        }
    }

    private sealed class RolloverFixture : ManagedClientAuthenticationFixture
    {
        internal Dictionary<string, string> Targets { get; } = new(StringComparer.Ordinal);
        protected override bool SeedLegacyWarehouse => false;

        protected override void ConfigureHost(IWebHostBuilder builder)
        {
            base.ConfigureHost(builder);
            builder.UseSetting("MultiTenancy:Enabled", "true");
            foreach (var (key, connection) in Targets)
                builder.UseSetting("MultiTenancy:Databases:" + key, connection);
        }
    }
}
