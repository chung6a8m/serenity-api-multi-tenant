using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Cors;
using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;
using OpenIddict.Validation.AspNetCore;
using SerenityApi.Administration;
using SerenityApi.Multitenancy;
using System.Security.Claims;

namespace SerenityApi.Authentication;

[Authorize(AuthenticationSchemes = BearerScheme)]
[EnableCors(ProofAuthentication.SessionCorsPolicy)]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class MeController(ISqlConnections connections, IPermissionService permissions) : Controller
{
    private const string BearerScheme = OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme;

    [HttpGet("/api/v1/me")]
    public async Task<IActionResult> Get(CancellationToken cancellationToken)
    {
        var subject = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!AccountRevision.TryReadSubject(subject, out var userId) ||
            !AccountRevision.TryRead(User, out var revision))
            return ApiBearer.InvalidTokenChallenge();

        if (HttpContext.RequestServices.GetService<IManagedClientRegistry>() is { } registry)
        {
            var current = await SecurityAuthorityUnavailableException.ReadAsync(
                () => registry.GetCurrentAsync(User.GetClaim(Claims.ClientId), cancellationToken));
            if (current is null || !ManagedClientGuard.TryReadGeneration(User, out var generation) ||
                current.Generation != generation || !ManagedClientGuard.ScopesAllowed(current, User.GetScopes()))
                return ApiBearer.InvalidTokenChallenge();
        }

        using var connection = connections.NewFor<UserRow>();
        var fields = UserRow.Fields;
        var user = await SecurityAuthorityUnavailableException.ReadAsync(() =>
            connection.TryByIdAsync<UserRow>(userId, query =>
                query.Select(fields.DisplayName, fields.IsActive, fields.SecurityRevision), cancellationToken));
        if (user is not { IsActive: 1, DisplayName: not null } || user.SecurityRevision != revision)
            return ApiBearer.InvalidTokenChallenge();

        if (HttpContext.Features.Get<TenantContext>() is { } tenant)
        {
            if (User.GetClaim(Claims.ClientId) is not { Length: > 0 } clientId)
                return ApiBearer.InvalidTokenChallenge();
            var store = HttpContext.RequestServices.GetRequiredService<TenantAclStore>();
            TenantAclResult<string[]> snapshot;
            try
            {
                snapshot = await SecurityAuthorityUnavailableException.ReadAsync(() =>
                    store.ExecuteAsync(User, tenant, administration: false, expectedRevision: null,
                        session => Task.FromResult(session.Permissions), cancellationToken));
            }
            catch (TenantAclException exception) when (exception.Status == StatusCodes.Status401Unauthorized)
            {
                return ApiBearer.InvalidTokenChallenge();
            }

            List<string> available = ["GetMe", "ListSessions", "RevokeAllSessions", "RevokeSession"];
            var visible = TenantPermissions.VisibleTo(User, snapshot.Data);
            if (visible.Contains(Warehouse.WarehousePermissionKeys.Read, StringComparer.Ordinal))
            {
                available.AddRange(["WarehouseList", "WarehouseRetrieve", "WarehouseLookup"]);
                if (visible.Contains(Warehouse.WarehousePermissionKeys.Create, StringComparer.Ordinal))
                    available.Add("WarehouseCreate");
                if (visible.Contains(Warehouse.WarehousePermissionKeys.Update, StringComparer.Ordinal))
                    available.Add("WarehouseUpdate");
                if (visible.Contains(Warehouse.WarehousePermissionKeys.Delete, StringComparer.Ordinal))
                    available.Add("WarehouseDelete");
            }
            if (snapshot.Data.Contains(TenantPermissions.Manage, StringComparer.Ordinal) &&
                User.HasScope(ProofAuthentication.AdministrationReadScope))
            {
                available.AddRange(["ListTenantMembers", "RetrieveTenantMember", "ListTenantRoles", "RetrieveTenantRole", "ListTenantMemberRoles"]);
                available.AddRange(["LookupTenantRoles", "GetTenantRoleReference", "GetTenantPermissionTree",
                    "ListTenantRolePermissions", "ListTenantMemberPermissions"]);
                if (User.HasScope(ProofAuthentication.AdministrationWriteScope))
                    available.AddRange(["CreateTenantRole", "UpdateTenantRole", "DeleteTenantRole", "AssignTenantMemberRoles",
                        "ChangeTenantRolePermission", "ChangeTenantMemberPermission"]);
            }
            return new JsonResult(new TenantMeResponse(subject!, user.DisplayName, tenant.TenantId,
                tenant.OrganizationId, clientId, visible, available.ToArray()), JSON.Defaults.Strict);
        }

        var (visiblePermissions, operations) = ApiOperationCapabilities.ForCaller(User, permissions);
        var profile = new MeResponse(subject!, user.DisplayName, visiblePermissions, operations);
        return new JsonResult(profile, JSON.Defaults.Strict);
    }

    private sealed record MeResponse(string Subject, string DisplayName, string[] Permissions, string[] Operations);
    private sealed record TenantMeResponse(string Subject, string DisplayName, Guid TenantId, Guid OrganizationId, string ClientId,
        string[] Permissions, string[] Operations);
}
