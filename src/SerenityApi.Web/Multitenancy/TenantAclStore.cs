using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using OpenIddict.Abstractions;
using SerenityApi.Authentication;
using SerenityApi.Warehouse;
using System.Security.Claims;
using System.Text.Json;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace SerenityApi.Multitenancy;

internal sealed class TenantAclException(int status) : Exception
{
    internal int Status { get; } = status;
}

internal static class TenantPermissions
{
    internal const string Manage = "TenantAdministration:Manage";
    internal static readonly string[] Delegable =
        [WarehousePermissionKeys.Read, WarehousePermissionKeys.Create, WarehousePermissionKeys.Update, WarehousePermissionKeys.Delete];

    internal static bool CanDelegate(IReadOnlyCollection<string> actor, string permission) =>
        Delegable.Contains(permission, StringComparer.Ordinal) && actor.Contains(permission, StringComparer.Ordinal);

    internal static string[] VisibleTo(ClaimsPrincipal bearer, IEnumerable<string> permissions) =>
        permissions.Where(key => key switch
        {
            Manage => bearer.HasScope(ProofAuthentication.AdministrationReadScope),
            WarehousePermissionKeys.Read => bearer.HasScope(ProofAuthentication.WarehouseScope),
            WarehousePermissionKeys.Create or WarehousePermissionKeys.Update or WarehousePermissionKeys.Delete =>
                bearer.HasScope(ProofAuthentication.WarehouseScope) && bearer.HasScope(ProofAuthentication.WarehouseWriteScope),
            _ => false
        }).ToArray();
}

internal sealed record TenantAclResult<T>(long Revision, T Data);

internal sealed class TenantAclStore(AuthDbContext database, TenantTokenAuthority authority, TenantPermissionCache cache,
    IServiceProvider services, TimeProvider clock, ILogger<TenantAclStore> logger)
{
    internal async Task<TenantAclResult<T>> ExecuteAsync<T>(ClaimsPrincipal user, TenantContext tenant,
        bool administration, long? expectedRevision, Func<TenantAclSession, Task<T>> action, CancellationToken cancellation,
        string? correlationId = null, bool warehouseWrite = false)
    {
        var commit = new TenantDataCommit(database, clock);
        try
        {
            if (warehouseWrite)
            {
                if (!Guid.TryParseExact(user.GetClaim(TokenFamily.IdClaim), "D", out var familyId) ||
                    user.GetClaim(Claims.ClientId) is not { Length: > 0 and <= 100 } client ||
                    user.GetAuthorizationId() is not { Length: > 0 and <= 100 } authorization)
                    throw InvalidBearer();

                commit.FenceId = Guid.NewGuid();
                // Commit the fence independently of the session that holds the authority locks.
                await database.Database.ExecuteSqlAsync($"""
                    INSERT platform.WarehouseWriteFences
                        (FenceId, TenantId, OrganizationId, UserId, ClientId, FamilyId, AuthorizationId, CorrelationId)
                    VALUES
                        ({commit.FenceId}, {tenant.TenantId}, {tenant.OrganizationId}, {tenant.UserId}, {client},
                         {familyId}, {authorization}, {correlationId ?? ""})
                    """, cancellation);
            }

            var result = await ExecuteCoreAsync(user, tenant, administration, expectedRevision, action, cancellation,
                correlationId, commit);
            commit.FenceId = null;
            return result;
        }
        finally
        {
            if (commit.FenceId is { } fenceId)
            {
                if (commit.CommitStarted && !commit.Committed)
                    logger.LogWarning("Warehouse write outcome is unknown for fence {FenceId}.", fenceId);
                else
                {
                    try
                    {
                        await DeleteFenceAsync(fenceId, CancellationToken.None);
                    }
                    catch (Exception exception) when (SecurityAuthorityUnavailableException.IsSqlFailure(exception) ||
                        exception is InvalidOperationException)
                    {
                        logger.LogWarning("Warehouse write fence {FenceId} requires offline reconciliation.", fenceId);
                    }
                }
            }
        }
    }

    private Task<int> DeleteFenceAsync(Guid fenceId, CancellationToken cancellation) =>
        database.Database.ExecuteSqlAsync($"DELETE platform.WarehouseWriteFences WHERE FenceId = {fenceId}", cancellation);

    private async Task<TenantAclResult<T>> ExecuteCoreAsync<T>(ClaimsPrincipal user, TenantContext tenant,
        bool administration, long? expectedRevision, Func<TenantAclSession, Task<T>> action,
        CancellationToken cancellation, string? correlationId, TenantDataCommit commit)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(cancellation);
        var clientId = user.GetClaim(Claims.ClientId);
        // Wait for the epoch before locking credentials so an already committed revocation wins.
        var epochs = expectedRevision.HasValue
            ? database.Database.SqlQuery<long>($"""
                SELECT Revision AS [Value] FROM platform.TenantAclVersions WITH (UPDLOCK, HOLDLOCK)
                WHERE TenantId = {tenant.TenantId}
                """)
            : database.Database.SqlQuery<long>($"""
                SELECT Revision AS [Value] FROM platform.TenantAclVersions WITH (HOLDLOCK)
                WHERE TenantId = {tenant.TenantId}
                """);
        var revision = await epochs.SingleAsync(cancellation);
        var sessionDeadline = await LockAuthorizationAsync(user, clientId, tenant, cancellation);
        var permissions = await cache.ReadAsync(tenant, revision, () => ReadPermissionsAsync(tenant, cancellation));
        if (administration && !permissions.Contains(TenantPermissions.Manage, StringComparer.Ordinal))
            throw new TenantAclException(StatusCodes.Status403Forbidden);
        if (expectedRevision.HasValue && expectedRevision.Value != revision)
            throw new TenantAclException(StatusCodes.Status409Conflict);

        commit.Deadline = sessionDeadline;
        var session = new TenantAclSession(database, tenant, permissions, revision, clientId!,
            correlationId ?? "", cancellation, commit);
        var data = await action(session);
        if (commit.Committed)
        {
            await DeleteFenceAsync(commit.FenceId!.Value, CancellationToken.None);
            await transaction.CommitAsync(CancellationToken.None);
            return new(revision, data);
        }
        if (expectedRevision.HasValue)
            revision = await epochs.SingleAsync(cancellation);
        if (sessionDeadline <= clock.GetUtcNow())
            throw InvalidBearer();
        await transaction.CommitAsync(expectedRevision.HasValue ? CancellationToken.None : cancellation);
        return new(revision, data);
    }

    private async Task<DateTimeOffset> LockAuthorizationAsync(ClaimsPrincipal user, string? clientId, TenantContext tenant,
        CancellationToken cancellation)
    {
        if (user.GetExpirationDate() is not { } tokenExpiry ||
            !Guid.TryParseExact(user.GetClaim(TokenFamily.IdClaim), "D", out var familyId))
            throw InvalidBearer();
        if (services.GetService<ManagedClientRegistry>() is { } registry &&
            (await registry.LockCurrentAsync(clientId, cancellation) is not { } current ||
                !ManagedClientGuard.TryReadGeneration(user, out var generation) || generation != current.Generation ||
                !ManagedClientGuard.ScopesAllowed(current, user.GetScopes())))
            throw InvalidBearer();
        if ((await authority.ValidateAsync(user, clientId, cancellation))?.Context != tenant)
            throw InvalidBearer();

        var locked = database.TokenFamilies.FromSqlInterpolated($"""
            SELECT * FROM auth.TokenFamilies WITH (HOLDLOCK) WHERE Id = {familyId}
            """);
        var familyExpiry = await TokenFamily.BoundTo(locked, user, clientId)
            .Where(row => row.RevokedAt == null)
            .Select(row => (DateTimeOffset?)(row.IdleExpiresAt < row.AbsoluteExpiresAt ? row.IdleExpiresAt : row.AbsoluteExpiresAt))
            .SingleOrDefaultAsync(cancellation);
        if (familyExpiry is null || familyExpiry <= clock.GetUtcNow() || tokenExpiry <= clock.GetUtcNow())
            throw InvalidBearer();
        return familyExpiry.Value < tokenExpiry ? familyExpiry.Value : tokenExpiry;
    }

    private static TenantAclException InvalidBearer() => new(StatusCodes.Status401Unauthorized);

    private Task<string[]> ReadPermissionsAsync(TenantContext tenant, CancellationToken cancellation) =>
        database.Database.SqlQuery<string>($"""
            SELECT grants.PermissionKey AS [Value]
            FROM (
                SELECT p.PermissionKey, 1 AS Effect FROM platform.TenantUserRoles AS r
                INNER JOIN platform.TenantRolePermissions AS p ON p.TenantId = r.TenantId AND p.RoleId = r.RoleId
                WHERE r.TenantId = {tenant.TenantId} AND r.UserId = {tenant.UserId}
                UNION ALL
                SELECT PermissionKey, CASE WHEN Granted = 1 THEN 1 ELSE -1 END
                FROM platform.TenantUserPermissions WHERE TenantId = {tenant.TenantId} AND UserId = {tenant.UserId}
            ) AS grants
            GROUP BY grants.PermissionKey HAVING MIN(grants.Effect) = 1
            """).OrderBy(key => key).ToArrayAsync(cancellation);
}

internal sealed record TenantMember(int UserId, string Username, string DisplayName);
internal sealed record TenantRole(int RoleId, string Name);

internal sealed class TenantDataCommit(AuthDbContext authority, TimeProvider clock)
{
    internal Guid? FenceId { get; set; }
    internal DateTimeOffset Deadline { get; set; }
    internal bool CommitStarted { get; private set; }
    internal bool Committed { get; private set; }

    internal async Task CommitAsync(UnitOfWork unit, CancellationToken cancellation)
    {
        if (FenceId is null || !unit.HasStartedTransaction || unit.Connection.GetCurrentActualTransaction() is null)
            throw new InvalidOperationException("Warehouse writes require an active tenant transaction.");

        // Confirm that the Control Plane connection holding the credential and grant locks is live.
        await SecurityAuthorityUnavailableException.ReadAsync(() =>
            authority.Database.SqlQueryRaw<int>("SELECT 1 AS [Value]").SingleAsync(cancellation));
        cancellation.ThrowIfCancellationRequested();
        if (Deadline <= clock.GetUtcNow())
            throw new TenantAclException(StatusCodes.Status401Unauthorized);

        if (authority.Database.CurrentTransaction?.GetDbTransaction().Connection?.State != System.Data.ConnectionState.Open)
            throw new SecurityAuthorityUnavailableException(new InvalidOperationException("Lost the Warehouse authority session."));

        CommitStarted = true;
        await unit.CommitAsync(CancellationToken.None);
        Committed = true;
    }
}

internal sealed partial class TenantAclSession(AuthDbContext database, TenantContext tenant, string[] permissions,
    long revision, string clientId, string correlationId, CancellationToken cancellation, TenantDataCommit commit)
{
    internal string[] Permissions => permissions;
    internal TenantDataCommit DataCommit => commit;
    internal Guid TenantId => tenant.TenantId;
    internal Guid OrganizationId => tenant.OrganizationId;
    internal int ActorUserId => tenant.UserId;
    internal string ClientId => clientId;
    internal string CorrelationId => correlationId;
    private long InitialRevision => revision;
    private string ReferenceRevision => FormattableString.Invariant($"{TenantId:N}:{revision}");
    private CancellationToken Cancellation => cancellation;
    private IQueryable<T> Query<T>(FormattableString sql) => database.Database.SqlQuery<T>(sql);
    private async Task<int> WriteAsync(FormattableString sql)
    {
        try
        {
            return await database.Database.ExecuteSqlInterpolatedAsync(sql, cancellation);
        }
        catch (SqlException exception) when (exception.Number is 2601 or 2627)
        {
            throw new TenantAclException(StatusCodes.Status409Conflict);
        }
    }

    internal Task<TenantMember[]> MembersAsync(int after) => Query<TenantMember>($"""
        SELECT u.UserId, u.Username, u.DisplayName
        FROM platform.TenantMemberships AS m INNER JOIN dbo.Users AS u ON u.UserId = m.UserId
        WHERE m.TenantId = {TenantId} AND m.IsActive = 1 AND u.IsActive = 1 AND u.UserId > {after}
        """).OrderBy(item => item.UserId).Take(100).ToArrayAsync(cancellation);

    internal async Task<TenantMember> MemberAsync(int userId) => await Query<TenantMember>($"""
        SELECT u.UserId, u.Username, u.DisplayName
        FROM platform.TenantMemberships AS m WITH (HOLDLOCK)
        INNER JOIN dbo.Users AS u WITH (HOLDLOCK) ON u.UserId = m.UserId
        WHERE m.TenantId = {TenantId} AND m.IsActive = 1 AND u.IsActive = 1 AND u.UserId = {userId}
        """).SingleOrDefaultAsync(cancellation) ?? throw Missing();

    internal Task<TenantRole[]> RolesAsync(int after) => Query<TenantRole>($"""
        SELECT RoleId, Name FROM platform.TenantRoles WHERE TenantId = {TenantId} AND RoleId > {after}
        """).OrderBy(role => role.RoleId).Take(100).ToArrayAsync(cancellation);

    internal async Task<TenantRole> RoleAsync(int roleId) => await Query<TenantRole>($"""
        SELECT RoleId, Name FROM platform.TenantRoles WHERE TenantId = {TenantId} AND RoleId = {roleId}
        """).SingleOrDefaultAsync(cancellation) ?? throw Missing();

    internal async Task<TenantRole> CreateRoleAsync(string name)
    {
        await WriteAsync($"INSERT platform.TenantRoles (TenantId, Name) VALUES ({TenantId}, {name})");
        var role = await Query<TenantRole>($"""
            SELECT RoleId, Name FROM platform.TenantRoles WHERE TenantId = {TenantId} AND Name = {name}
            """).SingleAsync(cancellation);
        await AuditAsync("CreateRole", null, role.RoleId, null, role);
        return role;
    }

    internal async Task<TenantRole> UpdateRoleAsync(int roleId, string name)
    {
        var prior = await RoleAsync(roleId);
        await RequireDelegableRolesAsync([roleId]);
        if (string.Equals(prior.Name, name, StringComparison.Ordinal))
            return prior;
        await WriteAsync($"UPDATE platform.TenantRoles SET Name = {name} WHERE TenantId = {TenantId} AND RoleId = {roleId}");
        var role = new TenantRole(roleId, name);
        await AuditAsync("UpdateRole", null, roleId, prior, role);
        return role;
    }

    internal async Task<TenantRole> DeleteRoleAsync(int roleId)
    {
        var role = await RoleAsync(roleId);
        await RequireDelegableRolesAsync([roleId]);
        await WriteAsync($"DELETE platform.TenantRoles WHERE TenantId = {TenantId} AND RoleId = {roleId}");
        await AuditAsync("DeleteRole", null, roleId, role, null);
        return role;
    }

    internal async Task<int[]> MemberRolesAsync(int userId)
    {
        await MemberAsync(userId);
        return await Query<int>($"""
            SELECT RoleId AS [Value] FROM platform.TenantUserRoles WHERE TenantId = {TenantId} AND UserId = {userId}
            """).OrderBy(id => id).ToArrayAsync(cancellation);
    }

    internal async Task<int[]> AssignRolesAsync(int userId, int[] roleIds)
    {
        var current = await MemberRolesAsync(userId);
        var requested = JsonSerializer.Serialize(roleIds);
        if (await Query<int>($"""
            SELECT RoleId AS [Value] FROM platform.TenantRoles
            WHERE TenantId = {TenantId} AND RoleId IN (SELECT CONVERT(int, [value]) FROM OPENJSON({requested}))
            """).CountAsync(cancellation) != roleIds.Length)
            throw Missing();
        await RequireDelegableRolesAsync(current.Concat(roleIds));
        if (current.SequenceEqual(roleIds))
            return current;

        await WriteAsync($"""
            DELETE FROM platform.TenantUserRoles WHERE TenantId = {TenantId} AND UserId = {userId};
            INSERT platform.TenantUserRoles (TenantId, UserId, RoleId)
                SELECT {TenantId}, {userId}, CONVERT(int, [value]) FROM OPENJSON({requested});
            """);
        await AuditAsync("AssignRoles", userId, null, current, roleIds);
        return roleIds;
    }

    private async Task RequireDelegableRolesAsync(IEnumerable<int> roleIds)
    {
        var ids = JsonSerializer.Serialize(roleIds.Distinct());
        var grants = await Query<string>($"""
            SELECT DISTINCT PermissionKey AS [Value] FROM platform.TenantRolePermissions
            WHERE TenantId = {TenantId} AND RoleId IN (SELECT CONVERT(int, [value]) FROM OPENJSON({ids}))
            """).ToArrayAsync(cancellation);
        if (grants.Any(key => !TenantPermissions.CanDelegate(Permissions, key)))
            throw new TenantAclException(StatusCodes.Status403Forbidden);
    }

    private static TenantAclException Missing() => new(StatusCodes.Status404NotFound);
}
