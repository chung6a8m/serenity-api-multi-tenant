using Microsoft.Data.SqlClient;

namespace SerenityApi.Multitenancy;

internal sealed class TenantConnectionResolver(IHttpContextAccessor accessor, TenantDatabaseMap databases)
{
    internal async Task<SqlConnection> OpenAsync(CancellationToken cancellationToken, bool requireWarehouseAudit = false)
    {
        if (accessor.HttpContext?.Features.Get<TenantContext>() is not { } tenant)
            throw new TenantDatabaseException("VerifiedTenantRequired");

        var connection = new SqlConnection(databases.Resolve(tenant.ConnectionKey));
        var verified = false;
        try
        {
            await connection.OpenAsync(cancellationToken);
            await TenantMigrations.VerifyAsync(connection, tenant.TenantId, cancellationToken, requireWarehouseAudit);
            verified = true;
            return connection;
        }
        catch (SqlException exception)
        {
            throw new TenantDatabaseException("TenantDatabaseUnavailable", exception);
        }
        finally
        {
            if (!verified)
                await connection.DisposeAsync();
        }
    }
}
