using FluentMigrator.Runner;
using FluentMigrator.Runner.Initialization;
using Microsoft.Data.SqlClient;
using SerenityApi.Migrations.TenantDB;

namespace SerenityApi.Multitenancy;

internal sealed record TenantMigrationTarget(Guid TenantId);

internal static class TenantMigrations
{
    internal const long InitialVersion = 20261206180000;

    internal static async Task<long> ApplyAsync(string target, Guid tenantId, CancellationToken cancellationToken)
    {
        var sql = TenantDatabaseMap.Parse(target);
        await using var guard = new SqlConnection(new SqlConnectionStringBuilder(sql.ConnectionString)
            { Pooling = false }.ConnectionString);
        await guard.OpenAsync(cancellationToken);
        using var command = guard.CreateCommand();
        command.CommandText = """
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock @Resource = N'SerenityApi.TenantMigrations',
                @LockMode = 'Exclusive', @LockOwner = 'Session', @LockTimeout = 10000;
            IF @result < 0 THROW 51110, 'Tenant migration lock unavailable.', 1;

            SELECT CASE WHEN OBJECT_ID(N'dbo.TenantDatabaseIdentity', N'U') IS NOT NULL THEN 1
                WHEN EXISTS (SELECT 1 FROM sys.tables WHERE is_ms_shipped = 0 AND
                    (name <> 'VersionInfo' OR schema_id <> SCHEMA_ID('dbo'))) THEN -1
                WHEN OBJECT_ID(N'dbo.VersionInfo', N'U') IS NOT NULL THEN 2 ELSE 0 END;
            """;
        switch ((int)(await command.ExecuteScalarAsync(cancellationToken))!)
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
        scope.ServiceProvider.GetRequiredService<IMigrationRunner>().MigrateUp();
        return await VerifyAsync(guard, tenantId, cancellationToken);
    }

    internal static async Task<long> VerifyAsync(SqlConnection connection, Guid tenantId, CancellationToken cancellationToken)
    {
        await VerifyIdentityAsync(connection, tenantId, cancellationToken);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT MAX(Version) FROM dbo.VersionInfo
            WHERE EXISTS (SELECT 1 FROM dbo.VersionInfo WHERE Version = @version)
                AND COL_LENGTH(N'dbo.Warehouses', N'Version') IS NOT NULL
            """;
        command.Parameters.AddWithValue("@version", InitialVersion);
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
