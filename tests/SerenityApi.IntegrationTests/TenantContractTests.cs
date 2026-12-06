using Json.Schema;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using Serenity.Data;
using SerenityApi.Sdk;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using static SerenityApi.IntegrationTests.AuthenticationProofTests;
using static SerenityApi.IntegrationTests.TenantAclTests;

namespace SerenityApi.IntegrationTests;

[Collection("Serenity host")]
public sealed partial class TenantContractTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TenantOpenApiDescribesOnlyTenantBoundBusinessAndSessionOperations()
    {
        await using var fixture = new TenantAuthenticationFixture();
        await fixture.InitializeAsync();
        using var client = fixture.CreateClient();
        using var response = await client.GetAsync("/openapi/tenant-v1.json", Cancellation);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync(Cancellation);
        Assert.Equal(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "tenant-v1.openapi.json"), Cancellation), text);
        var doc = JsonNode.Parse(text)!;
        var paths = doc["paths"]!.AsObject();
        Assert.Equal(26, paths.Sum(pair => pair.Value!.AsObject().Count));
        Assert.DoesNotContain(paths, pair => pair.Key.StartsWith("/api/v1/Administration/", StringComparison.Ordinal));
        var me = doc["components"]!["schemas"]!["TenantMeResponse"]!;
        Assert.Contains("TenantId", me["required"]!.AsArray().Select(value => value!.GetValue<string>()));
        Assert.Contains("OrganizationId", me["required"]!.AsArray().Select(value => value!.GetValue<string>()));
        Assert.Contains("ClientId", me["required"]!.AsArray().Select(value => value!.GetValue<string>()));
        var edit = paths["/api/v1/TenantAdministration/Roles/{roleId}/Update"]!["post"]!;
        Assert.False(edit["x-safe-to-replay"]!.GetValue<bool>());
        Assert.Equal("path", edit["parameters"]![0]!["in"]!.GetValue<string>());
        Assert.Equal("tenant", doc["x-tenant-selection"]!["parameter"]!.GetValue<string>());
    }

    [Fact]
    public async Task DotnetSdkReadsAndRotatesTwoSqlCatalogsWithoutCrossingProfileOrRoleCache()
    {
        const string clientId = "sapi-dotnet-probe";
        const string callback = "http://127.0.0.1:4174/callback";
        const string scope = "warehouse.read administration.read administration.write offline_access";
        await using var fixture = new TenantWarehouseFixture();
        await fixture.InitializeAsync();
        await using (var registration = fixture.Host.Services.CreateAsyncScope())
        {
            var clients = registration.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
            var client = (await clients.FindByClientIdAsync(clientId, Cancellation))!;
            var descriptor = new OpenIddictApplicationDescriptor();
            await clients.PopulateAsync(descriptor, client, Cancellation);
            descriptor.Permissions.Add(OpenIddictConstants.Permissions.Prefixes.Scope + "administration.read");
            descriptor.Permissions.Add(OpenIddictConstants.Permissions.Prefixes.Scope + "administration.write");
            await clients.UpdateAsync(client, descriptor, Cancellation);
        }

        var user = await CreateUser(fixture, "tenant-sdk", allowRead: false);
        var (a, b) = (fixture.Pair.Tenants[0], fixture.Pair.Tenants[1]);
        var shared = Guid.NewGuid();
        await using var control = await fixture.OpenControlAsync(Cancellation);
        foreach (var tenant in fixture.Pair.Tenants)
        {
            AddMembership(control, tenant.TenantId, user.Id);
            GrantDirect(control, tenant.TenantId, user.Id, "Warehouse:Read");
            GrantDirect(control, tenant.TenantId, user.Id, "TenantAdministration:Manage");
            SqlMapper.Execute(control, "INSERT platform.TenantClients (TenantId, ClientId) VALUES (@TenantId, @clientId)",
                new { tenant.TenantId, clientId });
            SqlMapper.Execute(control, "INSERT platform.TenantRoles (TenantId, Name) VALUES (@TenantId, @Name)",
                new { tenant.TenantId, Name = "Role & " + tenant.Marker });
            await fixture.SeedAsync(tenant, shared, "AB", "Warehouse " + tenant.Marker, null, Cancellation);
        }

        using var http = fixture.CreateClient();
        using var published = await http.GetAsync("/openapi/tenant-v1.json", Cancellation);
        var contract = JsonNode.Parse(await published.Content.ReadAsStringAsync(Cancellation))!;
        var profileA = new ClientProfile(http.BaseAddress!, clientId, scope.Split(' '), new(callback),
            ClientCallbackKind.DevelopmentLoopback, a.TenantId);
        var profileB = profileA.WithTenant(b.TenantId);
        var initialA = await AuthorizeAsync(a.TenantId);
        var initialB = await AuthorizeAsync(b.TenantId);
        var wrongClient = new ClientProfile(http.BaseAddress!, "sapi-web-probe", scope.Split(' '), new(callback),
            ClientCallbackKind.DevelopmentLoopback, a.TenantId);
        await Assert.ThrowsAsync<ReauthenticationRequiredException>(() => TenantSession.OpenAsync(wrongClient, initialA, RotateAsync,
            fixture.CreateClient, cancellationToken: Cancellation));
        await Assert.ThrowsAsync<ReauthenticationRequiredException>(() => TenantSession.OpenAsync(profileB, initialA, RotateAsync,
            fixture.CreateClient, cancellationToken: Cancellation));
        await Assert.ThrowsAsync<ReauthenticationRequiredException>(() => TenantSession.OpenAsync(profileA, initialA, RotateAsync,
            fixture.CreateClient, expectedSubject: "different-subject", cancellationToken: Cancellation));
        var persistedMismatch = false;
        using (var wrongRotation = await TenantSession.OpenAsync(profileA, initialA, _ => Task.FromResult(initialB),
            fixture.CreateClient, saveRefresh: _ => persistedMismatch = true, cancellationToken: Cancellation))
        {
            Assert.Single(await wrongRotation.GetRoleReferenceAsync());
            await Assert.ThrowsAsync<ReauthenticationRequiredException>(async () => await wrongRotation.RefreshAccessTokenAsync(Cancellation));
            Assert.False(persistedMismatch);
            await Assert.ThrowsAsync<ApiProtocolError>(() => wrongRotation.GetRoleReferenceAsync());
        }

        using var sessionA = await TenantSession.OpenAsync(profileA, initialA, RotateAsync, fixture.CreateClient,
            cancellationToken: Cancellation);
        using var sessionB = await TenantSession.OpenAsync(profileB, initialB, RotateAsync, fixture.CreateClient,
            cancellationToken: Cancellation);
        Assert.Equal(sessionA.Identity.Subject, sessionB.Identity.Subject);
        Assert.Equal((a.TenantId, a.OrganizationId), (sessionA.Identity.TenantId, sessionA.Identity.OrganizationId));
        Assert.Equal((b.TenantId, b.OrganizationId), (sessionB.Identity.TenantId, sessionB.Identity.OrganizationId));
        Assert.NotEqual(sessionA.Partition, sessionB.Partition);
        var operations = contract["paths"]!.AsObject().SelectMany(pair => pair.Value!.AsObject())
            .Select(pair => (string)pair.Value!["operationId"]!).ToHashSet(StringComparer.Ordinal);
        Assert.All(sessionA.Identity.Operations, id => Assert.Contains(id, operations));

        Assert.Equal("Role & 1", Assert.Single(await sessionA.GetRoleReferenceAsync()).RoleName);
        Assert.Equal("Role & 2", Assert.Single(await sessionB.GetRoleReferenceAsync()).RoleName);
        Assert.Equal("Role & 1", Assert.Single(await sessionA.GetRoleReferenceAsync()).RoleName);
        var referenceA = await sessionA.Api.GetTenantRoleReferenceAsync(cancellationToken: Cancellation);
        Assert.True((await sessionA.Api.GetTenantRoleReferenceAsync(referenceA.Data.Revision, Cancellation)).Data.Unchanged);
        Assert.False((await sessionB.Api.GetTenantRoleReferenceAsync(referenceA.Data.Revision, Cancellation)).Data.Unchanged);
        var searched = await sessionA.Api.LookupTenantRolesAsync(take: 1, search: "Role & 1", cancellationToken: Cancellation);
        var roleA = Assert.Single(searched.Data.Entities);
        Assert.Equal("Role & 1", (await sessionA.Api.RetrieveTenantRoleAsync(roleA.RoleId, Cancellation)).Data.Name);
        Assert.Equal(HttpStatusCode.NotFound, (await Assert.ThrowsAsync<ApiError>(() =>
            sessionB.Api.RetrieveTenantRoleAsync(roleA.RoleId, Cancellation))).Status);
        var update = await sessionA.Api.UpdateTenantRoleAsync(roleA.RoleId, new() { Name = "New & A", ExpectedRevision = searched.Revision }, Cancellation);
        Assert.Equal("New & A", update.Data.Name);
        sessionA.InvalidateRoleReference();
        Assert.Equal("New & A", Assert.Single(await sessionA.GetRoleReferenceAsync()).RoleName);

        foreach (var (session, initial, tenant) in new[] { (sessionA, initialA, a), (sessionB, initialB, b) })
        {
            var rotated = await session.RefreshAccessTokenAsync(Cancellation);
            Assert.True(rotated != initial.AccessToken);
            var row = (await session.Api.WarehouseRetrieveAsync(new() { EntityId = shared }, Cancellation)).Entity;
            Assert.Equal((shared, "Warehouse " + tenant.Marker), (row.WarehouseId, row.Name));
            await CheckWireAsync(rotated, "/api/v1/me", "get", HttpStatusCode.OK);
            await CheckWireAsync(rotated, "/api/v1/Warehouse/Retrieve", "post", HttpStatusCode.OK, new { EntityId = shared });
            await CheckWireAsync(rotated, "/api/v1/TenantAdministration/Roles/Reference", "get", HttpStatusCode.OK);
        }

        var currentA = (await sessionA.Api.ListSessionsAsync(Cancellation)).Entities.Single(row => row.IsCurrent).SessionId;
        await sessionA.Api.RevokeSessionAsync(new() { SessionId = currentA }, Cancellation);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sessionA.GetRoleReferenceAsync());
        await Assert.ThrowsAsync<ReauthenticationRequiredException>(async () => await sessionA.RefreshAccessTokenAsync(Cancellation));
        await Assert.ThrowsAsync<ApiProtocolError>(() => sessionA.GetRoleReferenceAsync());
        sessionA.Dispose();
        await Assert.ThrowsAsync<ReauthenticationRequiredException>(async () => await sessionA.GetAccessTokenAsync(Cancellation));
        Assert.Equal(b.TenantId, (await sessionB.Api.GetMeAsync(Cancellation)).TenantId);
        await sessionB.SignOutAsync(cancellationToken: Cancellation);
        await Assert.ThrowsAsync<ApiProtocolError>(() => sessionB.GetRoleReferenceAsync());
        await Assert.ThrowsAsync<ReauthenticationRequiredException>(async () => await sessionB.GetAccessTokenAsync(Cancellation));

        async Task<TokenSet> AuthorizeAsync(Guid tenant)
        {
            using var browser = fixture.CreateClient();
            var request = AuthorizationRequest.Create(clientId: clientId, redirectUri: callback, scope: scope);
            request = request with { Path = QueryHelpers.AddQueryString(request.Path, "tenant", tenant.ToString("D")) };
            var code = await GrantCode(browser, user, request);
            using var response = await ExchangeCode(browser, code, request.Verifier, clientId, callback);
            return await ReadTokenSetAsync(response);
        }

        async Task<TokenSet> RotateAsync(string previous)
        {
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token", ["client_id"] = clientId, ["refresh_token"] = previous
            });
            using var response = await http.PostAsync("/connect/token", form, Cancellation);
            return await ReadTokenSetAsync(response);
        }

        async Task CheckWireAsync(string token, string path, string method, HttpStatusCode status, object? body = null)
        {
            using var response = await SendAsync(http, token, path, new(method.ToUpperInvariant()), body);
            Assert.Equal(status, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            var schema = contract["paths"]![path]![method]!["responses"]![((int)status).ToString()]!["content"]!
                ["application/json"]!["schema"]!.DeepClone().AsObject();
            schema["$schema"] = "https://json-schema.org/draft/2020-12/schema";
            schema["$defs"] = contract["components"]!["schemas"]!.DeepClone();
            var data = await response.Content.ReadAsStringAsync(Cancellation);
            Assert.DoesNotContain(fixture.ConnectionString, data);
            Assert.DoesNotContain(a.Catalog, data);
            Assert.DoesNotContain(b.Catalog, data);
            using var json = JsonDocument.Parse(data);
            var result = JsonSchema.FromText(schema.ToJsonString().Replace("#/components/schemas/", "#/$defs/", StringComparison.Ordinal))
                .Evaluate(json.RootElement, new EvaluationOptions { RequireFormatValidation = true });
            Assert.True(result.IsValid, $"{method} {path} did not match its generated contract.");
        }
    }

    private static async Task<TokenSet> ReadTokenSetAsync(HttpResponseMessage response)
    {
        if (response.StatusCode != HttpStatusCode.OK)
            throw new ReauthenticationRequiredException();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Cancellation));
        return new(json.RootElement.GetProperty("access_token").GetString()!,
            json.RootElement.GetProperty("refresh_token").GetString()!,
            TimeSpan.FromSeconds(json.RootElement.GetProperty("expires_in").GetInt32()));
    }
}
