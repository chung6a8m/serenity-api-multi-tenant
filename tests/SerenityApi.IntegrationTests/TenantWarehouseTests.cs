using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Serenity.Data;
using SerenityApi.Multitenancy;
using System.Net;
using Xunit;
using static SerenityApi.IntegrationTests.AuthenticationProofTests;
using static SerenityApi.IntegrationTests.TenantAclTests;

namespace SerenityApi.IntegrationTests;

[Collection("Serenity host")]
public sealed partial class TenantWarehouseTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ReadRoutesUseTokenCatalogAndScopeWithTheSameWarehouseIdInBothTenants()
    {
        await using var fixture = new TenantWarehouseFixture();
        await fixture.InitializeAsync();
        var (a, b) = (fixture.Pair.Tenants[0], fixture.Pair.Tenants[1]);
        var reader = await CreateUser(fixture, "warehouse-ab-reader", allowRead: false);
        var denied = await CreateUser(fixture, "admin", allowRead: true, exactUsername: true);
        await using var control = await fixture.OpenControlAsync(Cancellation);
        foreach (var tenant in fixture.Pair.Tenants)
        {
            AddMembership(control, tenant.TenantId, reader.Id);
            GrantDirect(control, tenant.TenantId, reader.Id, "Warehouse:Read");
        }
        AddMembership(control, a.TenantId, denied.Id);

        var shared = Guid.NewGuid();
        var onlyB = Guid.NewGuid();
        await fixture.SeedAsync(a, shared, "SAME", "Marker A", null, Cancellation);
        await fixture.SeedAsync(b, shared, "SAME", "Marker B", null, Cancellation);
        await fixture.SeedAsync(b, onlyB, "ONLYB", "Private B catalog", reader.Id, Cancellation);
        await fixture.SeedAsync(a, Guid.NewGuid(), "PRIVATEA", "Private A owner", denied.Id, Cancellation);

        using var apiA = fixture.CreateClient();
        using var apiB = fixture.CreateClient();
        using var deniedApi = fixture.CreateClient();
        var tokenA = await AccessAsync(apiA, reader, a.TenantId, "warehouse.read");
        var tokenB = await AccessAsync(apiB, reader, b.TenantId, "warehouse.read");
        var deniedToken = await AccessAsync(deniedApi, denied, a.TenantId, "warehouse.read");
        fixture.Settings[$"MultiTenancy:Databases:{a.ConnectionKey}"] = fixture.Pair.For(b);
        try
        {
            using var deniedResponse = await PostAsync(deniedApi, deniedToken, "List", new { });
            Assert.Equal(HttpStatusCode.Forbidden, deniedResponse.StatusCode);
        }
        finally
        {
            fixture.Settings[$"MultiTenancy:Databases:{a.ConnectionKey}"] = fixture.Pair.For(a);
        }

        using var list = await PostAsync(apiA, tokenA, "List", new { Sort = new[] { "Name desc" }, Take = 10 }, b.TenantId);
        using var page = await ReadAsync(list);
        var row = Assert.Single(page.RootElement.GetProperty("Entities").EnumerateArray());
        Assert.Equal(shared, row.GetProperty("WarehouseId").GetGuid());
        Assert.Equal("Marker A", row.GetProperty("Name").GetString());
        using var hidden = await PostAsync(apiA, tokenA, "List",
            new { EqualityFilter = new Dictionary<string, string> { ["WarehouseId"] = onlyB.ToString("D") } });
        using var hiddenPage = await ReadAsync(hidden);
        Assert.Empty(hiddenPage.RootElement.GetProperty("Entities").EnumerateArray());
        using var forged = await PostAsync(apiA, tokenA, "List", new { TenantId = b.TenantId });
        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);

        await AssertName(apiA, tokenA, "Marker A", b.TenantId);
        await AssertName(apiB, tokenB, "Marker B", a.TenantId);
        await AssertName(apiA, tokenA, "Marker A", b.TenantId);
        using var missing = await PostAsync(apiA, tokenA, "Retrieve", new { EntityId = onlyB });
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        using var lookup = await PostAsync(apiA, tokenA, "Lookup", new { Search = "Marker" });
        using var choices = await ReadAsync(lookup);
        Assert.Equal("Marker A", Assert.Single(choices.RootElement.GetProperty("Entities").EnumerateArray())
            .GetProperty("Name").GetString());
        using var hiddenLookup = await PostAsync(apiA, tokenA, "Lookup", new { Search = "Private" });
        using var noChoices = await ReadAsync(hiddenLookup);
        Assert.Empty(noChoices.RootElement.GetProperty("Entities").EnumerateArray());

        fixture.Settings[$"MultiTenancy:Databases:{b.ConnectionKey}"] = fixture.Pair.For(a);
        using var mismapped = await PostAsync(apiB, tokenB, "Retrieve", new { EntityId = shared });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, mismapped.StatusCode);
        Assert.DoesNotContain(a.Catalog, await mismapped.Content.ReadAsStringAsync(Cancellation));
        await AssertName(apiA, tokenA, "Marker A", b.TenantId);

        SqlMapper.Execute(control, """
            DELETE platform.TenantUserPermissions WHERE TenantId = @TenantId AND UserId = @Id
            """, new { a.TenantId, reader.Id });
        using var revoked = await PostAsync(apiA, tokenA, "List", new { });
        Assert.Equal(HttpStatusCode.Forbidden, revoked.StatusCode);

        async Task AssertName(HttpClient api, string token, string name, Guid header)
        {
            using var response = await PostAsync(api, token, "Retrieve", new { EntityId = shared }, header);
            using var doc = await ReadAsync(response);
            Assert.Equal(name, doc.RootElement.GetProperty("Entity").GetProperty("Name").GetString());
        }
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient api, string token, string operation, object json,
        Guid? header = null) => SendAsync(api, token, "/api/v1/Warehouse/" + operation, HttpMethod.Post, json, header);
}

internal sealed class TenantWarehouseFixture(long? migrationVersion = null) : TenantAuthenticationFixture
{
    internal TenantTestDatabases Pair { get; private set; } = null!;
    internal IConfiguration Settings => Host.Services.GetRequiredService<IConfiguration>();

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        Pair = new TenantTestDatabases(ConnectionString);
        await Pair.InitializeAsync(createProbes: false);
        await using var control = await OpenControlAsync(CancellationToken.None);
        foreach (var tenant in Pair.Tenants)
        {
            await TenantMigrations.ApplyAsync(Pair.For(tenant), tenant.TenantId, CancellationToken.None, migrationVersion);
            Settings[$"MultiTenancy:Databases:{tenant.ConnectionKey}"] = Pair.For(tenant);
            AllowClient(control, tenant.TenantId);
        }
    }

    internal Task<SqlConnection> OpenControlAsync(CancellationToken cancellation) => OpenAsync(ConnectionString, cancellation);

    internal Task<SqlConnection> OpenTenantAsync(TenantTestDatabase tenant, CancellationToken cancellation) =>
        OpenAsync(Pair.For(tenant), cancellation);

    private static async Task<SqlConnection> OpenAsync(string connectionString, CancellationToken cancellation)
    {
        var connection = new SqlConnection(connectionString);
        try
        {
            await connection.OpenAsync(cancellation);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    internal async Task SeedAsync(TenantTestDatabase tenant, Guid id, string code, string name, int? owner, CancellationToken cancellation)
    {
        await using var sql = await OpenTenantAsync(tenant, cancellation);
        SqlMapper.Execute(sql, """
            INSERT dbo.Warehouses (WarehouseId, Code, Name, ReadOwnerUserId) VALUES (@id, @code, @name, @owner)
            """, new { id, code, name, owner });
    }

    public override async ValueTask DisposeAsync()
    {
        try
        {
            if (Pair is not null)
                await Pair.DisposeAsync();
        }
        finally
        {
            await base.DisposeAsync();
        }
    }
}
