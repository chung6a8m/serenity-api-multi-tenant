using Microsoft.AspNetCore.Authorization;
using SerenityApi.Multitenancy;

namespace SerenityApi.Warehouse;

public sealed partial class TenantWarehouseEndpoint
{
    [HttpPost, WarehouseJsonRequest, Authorize(Policy = WarehouseEndpoint.WritePolicy)]
    public Task<ActionResult<WarehouseSaveResponse>> Create(WarehouseCreateRequest request,
        [FromServices] WarehouseSaveHandler handler, CancellationToken cancellationToken) =>
        WriteAsync(WarehousePermissionKeys.Create, "Create", async unit =>
        {
            var row = (request.Entity ?? throw WarehouseRequestFields.InvalidRequest()).ToRow(creating: true);
            var result = await handler.CreateAsync(unit, new SaveRequest<WarehouseRow> { Entity = row }, cancellationToken);
            if (result.EntityId is not Guid id || id == Guid.Empty)
                throw new InvalidOperationException("Warehouse creation did not return an ID.");
            return new Mutation<WarehouseSaveResponse>(result, id, handler.Row.ReadOwnerUserId, null, result.Version);
        }, cancellationToken);

    [HttpPost, WarehouseJsonRequest, Authorize(Policy = WarehouseEndpoint.WritePolicy)]
    public Task<ActionResult<WarehouseSaveResponse>> Update(WarehouseUpdateRequest request,
        [FromServices] WarehouseSaveHandler handler, CancellationToken cancellationToken) =>
        WriteAsync(WarehousePermissionKeys.Update, "Update", async unit =>
        {
            var id = WarehouseRequestFields.ParseWriteId(request.EntityId);
            var version = WarehouseRequestFields.ParseWriteId(request.Version);
            var row = (request.Entity ?? throw WarehouseRequestFields.InvalidRequest()).ToRow(creating: false);
            row.Version = version;
            var result = await handler.UpdateAsync(unit, new SaveRequest<WarehouseRow> { EntityId = id, Entity = row },
                cancellationToken);
            var previous = handler.Old ?? throw new InvalidOperationException("Warehouse update did not load the previous row.");
            return new Mutation<WarehouseSaveResponse>(result, id, previous.ReadOwnerUserId, version, result.Version);
        }, cancellationToken);

    [HttpPost, WarehouseJsonRequest, Authorize(Policy = WarehouseEndpoint.WritePolicy)]
    public Task<ActionResult<ServiceResponse>> Delete(WarehouseDeleteRequest request,
        [FromServices] WarehouseDeleteHandler handler, CancellationToken cancellationToken) =>
        WriteAsync(WarehousePermissionKeys.Delete, "Delete", async unit =>
        {
            var id = WarehouseRequestFields.ParseWriteId(request.EntityId);
            var version = WarehouseRequestFields.ParseWriteId(request.Version);
            await handler.DeleteAsync(unit, new WarehouseDeleteVersionRequest { EntityId = id, Version = version },
                cancellationToken);
            return new Mutation<ServiceResponse>(new ServiceResponse(), id, handler.Row.ReadOwnerUserId, version,
                ResultVersion: null);
        }, cancellationToken);

    private Task<ActionResult<T>> WriteAsync<T>(string permission, string operation, Func<IUnitOfWork, Task<Mutation<T>>> mutate,
        CancellationToken cancellationToken) =>
        ExecuteAsync(async (connection, authority) =>
        {
            await using var unit = new UnitOfWork(connection);
            var mutation = await mutate(unit);
            var audited = await SqlMapper.ExecuteAsync(unit.Connection, """
                INSERT dbo.WarehouseMutationAudit (
                    TenantId, OrganizationId, WarehouseId, Operation, ActorUserId, OwnerUserId, ClientId, CorrelationId,
                    PreviousVersion, ResultVersion)
                VALUES (
                    @TenantId, @OrganizationId, @WarehouseId, @operation, @ActorUserId, @OwnerUserId, @ClientId, @CorrelationId,
                    @PreviousVersion, @ResultVersion)
                """, new
            {
                authority.TenantId,
                authority.OrganizationId,
                mutation.WarehouseId,
                operation,
                authority.ActorUserId,
                mutation.OwnerUserId,
                authority.ClientId,
                authority.CorrelationId,
                mutation.PreviousVersion,
                mutation.ResultVersion
            }, cancellationToken: cancellationToken);
            if (audited != 1)
                throw new TenantDatabaseException("WarehouseAuditNotRecorded");
            await authority.DataCommit.CommitAsync(unit, cancellationToken);
            return mutation.Body;
        }, cancellationToken, permission);

    private sealed record Mutation<T>(T Body, Guid WarehouseId, int? OwnerUserId, Guid? PreviousVersion, Guid? ResultVersion);
}
