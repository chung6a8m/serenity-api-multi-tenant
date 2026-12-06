using OpenIddict.Abstractions;
using SerenityApi.Administration;
using SerenityApi.Authentication;

namespace SerenityApi.Multitenancy;

public sealed partial class TenantAdministrationController
{
    [HttpGet("Roles/Lookup")]
    public Task<IActionResult> RoleLookup([FromQuery] int? skip, [FromQuery] int? take, [FromQuery] string? search,
        CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid || skip is < 0 or > AdminRequestLimits.MaximumPageSkip ||
            take is < 1 or > 200 || search is { Length: > 100 })
            return Task.FromResult<IActionResult>(BadRequest());
        var (offset, size, term) = AdminRequestLimits.Page(skip, take, search);
        return ExecuteAsync(session => session.RoleLookupAsync(offset, size, term), cancellationToken);
    }

    [HttpGet("Roles/Reference")]
    public Task<IActionResult> RoleReference([FromQuery] string? knownRevision, CancellationToken cancellationToken) =>
        knownRevision is { Length: > 64 } ? Task.FromResult<IActionResult>(BadRequest()) :
            ExecuteAsync(session => session.RoleReferenceAsync(knownRevision), cancellationToken);

    [HttpGet("Permissions/Tree")]
    public Task<IActionResult> PermissionTree(CancellationToken cancellationToken) =>
        ExecuteAsync(session => Task.FromResult(session.PermissionTree(User.HasScope(ProofAuthentication.AdministrationWriteScope))),
            cancellationToken);

    [HttpGet("Roles/{roleId:int}/Permissions")]
    public Task<IActionResult> RolePermissions(int roleId, CancellationToken cancellationToken) =>
        ExecuteAsync(session => session.RolePermissionsAsync(roleId), cancellationToken);

    [HttpGet("Members/{userId:int}/Permissions")]
    public Task<IActionResult> MemberPermissions(int userId, CancellationToken cancellationToken) =>
        ExecuteAsync(session => session.MemberPermissionsAsync(userId), cancellationToken);

    [HttpPost("Roles/{roleId:int}/Permissions"), AdminJsonRequest]
    public Task<IActionResult> ChangeRolePermission(int roleId, PermissionRequest request,
        CancellationToken cancellationToken) =>
        request.Effect is "Grant" or "Remove" && request.PermissionKey is { Length: > 0 and <= 128 } key
            ? MutateAsync(request.ExpectedRevision, session => session.ChangeRolePermissionAsync(roleId, key, request.Effect),
                cancellationToken)
            : Task.FromResult<IActionResult>(BadRequest());

    [HttpPost("Members/{userId:int}/Permissions"), AdminJsonRequest]
    public Task<IActionResult> ChangeMemberPermission(int userId, PermissionRequest request,
        CancellationToken cancellationToken) =>
        request.Effect is "Grant" or "Deny" or "Remove" && request.PermissionKey is { Length: > 0 and <= 128 } key
            ? MutateAsync(request.ExpectedRevision, session => session.ChangeMemberPermissionAsync(userId, key, request.Effect),
                cancellationToken)
            : Task.FromResult<IActionResult>(BadRequest());

    public sealed record PermissionRequest(long? ExpectedRevision, string? PermissionKey, string? Effect);
}
