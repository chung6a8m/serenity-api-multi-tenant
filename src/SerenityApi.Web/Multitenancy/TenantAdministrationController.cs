using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Cors;
using Microsoft.Data.SqlClient;
using OpenIddict.Abstractions;
using OpenIddict.Validation.AspNetCore;
using SerenityApi.Administration;
using SerenityApi.Authentication;

namespace SerenityApi.Multitenancy;

[Route("api/v1/TenantAdministration")]
[ApiExplorerSettings(GroupName = "tenant")]
[Authorize(AuthenticationSchemes = OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme)]
[EnableCors(ProofAuthentication.WebProbeCorsPolicy)]
[IgnoreAntiforgeryToken]
public sealed partial class TenantAdministrationController : Controller
{
    [HttpGet("Members")]
    public Task<IActionResult> Members([FromQuery] int after, CancellationToken cancellationToken) =>
        !ModelState.IsValid || after < 0 ? Task.FromResult<IActionResult>(BadRequest()) :
            ExecuteAsync(session => session.MembersAsync(after), cancellationToken);

    [HttpGet("Members/{userId:int}")]
    public Task<IActionResult> Member(int userId, CancellationToken cancellationToken) =>
        ExecuteAsync(session => session.MemberAsync(userId), cancellationToken);

    [HttpGet("Roles")]
    public Task<IActionResult> Roles([FromQuery] int after, CancellationToken cancellationToken) =>
        !ModelState.IsValid || after < 0 ? Task.FromResult<IActionResult>(BadRequest()) :
            ExecuteAsync(session => session.RolesAsync(after), cancellationToken);

    [HttpGet("Roles/{roleId:int}")]
    public Task<IActionResult> Role(int roleId, CancellationToken cancellationToken) =>
        ExecuteAsync(session => session.RoleAsync(roleId), cancellationToken);

    [HttpPost("Roles"), AdminJsonRequest]
    public Task<IActionResult> CreateRole(RoleNameRequest request, CancellationToken cancellationToken) =>
        ChangeRoleAsync(request, session => session.CreateRoleAsync(request.Name!.Trim()), cancellationToken);

    [HttpPost("Roles/{roleId:int}/Update"), AdminJsonRequest]
    public Task<IActionResult> UpdateRole(int roleId, RoleNameRequest request, CancellationToken cancellationToken) =>
        ChangeRoleAsync(request, session => session.UpdateRoleAsync(roleId, request.Name!.Trim()), cancellationToken);

    [HttpPost("Roles/{roleId:int}/Delete"), AdminJsonRequest]
    public Task<IActionResult> DeleteRole(int roleId, RevisionRequest request, CancellationToken cancellationToken) =>
        MutateAsync(request.ExpectedRevision, session => session.DeleteRoleAsync(roleId), cancellationToken);

    [HttpGet("Members/{userId:int}/Roles")]
    public Task<IActionResult> MemberRoles(int userId, CancellationToken cancellationToken) =>
        ExecuteAsync(session => session.MemberRolesAsync(userId), cancellationToken);

    [HttpPost("Members/{userId:int}/Roles"), AdminJsonRequest]
    public async Task<IActionResult> AssignRoles(int userId, RoleAssignmentRequest request, CancellationToken cancellationToken)
    {
        if (request.RoleIds is not { Length: <= AdminRequestLimits.MaximumAssociationCount } ids ||
            ids.Any(id => id <= 0) || ids.Distinct().Count() != ids.Length)
            return BadRequest();
        return await MutateAsync(request.ExpectedRevision,
            session => session.AssignRolesAsync(userId, ids.Order().ToArray()), cancellationToken);
    }

    private Task<IActionResult> ChangeRoleAsync(RoleNameRequest request, Func<TenantAclSession, Task<TenantRole>> operation,
        CancellationToken cancellationToken) =>
        request.Name?.Trim() is { Length: > 0 and <= 100 }
            ? MutateAsync(request.ExpectedRevision, operation, cancellationToken)
            : Task.FromResult<IActionResult>(BadRequest());

    private Task<IActionResult> MutateAsync<T>(long? revision, Func<TenantAclSession, Task<T>> operation,
        CancellationToken cancellationToken) =>
        revision is >= 0 ? ExecuteAsync(operation, cancellationToken, revision) :
            Task.FromResult<IActionResult>(BadRequest());

    private async Task<IActionResult> ExecuteAsync<T>(Func<TenantAclSession, Task<T>> operation,
        CancellationToken cancellationToken, long? revision = null)
    {
        if (HttpContext.Features.Get<TenantContext>() is not { } tenant)
            return NotFound();
        if (!User.HasScope(ProofAuthentication.AdministrationReadScope) ||
            revision.HasValue && !User.HasScope(ProofAuthentication.AdministrationWriteScope))
            return Forbid();

        var store = HttpContext.RequestServices.GetRequiredService<TenantAclStore>();
        try
        {
            var result = await SecurityAuthorityUnavailableException.ReadAsync(() =>
                store.ExecuteAsync(User, tenant, administration: true, revision, operation, cancellationToken,
                    HttpContext.TraceIdentifier));
            return new JsonResult(result, JSON.Defaults.Strict);
        }
        catch (TenantAclException exception) when (exception.Status == StatusCodes.Status401Unauthorized)
        {
            return ApiBearer.InvalidTokenChallenge();
        }
        catch (TenantAclException exception)
        {
            return StatusCode(exception.Status);
        }
    }

    public sealed record RevisionRequest(long? ExpectedRevision);
    public sealed record RoleNameRequest(long? ExpectedRevision, string? Name);
    public sealed record RoleAssignmentRequest(long? ExpectedRevision, int[]? RoleIds);
}
