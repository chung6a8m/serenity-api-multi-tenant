using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using SerenityApi.Authentication;

namespace SerenityApi.Multitenancy;

// A trusted producer persists these revisions with the authorized work.
internal sealed record TenantWorkBinding(Guid TenantId, long TenantRevision, long OrganizationRevision);

internal sealed class TenantWorkerScope(AuthDbContext database, TenantConnectionResolver connections, TenantMode mode)
{
    internal async Task<T> RunAsync<T>(TenantWorkBinding work, Func<SqlConnection, CancellationToken, Task<T>> execute,
        CancellationToken cancellationToken)
    {
        if (!mode.Enabled || work.TenantId == Guid.Empty)
            throw new TenantDatabaseException("TenantWorkUnavailable");
        // Retain the registry locks until the callback and its tenant-side work finish.
        await using var gate = await database.Database.BeginTransactionAsync(cancellationToken);
        var key = await database.Database.SqlQueryRaw<string>("""
            SELECT t.ConnectionKey AS Value
            FROM platform.Tenants AS t WITH (HOLDLOCK)
            INNER JOIN platform.Organizations AS o WITH (HOLDLOCK) ON t.OrganizationId = o.OrganizationId
            WHERE t.TenantId = @tenantId AND t.State = 'ACTIVE' AND t.ConnectionKey IS NOT NULL AND o.State = 'ACTIVE'
                AND CONVERT(bigint, t.Version) = @tenantRevision AND CONVERT(bigint, o.Version) = @organizationRevision
            """, new SqlParameter("@tenantId", work.TenantId), new SqlParameter("@tenantRevision", work.TenantRevision),
            new SqlParameter("@organizationRevision", work.OrganizationRevision)).SingleOrDefaultAsync(cancellationToken);
        if (key is null)
            throw new TenantDatabaseException("TenantWorkUnavailable");

        await using var catalog = await connections.OpenVerifiedAsync(work.TenantId, key, cancellationToken, requireWarehouseAudit: true);
        var result = await execute(catalog, cancellationToken);
        await gate.CommitAsync(cancellationToken);
        return result;
    }
}
