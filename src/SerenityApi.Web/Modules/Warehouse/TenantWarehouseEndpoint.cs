using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Cors;
using Microsoft.Data.SqlClient;
using SerenityApi.Authentication;
using SerenityApi.Initialization;
using SerenityApi.Lookups;
using SerenityApi.Multitenancy;
using System.Security.Claims;

namespace SerenityApi.Warehouse;

internal sealed record TenantWarehouseGrants(ClaimsPrincipal Principal, string[] Permissions);

[Route("api/v1/Warehouse/[action]")]
[ApiExplorerSettings(IgnoreApi = true)]
[EnableCors(ProofAuthentication.WebProbeCorsPolicy)]
[Authorize(Policy = WarehouseEndpoint.ReadPolicy)]
[IgnoreAntiforgeryToken]
[ApiServiceErrors]
public sealed partial class TenantWarehouseEndpoint : ServiceEndpoint
{
    [HttpPost, WarehouseJsonRequest]
    public Task<ActionResult<ListResponse<WarehouseRow>>> List(WarehouseListRequest request,
        [FromServices] WarehouseListHandler handler, CancellationToken cancellationToken) =>
        ExecuteAsync(connection => handler.ListAsync(connection, request.ToListRequest(), cancellationToken), cancellationToken);

    [HttpPost, WarehouseJsonRequest]
    public Task<ActionResult<RetrieveResponse<WarehouseRow>>> Retrieve(WarehouseRetrieveRequest request,
        [FromServices] WarehouseRetrieveHandler handler, CancellationToken cancellationToken) =>
        ExecuteAsync(connection => handler.RetrieveAsync(connection, request.ToRetrieveRequest(), cancellationToken), cancellationToken);

    [HttpPost, WarehouseJsonRequest]
    public Task<ActionResult<WarehouseLookupResponse>> Lookup(WarehouseLookupRequest request,
        [FromServices] WarehouseLookupSource source, CancellationToken cancellationToken) =>
        ExecuteAsync(async connection =>
        {
            var page = await LookupExecutor.ReadAsync<WarehouseLookupItem>(source, connection, request.Search, request.Skip,
                request.Take, int.MaxValue, WarehouseRequestFields.InvalidRequest, cancellationToken);
            return new WarehouseLookupResponse(page.Entities, page.Skip, page.Take, page.More);
        }, cancellationToken);

    private async Task<ActionResult<T>> ExecuteAsync<T>(Func<WrappedConnection, Task<T>> operation,
        CancellationToken cancellationToken)
    {
        if (HttpContext.Features.Get<TenantContext>() is not { } tenant)
            return ApiBearer.InvalidTokenChallenge();

        var services = HttpContext.RequestServices;
        var authority = services.GetRequiredService<TenantAclStore>();
        try
        {
            var result = await authority.ExecuteAsync(User, tenant, administration: false, expectedRevision: null,
                async session =>
                {
                    if (!session.Permissions.Contains(WarehousePermissionKeys.Read, StringComparer.Ordinal))
                        throw new TenantAclException(StatusCodes.Status403Forbidden);

                    // The Serenity handlers consume the same permissions checked before routing.
                    HttpContext.Features.Set(new TenantWarehouseGrants(User, session.Permissions));
                    try
                    {
                        var sql = await services.GetRequiredService<TenantConnectionResolver>()
                            .OpenAsync(cancellationToken);
                        await using var connection = new WrappedConnection(sql, SqlServer2012Dialect.Instance);
                        connection.SetCommandTimeout(WarehouseEndpoint.QueryTimeoutSeconds);
                        return await operation(connection);
                    }
                    catch (SqlException)
                    {
                        // Keep provider details and the tenant catalog out of the HTTP response.
                        throw new TenantDatabaseException("TenantDatabaseUnavailable");
                    }
                    finally
                    {
                        HttpContext.Features.Set<TenantWarehouseGrants>(null);
                    }
                }, cancellationToken);
            return new Result<T>(result.Data);
        }
        catch (TenantAclException exception) when (exception.Status == StatusCodes.Status401Unauthorized)
        {
            return ApiBearer.InvalidTokenChallenge();
        }
        catch (TenantAclException exception)
        {
            return StatusCode(exception.Status);
        }
        catch (Exception exception) when (exception is not TenantDatabaseException &&
            SecurityAuthorityUnavailableException.IsSqlFailure(exception))
        {
            throw new SecurityAuthorityUnavailableException(exception);
        }
    }
}
