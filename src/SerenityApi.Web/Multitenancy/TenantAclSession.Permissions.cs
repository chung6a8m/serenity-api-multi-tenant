using Microsoft.EntityFrameworkCore;
using SerenityApi.Administration;
using System.Text.Json;

namespace SerenityApi.Multitenancy;

internal sealed record TenantPermissionGrant(string PermissionKey, bool Granted);
internal sealed record TenantPermissionChange(string PermissionKey, string Effect);

internal sealed partial class TenantAclSession
{
    internal async Task<AdminRoleLookupResponse> RoleLookupAsync(int skip, int take, string? search)
    {
        var roles = await Query<AdminRoleLookupItem>($"""
            SELECT RoleId, Name AS RoleName FROM platform.TenantRoles
            WHERE TenantId = {TenantId} AND ({search} IS NULL OR CHARINDEX({search}, Name) > 0)
            """).OrderBy(role => role.RoleId).Skip(skip).Take(take + 1).ToArrayAsync(Cancellation);
        return new(roles.Take(take).ToArray(), skip, take, roles.Length > take);
    }

    internal async Task<AdminRoleReferenceResponse> RoleReferenceAsync(string? knownRevision)
    {
        if (string.Equals(knownRevision, ReferenceRevision, StringComparison.Ordinal))
            return new(ReferenceRevision, true, []);
        var roles = await Query<AdminRoleLookupItem>($"""
            SELECT RoleId, Name AS RoleName FROM platform.TenantRoles WHERE TenantId = {TenantId}
            """).OrderBy(role => role.RoleId).Take(AdminRoleReference.MaximumRows + 1).ToArrayAsync(Cancellation);
        if (roles.Length > AdminRoleReference.MaximumRows)
            throw new TenantAclException(StatusCodes.Status413PayloadTooLarge);
        return new(ReferenceRevision, false, roles);
    }

    internal AdminPermissionTreeResponse PermissionTree(bool clientCanWrite) =>
        new(AdministrationPermissionTreeBuilder.Build(TenantPermissions.Delegable.Append(TenantPermissions.Manage),
            _ => null,
            (key, title) => new AdminPermissionInfo(key, title, key[..key.IndexOf(':')], [],
                clientCanWrite && TenantPermissions.CanDelegate(Permissions, key))));

    internal async Task<string[]> RolePermissionsAsync(int roleId)
    {
        await RoleAsync(roleId);
        return await Query<string>($"""
            SELECT PermissionKey AS [Value] FROM platform.TenantRolePermissions
            WHERE TenantId = {TenantId} AND RoleId = {roleId}
            """).OrderBy(key => key).ToArrayAsync(Cancellation);
    }

    internal async Task<TenantPermissionGrant[]> MemberPermissionsAsync(int userId)
    {
        await MemberAsync(userId);
        return await Query<TenantPermissionGrant>($"""
            SELECT PermissionKey, Granted FROM platform.TenantUserPermissions
            WHERE TenantId = {TenantId} AND UserId = {userId}
            """).OrderBy(grant => grant.PermissionKey).ToArrayAsync(Cancellation);
    }

    internal async Task<TenantPermissionChange> ChangeRolePermissionAsync(int roleId, string key, string effect)
    {
        var before = await RolePermissionsAsync(roleId);
        RequireDelegable(key);
        if (before.Any(permission => !TenantPermissions.CanDelegate(Permissions, permission)))
            throw new TenantAclException(StatusCodes.Status403Forbidden);

        var wasGranted = before.Contains(key, StringComparer.Ordinal);
        var grant = effect == "Grant";
        var change = new TenantPermissionChange(key, effect);
        if (grant == wasGranted)
            return change;

        if (grant)
            await WriteAsync($"""
                INSERT platform.TenantRolePermissions (TenantId, RoleId, PermissionKey)
                VALUES ({TenantId}, {roleId}, {key})
                """);
        else
            await WriteAsync($"""
                DELETE platform.TenantRolePermissions WHERE TenantId = {TenantId} AND RoleId = {roleId} AND PermissionKey = {key}
                """);

        await AuditAsync("RolePermission", null, roleId,
            new TenantPermissionChange(key, wasGranted ? "Grant" : "Remove"), change);
        return change;
    }

    internal async Task<TenantPermissionChange> ChangeMemberPermissionAsync(int userId, string key, string effect)
    {
        await MemberAsync(userId);
        RequireDelegable(key);
        var before = await Query<bool?>($"""
            SELECT Granted AS [Value] FROM platform.TenantUserPermissions
            WHERE TenantId = {TenantId} AND UserId = {userId} AND PermissionKey = {key}
            """).SingleOrDefaultAsync(Cancellation);
        bool? desired = effect switch { "Grant" => true, "Deny" => false, _ => null };
        var change = new TenantPermissionChange(key, effect);
        if (before == desired)
            return change;

        if (!desired.HasValue)
            await WriteAsync($"""
                DELETE platform.TenantUserPermissions WHERE TenantId = {TenantId} AND UserId = {userId} AND PermissionKey = {key}
                """);
        else if (before.HasValue)
            await WriteAsync($"""
                UPDATE platform.TenantUserPermissions SET Granted = {desired.Value}
                WHERE TenantId = {TenantId} AND UserId = {userId} AND PermissionKey = {key}
                """);
        else
            await WriteAsync($"""
                INSERT platform.TenantUserPermissions (TenantId, UserId, PermissionKey, Granted)
                VALUES ({TenantId}, {userId}, {key}, {desired.Value})
                """);

        var previousEffect = before switch { true => "Grant", false => "Deny", null => "Remove" };
        await AuditAsync("UserPermission", userId, null, new TenantPermissionChange(key, previousEffect), change);
        return change;
    }

    private void RequireDelegable(string permission)
    {
        if (!TenantPermissions.CanDelegate(Permissions, permission))
            throw new TenantAclException(StatusCodes.Status403Forbidden);
    }

    private async Task AuditAsync(string operation, int? userId, int? roleId, object? before, object? after)
    {
        var inserted = await WriteAsync($"""
            INSERT platform.TenantAclAudit
                (TenantId, ActorUserId, ClientId, CorrelationId, Operation, TargetUserId, TargetRoleId, Revision, Changes)
            SELECT TenantId, {ActorUserId}, {ClientId}, {CorrelationId}, {operation}, {userId}, {roleId}, Revision,
                {JsonSerializer.Serialize(new { Before = before, After = after })}
            FROM platform.TenantAclVersions WHERE TenantId = {TenantId} AND Revision > {InitialRevision}
            """);
        if (inserted != 1)
            throw new TenantAclException(StatusCodes.Status503ServiceUnavailable);
    }
}
