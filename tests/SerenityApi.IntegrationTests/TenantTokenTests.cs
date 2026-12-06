using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.SqlClient;
using Serenity.Data;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Xunit;
using static SerenityApi.IntegrationTests.AuthenticationProofTests;

namespace SerenityApi.IntegrationTests;

[Collection("Serenity host")]
public sealed class TenantTokenTests
{
    private const string Csrf = "__RequestVerificationToken";
    private const string ClientId = "sapi-dotnet-probe";
    private const string Callback = "http://127.0.0.1:4174/callback";
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TenantHostRequiresExplicitTenantSelection()
    {
        await using var fixture = new TenantAuthenticationFixture();
        await fixture.InitializeAsync();
        await using var pair = new TenantTestDatabases(fixture.ConnectionString);
        await pair.InitializeAsync();
        using var browser = fixture.CreateClient();
        var user = await CreateUser(fixture, "tenant-selection-required", allowRead: false);
        var request = AuthorizationRequest.Create();
        await LoginAsync(browser, user, request);
        await AssertDeniedAsync(browser, request);
    }

    [Fact]
    public async Task ConsentAndRefreshCannotSwitchTenantsAndMembershipRevocationDeniesBeforeExpiry()
    {
        await using var fixture = new TenantAuthenticationFixture();
        await fixture.InitializeAsync();
        await using var pair = new TenantTestDatabases(fixture.ConnectionString);
        await pair.InitializeAsync();
        await using var control = new SqlConnection(fixture.ConnectionString);
        await control.OpenAsync(Cancellation);
        var user = await CreateUser(fixture, "tenant-code-flow", allowRead: true);
        var a = pair.Tenants[0];
        var b = pair.Tenants[1];
        SqlMapper.Execute(control, """
            INSERT platform.TenantMemberships (TenantId, UserId) VALUES (@TenantId, @Id)
            """, new { a.TenantId, user.Id });

        using var browser = fixture.CreateClient();
        var requestA = RequestFor(a.TenantId);
        var requestB = RequestFor(b.TenantId);
        await LoginAsync(browser, user, requestA);
        await AssertDeniedAsync(browser, requestA); // membership cannot substitute for client grant
        SqlMapper.Execute(control, """
            INSERT platform.TenantClients (TenantId, ClientId) VALUES (@TenantId, @ClientId), (@Other, @ClientId)
            """, new { a.TenantId, Other = b.TenantId, ClientId });
        await AssertDeniedAsync(browser, requestB); // client grant cannot substitute for membership
        SqlMapper.Execute(control, """
            INSERT platform.TenantMemberships (TenantId, UserId) VALUES (@TenantId, @Id)
            """, new { b.TenantId, user.Id });

        using var consentPage = await browser.GetAsync(requestA.Path, Cancellation);
        var form = await ReadForm(consentPage);
        Assert.Equal(a.TenantId.ToString("D"), form["tenant"]);
        form["tenant"] = b.TenantId.ToString("D");
        using var switched = await SubmitConsent(browser, form, form[Csrf]);
        AssertAccessDenied(switched);

        form["tenant"] = a.TenantId.ToString("D");
        using var consent = await SubmitConsent(browser, form, form[Csrf]);
        var code = ReadAuthorizationCode(consent, requestA);
        using var exchange = await ExchangeCode(browser, code, requestA.Verifier, ClientId, Callback);
        var (access, refresh) = await ReadTokensAsync(exchange);
        using var me = await MeAsync(browser, access, b.TenantId);
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        using var profile = JsonDocument.Parse(await me.Content.ReadAsStringAsync(Cancellation));
        Assert.Equal(a.TenantId, profile.RootElement.GetProperty("TenantId").GetGuid());
        Assert.Empty(profile.RootElement.GetProperty("Permissions").EnumerateArray());

        using var forgedRefresh = await RefreshAsync(browser, refresh, b.TenantId);
        Assert.Equal(HttpStatusCode.BadRequest, forgedRefresh.StatusCode);
        using var rotated = await RefreshAsync(browser, refresh);
        var (nextAccess, nextRefresh) = await ReadTokensAsync(rotated);
        using var afterRotation = await MeAsync(browser, nextAccess, b.TenantId);
        Assert.Equal(HttpStatusCode.OK, afterRotation.StatusCode);
        using var rotatedProfile = JsonDocument.Parse(await afterRotation.Content.ReadAsStringAsync(Cancellation));
        Assert.Equal(a.TenantId, rotatedProfile.RootElement.GetProperty("TenantId").GetGuid());

        using var browserB = fixture.CreateClient();
        var codeB = await GrantCode(browserB, user, requestB);
        using var exchangeB = await ExchangeCode(browserB, codeB, requestB.Verifier, ClientId, Callback);
        var (accessB, refreshB) = await ReadTokensAsync(exchangeB);
        SqlMapper.Execute(control, """
            UPDATE platform.TenantClients SET IsActive = 0 WHERE TenantId = @TenantId AND ClientId = @ClientId
            """, new { b.TenantId, ClientId });
        using var rejectedClient = await MeAsync(browserB, accessB, a.TenantId);
        Assert.Equal(HttpStatusCode.Unauthorized, rejectedClient.StatusCode);
        using var rejectedRefresh = await RefreshAsync(browserB, refreshB);
        Assert.Equal(HttpStatusCode.BadRequest, rejectedRefresh.StatusCode);
        using var stillA = await MeAsync(browser, nextAccess, b.TenantId);
        Assert.Equal(HttpStatusCode.OK, stillA.StatusCode);

        SqlMapper.Execute(control, """
            UPDATE platform.TenantMemberships SET IsActive = 0 WHERE TenantId = @TenantId AND UserId = @Id
            """, new { a.TenantId, user.Id });
        using var revoked = await MeAsync(browser, nextAccess, b.TenantId);
        Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);
        using var revokedRefresh = await RefreshAsync(browser, nextRefresh);
        Assert.Equal(HttpStatusCode.BadRequest, revokedRefresh.StatusCode);
        SqlMapper.Execute(control, """
            UPDATE platform.TenantMemberships SET IsActive = 1 WHERE TenantId = @TenantId AND UserId = @Id
            """, new { a.TenantId, user.Id });
        using var restored = await MeAsync(browser, nextAccess, b.TenantId);
        Assert.Equal(HttpStatusCode.Unauthorized, restored.StatusCode);
        Assert.Equal(new[] { 1, 2 }, await pair.ReadMarkersAsync());
    }

    [Fact]
    public async Task ManagedClientMustRetainBothRegistrationAndTenantGrant()
    {
        await using var fixture = new TenantManagedAuthenticationFixture();
        await fixture.InitializeAsync();
        await using var pair = new TenantTestDatabases(fixture.ConnectionString);
        await pair.InitializeAsync();
        await using var control = new SqlConnection(fixture.ConnectionString);
        await control.OpenAsync(Cancellation);
        var a = pair.Tenants[0];
        var b = pair.Tenants[1];
        var user = await CreateUser(fixture, "tenant-managed-client", allowRead: false);
        var clientId = ManagedClientAuthenticationFixture.ClientId;
        var callback = ManagedClientAuthenticationFixture.Callback;
        SqlMapper.Execute(control, """
            INSERT platform.TenantMemberships (TenantId, UserId) VALUES (@TenantId, @Id), (@Other, @Id);
            INSERT platform.TenantClients (TenantId, ClientId) VALUES (@TenantId, @clientId);
            """, new { a.TenantId, Other = b.TenantId, user.Id, clientId });

        using var client = fixture.CreateClient();
        var request = AuthorizationRequest.Create(clientId: clientId, redirectUri: callback, scope: "warehouse.read offline_access");
        var requestA = request with { Path = QueryHelpers.AddQueryString(request.Path, "tenant", a.TenantId.ToString("D")) };
        var requestB = request with { Path = QueryHelpers.AddQueryString(request.Path, "tenant", b.TenantId.ToString("D")) };
        var code = await GrantCode(client, user, requestA);
        await AssertDeniedAsync(client, requestB);
        using var exchange = await ExchangeCode(client, code, requestA.Verifier, clientId, callback);
        var (access, refresh) = await ReadTokensAsync(exchange);
        using var profile = await MeAsync(client, access, b.TenantId);
        Assert.Equal(HttpStatusCode.OK, profile.StatusCode);

        await fixture.ReconcileAsync(enabled: false, Cancellation);
        using var denied = await MeAsync(client, access, a.TenantId);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        using var deniedRefresh = await RefreshAsync(client, refresh, clientId: clientId);
        Assert.Equal(HttpStatusCode.Unauthorized, deniedRefresh.StatusCode);
        using var error = JsonDocument.Parse(await deniedRefresh.Content.ReadAsStringAsync(Cancellation));
        Assert.Equal("invalid_client", error.RootElement.GetProperty("error").GetString());
        await fixture.ReconcileAsync(enabled: true, Cancellation);
        using var reenabled = await MeAsync(client, access, a.TenantId);
        Assert.Equal(HttpStatusCode.Unauthorized, reenabled.StatusCode);
    }

    private static AuthorizationRequest RequestFor(Guid tenant)
    {
        var request = AuthorizationRequest.Create(clientId: ClientId, redirectUri: Callback,
            scope: "warehouse.read offline_access");
        return request with { Path = QueryHelpers.AddQueryString(request.Path, "tenant", tenant.ToString("D")) };
    }

    private static async Task LoginAsync(HttpClient browser, FixtureUser user, AuthorizationRequest request)
    {
        var loginUrl = await GetLoginUrl(browser, request);
        using var page = await browser.GetAsync(loginUrl, Cancellation);
        var form = await ReadForm(page);
        using var login = await SubmitLogin(browser, user, form["ReturnUrl"], form[Csrf]);
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
    }

    private static async Task AssertDeniedAsync(HttpClient browser, AuthorizationRequest request)
    {
        using var response = await browser.GetAsync(request.Path, Cancellation);
        AssertAccessDenied(response);
    }

    private static void AssertAccessDenied(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var query = QueryHelpers.ParseQuery(Assert.IsType<Uri>(response.Headers.Location).Query);
        Assert.Equal("access_denied", query["error"].ToString());
        Assert.False(query.ContainsKey("code"));
    }

    internal static async Task<HttpResponseMessage> MeAsync(HttpClient client, string access, Guid otherTenant)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/me");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
        request.Headers.Add("X-Tenant-Id", otherTenant.ToString("D"));
        return await client.SendAsync(request, Cancellation);
    }

    private static async Task<(string Access, string Refresh)> ReadTokensAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Cancellation));
        return (json.RootElement.GetProperty("access_token").GetString()!, json.RootElement.GetProperty("refresh_token").GetString()!);
    }

    private static async Task<HttpResponseMessage> RefreshAsync(HttpClient client, string refresh, Guid? tenant = null,
        string clientId = ClientId)
    {
        var fields = new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token", ["client_id"] = clientId, ["refresh_token"] = refresh
        };
        if (tenant.HasValue)
            fields.Add("tenant", tenant.Value.ToString("D"));
        using var form = new FormUrlEncodedContent(fields);
        return await client.PostAsync("/connect/token", form, Cancellation);
    }
}

internal sealed class TenantAuthenticationFixture : ApiFixture
{
    protected override bool EnableAuthentication => true;
    protected override void ConfigureHost(IWebHostBuilder builder) => builder.UseSetting("MultiTenancy:Enabled", "true");
}

internal sealed class TenantManagedAuthenticationFixture : ManagedClientAuthenticationFixture
{
    protected override bool SeedLegacyWarehouse => false;

    protected override void ConfigureHost(IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        builder.UseSetting("MultiTenancy:Enabled", "true");
    }
}
