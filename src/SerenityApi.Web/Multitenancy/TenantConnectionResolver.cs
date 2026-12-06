using Microsoft.Data.SqlClient;

namespace SerenityApi.Multitenancy;

internal sealed class TenantConnectionResolver(IHttpContextAccessor accessor, TenantDatabaseMap databases)
{
    internal Task<SqlConnection> OpenAsync(CancellationToken cancellationToken, bool requireWarehouseAudit = false)
    {
        if (accessor.HttpContext?.Features.Get<TenantContext>() is not { } tenant)
            throw new TenantDatabaseException("VerifiedTenantRequired");

        return OpenVerifiedAsync(tenant.TenantId, tenant.ConnectionKey, cancellationToken, requireWarehouseAudit);
    }

    internal async Task<SqlConnection> OpenVerifiedAsync(Guid tenantId, string connectionKey, CancellationToken cancellationToken,
        bool requireWarehouseAudit)
    {
        SqlConnection? connection = null;
        var verified = false;
        try
        {
            connection = new(databases.Resolve(connectionKey));
            await connection.OpenAsync(cancellationToken);
            await TenantMigrations.VerifyAsync(connection, tenantId, cancellationToken, requireWarehouseAudit);
            verified = true;
            return connection;
        }
        catch (SqlException exception)
        {
            TenantLifecycle.RecordCatalogFailure("TenantDatabaseUnavailable");
            throw new TenantDatabaseException("TenantDatabaseUnavailable", exception);
        }
        catch (TenantDatabaseException exception)
        {
            TenantLifecycle.RecordCatalogFailure(exception.Code);
            throw;
        }
        finally
        {
            if (!verified && connection is not null)
                await connection.DisposeAsync();
        }
    }
}
