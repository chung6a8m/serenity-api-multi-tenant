using Microsoft.Data.SqlClient;
using System.Data;
using System.Diagnostics.Metrics;

namespace SerenityApi.Multitenancy;

internal sealed record TenantCatalogInspection(Guid OrganizationId, Guid TenantId, string State, long SecurityRevision,
    long SchemaVersion);

internal enum TenantLifecycleOperation : byte
{
    Retire = 3,
    Restore = 4,
    Decommission = 5,
    Inspect = 6,
    ApproveDecommission = 7
}

internal sealed class TenantLifecycle(string control, TenantDatabaseMap databases, string? restoreVerifier)
{
    internal const string MeterName = "SerenityApi.Multitenancy";
    private static readonly Meter Meter = new(MeterName);
    private static readonly Counter<long> Operations = Meter.CreateCounter<long>("serenity.tenant.lifecycle.operations");
    private static readonly Counter<long> CatalogFailures = Meter.CreateCounter<long>("serenity.tenant.catalog.failures");

    internal static void RecordOperation(string operation, string outcome) =>
        Operations.Add(1, new KeyValuePair<string, object?>("operation", operation),
            new KeyValuePair<string, object?>("outcome", outcome));

    internal static void RecordCatalogFailure(string reason) =>
        CatalogFailures.Add(1, new KeyValuePair<string, object?>("reason", reason));

    internal async Task<object> ExecuteAsync(TenantLifecycleOperation operation, Guid organization, Guid operationId,
        Guid tenantId, Guid? changeId, CancellationToken cancellationToken)
    {
        var result = await ExecuteSqlAsync(control, operation, organization, operationId, tenantId, changeId,
            null, null, cancellationToken);
        if (result.VerificationKey is null)
            return result.Receipt;

        try
        {
            await using var catalog = new SqlConnection(new SqlConnectionStringBuilder(databases.Resolve(result.VerificationKey))
                { Pooling = false }.ConnectionString);
            await catalog.OpenAsync(cancellationToken);
            await TenantMigrations.LockCatalogAsync(catalog, exclusive: false, cancellationToken);
            var version = await TenantMigrations.VerifyCurrentAsync(catalog, tenantId, cancellationToken);
            if (operation == TenantLifecycleOperation.Inspect)
                return new TenantCatalogInspection(organization, tenantId, result.Receipt.State, result.Receipt.SecurityRevision, version);

            if (result.ExpectedVersion is not { Length: 8 } expected)
                throw new TenantRegistryException("RegistryUnavailable");
            if (string.IsNullOrWhiteSpace(restoreVerifier))
                throw new TenantRegistryException("RegistryRestoreVerifierRequired");
            return (await ExecuteSqlAsync(restoreVerifier, operation, organization, operationId, tenantId, changeId,
                expected, version, cancellationToken, result.ControlCatalog)).Receipt;
        }
        catch (TenantDatabaseException error)
        {
            RecordCatalogFailure(error.Code);
            throw;
        }
        catch (SqlException)
        {
            RecordCatalogFailure("TenantDatabaseUnavailable");
            throw new TenantDatabaseException("TenantDatabaseUnavailable");
        }
    }

    private static async Task<LifecycleResult> ExecuteSqlAsync(string connectionString, TenantLifecycleOperation operation, Guid organization,
        Guid operationId, Guid tenantId, Guid? changeId, byte[]? expectedVersion, long? verifiedSchemaVersion,
        CancellationToken cancellationToken, TenantCatalog? expectedControl = null)
    {
        try
        {
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(cancellationToken);
            var controlCatalog = operation == TenantLifecycleOperation.Restore
                ? await TenantMigrations.ReadCatalogAsync(connection, cancellationToken) : null;
            if (expectedControl is not null && controlCatalog != expectedControl)
                throw new TenantRegistryException("RegistryRestoreVerifierTargetMismatch");
            using var command = new SqlCommand("platform.ApplyTenantLifecycleCommand", connection)
                { CommandType = CommandType.StoredProcedure };
            command.Parameters.Add("@OrganizationId", SqlDbType.UniqueIdentifier).Value = organization;
            command.Parameters.Add("@OperationId", SqlDbType.UniqueIdentifier).Value = operationId;
            command.Parameters.Add("@Operation", SqlDbType.TinyInt).Value = (byte)operation;
            command.Parameters.Add("@TenantId", SqlDbType.UniqueIdentifier).Value = tenantId;
            command.Parameters.Add("@ChangeId", SqlDbType.UniqueIdentifier).Value = (object?)changeId ?? DBNull.Value;
            command.Parameters.Add("@ExpectedVersion", SqlDbType.Binary, 8).Value = (object?)expectedVersion ?? DBNull.Value;
            command.Parameters.Add("@VerifiedSchemaVersion", SqlDbType.BigInt).Value = (object?)verifiedSchemaVersion ?? DBNull.Value;
            await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SingleRow, cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                throw new TenantRegistryException("RegistryUnavailable");
            return new(new(reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetString(3), reader.GetInt64(4),
                reader.GetBoolean(5)), reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetFieldValue<byte[]>(7), controlCatalog);
        }
        catch (SqlException error)
        {
            throw new TenantRegistryException(error.Number switch
            {
                229 or 51103 => "RegistryForbidden",
                51100 => "InvalidRegistryCommand",
                51101 => "RegistryNotFound",
                51102 or 2601 or 2627 => "RegistryConflict",
                51105 => "RegistryApprovalRequired",
                _ => "RegistryUnavailable"
            });
        }
    }

    private sealed record LifecycleResult(TenantRegistryReceipt Receipt, string? VerificationKey, byte[]? ExpectedVersion,
        TenantCatalog? ControlCatalog);
}
