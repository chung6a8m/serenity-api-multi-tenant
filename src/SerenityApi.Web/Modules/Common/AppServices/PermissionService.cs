using System.Security.Claims;
using SerenityApi.Administration;
using SerenityApi.Authentication;
using SerenityApi.Multitenancy;
using SerenityApi.Warehouse;

namespace SerenityApi.AppServices;

public class PermissionService(ITwoLevelCache cache,
    ISqlConnections sqlConnections,
    ITypeSource typeSource,
    IUserAccessor userAccessor,
    IRolePermissionService rolePermissions,
    IHttpContextItemsAccessor? httpContextItemsAccessor = null,
    IOptions<PermissionServiceOptions>? options = null,
    IHttpContextAccessor? httpContextAccessor = null,
    IServiceProvider? services = null) :
    BasePermissionService<UserPermissionRow, UserRoleRow>(cache, sqlConnections, typeSource,
        userAccessor, rolePermissions, httpContextItemsAccessor, options)
{
    // the super admins come from the PermissionService:SuperAdmins setting, "admin" by default
    private readonly PermissionGeneration generation = new(sqlConnections, httpContextItemsAccessor);
    private readonly IUserAccessor currentUser = userAccessor;
    private readonly bool tenantMode = services?.GetService<TenantMode>()?.Enabled == true;

    protected override bool HasPermissionKey(string permission)
    {
        if (tenantMode && TenantPermissions.Delegable.Contains(permission, StringComparer.OrdinalIgnoreCase))
            return httpContextAccessor?.HttpContext?.Features.Get<TenantWarehouseGrants>() is { } grants &&
                ReferenceEquals(grants.Principal, currentUser.User) && grants.Permissions.Contains(permission, StringComparer.Ordinal);

        return base.HasPermissionKey(permission);
    }

    protected override string GetUserPermissionsCacheKey(ClaimsPrincipal user) =>
        generation.CacheKey(base.GetUserPermissionsCacheKey(user));

    protected override string GetUserRolesCacheKey(ClaimsPrincipal user) =>
        generation.CacheKey(base.GetUserRolesCacheKey(user));

    protected override TimeSpan GetUserPermissionsCacheDuration() => PermissionGeneration.CacheDuration;

    protected override TimeSpan GetUserRolesCacheDuration() => PermissionGeneration.CacheDuration;

    protected override bool? UserHasPermission(ClaimsPrincipal user, string permission)
    {
        try
        {
            return base.UserHasPermission(user, permission);
        }
        catch (Exception exception) when (SecurityAuthorityUnavailableException.IsSqlFailure(exception))
        {
            throw new SecurityAuthorityUnavailableException(exception);
        }
    }
}
