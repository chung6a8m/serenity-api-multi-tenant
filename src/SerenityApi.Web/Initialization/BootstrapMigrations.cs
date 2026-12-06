using FluentMigrator.Runner;
using SerenityApi.Migrations.DefaultDB;
using SerenityApi.Multitenancy;
using Microsoft.Data.SqlClient;

namespace SerenityApi.Initialization;

public static class BootstrapMigrations
{
    public static void Apply(IServiceProvider services) => Apply(services, targetVersion: null);

    internal static void Apply(IServiceProvider services, long? targetVersion)
    {
        var connection = services.GetRequiredService<ISqlConnections>().TryGetConnectionString("Default");
        if (connection?.ProviderName != "Microsoft.Data.SqlClient" || string.IsNullOrWhiteSpace(connection.ConnectionString))
            throw new InvalidOperationException("Configure ConnectionStrings:Default for the SQL Server database before migrating.");

        var tenantMode = services.GetRequiredService<TenantMode>().Enabled;
        using (var sql = new SqlConnection(connection.ConnectionString))
        {
            sql.Open();
            using var command = sql.CreateCommand();
            command.CommandText = """
                SELECT CASE WHEN OBJECT_ID(N'dbo.TenantDatabaseIdentity', N'U') IS NOT NULL
                    OR (@tenantMode = 1 AND OBJECT_ID(N'dbo.Warehouses', N'U') IS NOT NULL)
                    THEN 1 ELSE 0 END
                """;
            command.Parameters.AddWithValue("@tenantMode", tenantMode);
            if ((int)command.ExecuteScalar()! != 0)
                throw new InvalidOperationException("Database ownership conflicts with the configured migration mode.");
        }

        var userEntityOptions = services.GetRequiredService<IOptions<UserEntityOptions>>();
        ApplyTag(connection.ConnectionString, userEntityOptions, "Default", targetVersion);
        if (!tenantMode)
            ApplyTag(connection.ConnectionString, userEntityOptions, "LegacyWarehouse", targetVersion);
    }

    private static void ApplyTag(string connectionString, IOptions<UserEntityOptions> userEntityOptions,
        string databaseKey, long? targetVersion)
    {
        using var migrationServices = new ServiceCollection()
            .AddLogging()
            .AddFluentMigratorCore()
            .ConfigureRunner(runner => runner.AddSqlServer()
                .WithGlobalConnectionString(connectionString)
                .ScanIn(typeof(DefaultDB_20141103_1400_Initial).Assembly).For.Migrations())
            .Configure<FluentMigrator.Runner.Initialization.RunnerOptions>(options =>
            {
                options.Tags = [TargetDBAttribute.GetTag(databaseKey)];
            })
            .Configure<UserEntityOptions>(options => options.AssignFrom(userEntityOptions))
            .BuildServiceProvider();

        using var scope = migrationServices.CreateScope();
        var runner = scope.ServiceProvider.GetRequiredService<IMigrationRunner>();
        if (targetVersion is { } version)
            runner.MigrateUp(version);
        else
            runner.MigrateUp();
    }
}
