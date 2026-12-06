using FluentMigrator.Runner;
using FluentMigrator.Runner.Initialization;
using Microsoft.Data.SqlClient;
using SerenityApi.Migrations.TenantDB;

namespace SerenityApi.Multitenancy;

internal sealed record TenantMigrationTarget(Guid TenantId);
internal sealed record TenantCatalog(string Server, string Name, int Id);

internal static class TenantMigrations
{
    internal const long InitialVersion = 20261206180000;
    internal const long WarehouseAuditVersion = 20261206220000;

    internal static async Task<long> VerifyCurrentAsync(SqlConnection connection, Guid tenantId, CancellationToken cancellationToken)
    {
        var version = await VerifyAsync(connection, tenantId, cancellationToken, requireWarehouseAudit: true);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT CONVERT(bit, CASE WHEN NOT EXISTS (
                SELECT 1 FROM (VALUES
                    (N'dbo.Warehouses', N'WarehouseId'), (N'dbo.Warehouses', N'Code'),
                    (N'dbo.Warehouses', N'Name'), (N'dbo.Warehouses', N'Note'), (N'dbo.Warehouses', N'ReadOwnerUserId'),
                    (N'dbo.Warehouses', N'IsActive'), (N'dbo.Warehouses', N'CreatedAtUtc'), (N'dbo.Warehouses', N'CreatedByUserId'),
                    (N'dbo.Warehouses', N'UpdatedAtUtc'), (N'dbo.Warehouses', N'UpdatedByUserId'),
                    (N'dbo.WarehouseMutationAudit', N'AuditId'), (N'dbo.WarehouseMutationAudit', N'TenantId'),
                    (N'dbo.WarehouseMutationAudit', N'OrganizationId'), (N'dbo.WarehouseMutationAudit', N'WarehouseId'),
                    (N'dbo.WarehouseMutationAudit', N'Operation'), (N'dbo.WarehouseMutationAudit', N'ActorUserId'),
                    (N'dbo.WarehouseMutationAudit', N'OwnerUserId'), (N'dbo.WarehouseMutationAudit', N'ClientId'),
                    (N'dbo.WarehouseMutationAudit', N'CorrelationId'), (N'dbo.WarehouseMutationAudit', N'PreviousVersion'),
                    (N'dbo.WarehouseMutationAudit', N'RecordedAtUtc')
                ) AS expected(table_name, column_name) WHERE COL_LENGTH(table_name, column_name) IS NULL
            ) AND EXISTS (
                SELECT 1 FROM sys.indexes AS i WHERE i.object_id = OBJECT_ID(N'dbo.Warehouses')
                    AND i.name = N'UQ_Warehouses_Code' AND i.is_unique = 1 AND i.is_disabled = 0 AND i.has_filter = 0
                    AND EXISTS (SELECT 1 FROM sys.index_columns AS c
                        WHERE c.object_id = i.object_id AND c.index_id = i.index_id
                            AND c.key_ordinal = 1 AND COL_NAME(c.object_id, c.column_id) = N'Code')
                    AND NOT EXISTS (SELECT 1 FROM sys.index_columns AS c
                        WHERE c.object_id = i.object_id AND c.index_id = i.index_id AND c.key_ordinal > 1)
            ) AND EXISTS (
                SELECT 1 FROM sys.foreign_keys WHERE parent_object_id = OBJECT_ID(N'dbo.WarehouseMutationAudit')
                    AND name = N'FK_WarehouseMutationAudit_Tenant' AND is_disabled = 0 AND is_not_trusted = 0
                    AND referenced_object_id = OBJECT_ID(N'dbo.TenantDatabaseIdentity')
            ) AND EXISTS (
                SELECT 1 FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID(N'dbo.WarehouseMutationAudit')
                    AND name = N'CK_WarehouseMutationAudit_Versions' AND is_disabled = 0 AND is_not_trusted = 0
            ) THEN 1 ELSE 0 END)
            """;
        if (version != WarehouseAuditVersion || await command.ExecuteScalarAsync(cancellationToken) is not true)
            throw new TenantDatabaseException("TenantDatabaseSchemaUnverified");
        return version;
    }

    internal static async Task<long> ApplyAsync(string target, Guid tenantId, CancellationToken cancellationToken,
        long? targetVersion = null, TenantCatalog? expectedCatalog = null)
    {
        var sql = TenantDatabaseMap.Parse(target);
        await using var guard = new SqlConnection(new SqlConnectionStringBuilder(sql.ConnectionString)
            { Pooling = false }.ConnectionString);
        await guard.OpenAsync(cancellationToken);
        await LockCatalogAsync(guard, exclusive: true, cancellationToken);
        using var command = guard.CreateCommand();
        command.CommandText = """
            SELECT CASE WHEN OBJECT_ID(N'dbo.TenantDatabaseIdentity', N'U') IS NOT NULL THEN 1
                WHEN EXISTS (SELECT 1 FROM sys.tables WHERE is_ms_shipped = 0 AND
                    (name <> 'VersionInfo' OR schema_id <> SCHEMA_ID('dbo'))) THEN -1
                WHEN OBJECT_ID(N'dbo.VersionInfo', N'U') IS NOT NULL THEN 2 ELSE 0 END;
            """;
        var state = (int)(await command.ExecuteScalarAsync(cancellationToken))!;
        if (expectedCatalog is not null && state != 1)
            throw new TenantDatabaseException("TenantDatabaseIdentityMissing");
        switch (state)
        {
            case 1:
                await VerifyIdentityAsync(guard, tenantId, cancellationToken);
                break;
            case -1:
                throw new TenantDatabaseException("TenantDatabaseNotEmpty");
            case 2:
                command.CommandText = "SELECT COUNT_BIG(*) FROM dbo.VersionInfo";
                if (await command.ExecuteScalarAsync(cancellationToken) is not 0L)
                    throw new TenantDatabaseException("TenantDatabaseIdentityMissing");
                break;
        }

        if (expectedCatalog is not null && await ReadCatalogAsync(guard, cancellationToken) != expectedCatalog)
            throw new TenantDatabaseException("TenantDatabaseTargetMismatch");

        using var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton(new TenantMigrationTarget(tenantId))
            .AddFluentMigratorCore()
            .ConfigureRunner(runner => runner.AddSqlServer().WithGlobalConnectionString(sql.ConnectionString)
                .ScanIn(typeof(TenantDB_20261206_1800_Initial).Assembly).For.Migrations())
            .Configure<RunnerOptions>(options =>
            {
                options.Tags = [TargetDBAttribute.GetTag("Tenant")];
                options.TransactionPerSession = true;
            })
            .BuildServiceProvider();
        using var scope = services.CreateScope();
        cancellationToken.ThrowIfCancellationRequested();
        var runner = scope.ServiceProvider.GetRequiredService<IMigrationRunner>();
        if (targetVersion is { } version)
            runner.MigrateUp(version);
        else
            runner.MigrateUp();
        return await VerifyAsync(guard, tenantId, cancellationToken,
            requireWarehouseAudit: targetVersion is null or >= WarehouseAuditVersion);
    }

    // The caller owns an unpooled session and keeps it open until the guarded operation completes.
    internal static async Task LockCatalogAsync(SqlConnection connection, bool exclusive, CancellationToken cancellationToken)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock @Resource = N'SerenityApi.TenantMigrations',
                @LockMode = @mode, @LockOwner = 'Session', @LockTimeout = 10000;
            IF @result < 0 THROW 51110, 'Tenant migration lock unavailable.', 1;
            """;
        command.Parameters.Add("@mode", System.Data.SqlDbType.NVarChar, 32).Value = exclusive ? "Exclusive" : "Shared";
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    internal static async Task<TenantCatalog> ReadCatalogAsync(SqlConnection connection, CancellationToken cancellationToken)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT CONVERT(nvarchar(128), SERVERPROPERTY(N'ServerName')), DB_NAME(), CONVERT(int, DB_ID())";
        await using var reader = await command.ExecuteReaderAsync(System.Data.CommandBehavior.SingleRow, cancellationToken);
        if (!await reader.ReadAsync(cancellationToken) || reader.IsDBNull(0))
            throw new TenantDatabaseException("TenantDatabaseIdentityMissing");
        return new(reader.GetString(0), reader.GetString(1), reader.GetInt32(2));
    }

    internal static async Task<long> VerifyAsync(SqlConnection connection, Guid tenantId, CancellationToken cancellationToken,
        bool requireWarehouseAudit = false)
    {
        await VerifyIdentityAsync(connection, tenantId, cancellationToken);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT MAX(Version) FROM dbo.VersionInfo
            WHERE EXISTS (SELECT 1 FROM dbo.VersionInfo WHERE Version = @version)
                AND COL_LENGTH(N'dbo.Warehouses', N'Version') IS NOT NULL
                AND (@requireWarehouseAudit = 0 OR (
                    EXISTS (SELECT 1 FROM dbo.VersionInfo WHERE Version = @warehouseAuditVersion)
                    AND COL_LENGTH(N'dbo.WarehouseMutationAudit', N'ResultVersion') IS NOT NULL))
            """;
        command.Parameters.AddWithValue("@version", InitialVersion);
        command.Parameters.AddWithValue("@requireWarehouseAudit", requireWarehouseAudit);
        command.Parameters.AddWithValue("@warehouseAuditVersion", WarehouseAuditVersion);
        return await command.ExecuteScalarAsync(cancellationToken) is long version ? version :
            throw new TenantDatabaseException("TenantDatabaseSchemaUnverified");
    }

    private static async Task VerifyIdentityAsync(SqlConnection connection, Guid tenantId, CancellationToken cancellationToken)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT TenantId FROM dbo.TenantDatabaseIdentity WHERE Id = 1";
        if (await command.ExecuteScalarAsync(cancellationToken) is not Guid identity || identity != tenantId)
            throw new TenantDatabaseException("TenantDatabaseIdentityMismatch");
    }
}
