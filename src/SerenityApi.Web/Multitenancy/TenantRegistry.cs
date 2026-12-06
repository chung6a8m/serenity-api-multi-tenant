using Microsoft.Data.SqlClient;
using System.Data;

namespace SerenityApi.Multitenancy;

internal sealed record TenantRegistryReceipt(Guid OrganizationId, Guid OperationId, Guid TenantId,
    string State, long SecurityRevision, bool Changed);

internal sealed class TenantRegistryException(string code) : Exception(code)
{
    internal string Code { get; } = code;
}

internal sealed class TenantRegistry(string connectionString)
{
    internal Task<TenantRegistryReceipt> CreateAsync(Guid organizationId, Guid operationId,
        string code, string displayName, CancellationToken cancellationToken) =>
        ExecuteAsync(organizationId, operationId, 1, null, code, displayName, cancellationToken);

    internal Task<TenantRegistryReceipt> SuspendAsync(Guid organizationId, Guid operationId,
        Guid tenantId, CancellationToken cancellationToken) =>
        ExecuteAsync(organizationId, operationId, 2, tenantId, null, null, cancellationToken);

    private async Task<TenantRegistryReceipt> ExecuteAsync(Guid organizationId, Guid operationId, byte operation,
        Guid? tenantId, string? code, string? displayName, CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(cancellationToken);
            using var command = new SqlCommand("platform.ApplyTenantRegistryCommand", connection)
            {
                CommandType = CommandType.StoredProcedure
            };
            command.Parameters.Add("@OrganizationId", SqlDbType.UniqueIdentifier).Value = organizationId;
            command.Parameters.Add("@OperationId", SqlDbType.UniqueIdentifier).Value = operationId;
            command.Parameters.Add("@Operation", SqlDbType.TinyInt).Value = operation;
            command.Parameters.Add("@TenantId", SqlDbType.UniqueIdentifier).Value = (object?)tenantId ?? DBNull.Value;
            command.Parameters.Add("@Code", SqlDbType.NVarChar, -1).Value = (object?)code ?? DBNull.Value;
            command.Parameters.Add("@DisplayName", SqlDbType.NVarChar, -1).Value = (object?)displayName ?? DBNull.Value;
            await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SingleRow, cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                throw new TenantRegistryException("RegistryUnavailable");
            return new(reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetString(3),
                reader.GetInt64(4), reader.GetBoolean(5));
        }
        catch (SqlException exception)
        {
            throw new TenantRegistryException(exception.Number switch
            {
                229 => "RegistryForbidden",
                51100 => "InvalidRegistryCommand",
                51101 => "RegistryNotFound",
                51102 => "RegistryConflict",
                _ => "RegistryUnavailable"
            });
        }
    }
}
