using Microsoft.Data.SqlClient;
using System.Data;
using System.Text.Json;

namespace SerenityApi.Multitenancy;

internal sealed record TenantProvisioningReceipt(Guid OrganizationId, Guid TenantId, Guid OperationId,
    string Phase, int Attempts, long? SchemaVersion, string? FailureCode, DateTime UpdatedAtUtc);

internal static class TenantProvisioningCommand
{
    internal static async Task<int> RunAsync(string[] args, IConfiguration configuration, TextWriter output,
        TextWriter error, CancellationToken cancellationToken)
    {
        if (args is ["upgrade", var upgradeId] && Guid.TryParseExact(upgradeId, "D", out var upgradeTenant) &&
            upgradeTenant != Guid.Empty)
            return await UpgradeAsync(configuration, upgradeTenant, output, error, cancellationToken);

        if (args is not [var orgArg, var tenantArg, var operationArg] ||
            !Guid.TryParseExact(orgArg, "D", out var organization) || organization == Guid.Empty ||
            !Guid.TryParseExact(tenantArg, "D", out var tenant) || tenant == Guid.Empty ||
            !Guid.TryParseExact(operationArg, "D", out var operation) || operation == Guid.Empty)
        {
            await error.WriteLineAsync("Usage: --tenant-provision <organization-id> <tenant-id> <operation-id>");
            await error.WriteLineAsync("       --tenant-provision upgrade <tenant-id>");
            return 2;
        }

        try
        {
            var receipt = await ProvisionAsync(configuration, organization, tenant, operation, cancellationToken);
            await output.WriteLineAsync(JsonSerializer.Serialize(receipt));
            return 0;
        }
        catch (Exception exception) when (exception is TenantDatabaseException or SqlException or ArgumentException)
        {
            await error.WriteLineAsync(exception switch
            {
                TenantDatabaseException database => database.Code,
                SqlException { Number: 229 } => "TenantProvisioningForbidden",
                SqlException { Number: 51112 } => "TenantProvisioningNotFound",
                SqlException { Number: 2601 or 2627 or 51113 } => "TenantProvisioningConflict",
                _ => "TenantProvisioningUnavailable"
            });
            return 1;
        }
    }

    private static async Task<int> UpgradeAsync(IConfiguration configuration, Guid tenant, TextWriter output,
        TextWriter error, CancellationToken cancellationToken)
    {
        try
        {
            var key = ProvisioningKey(configuration, tenant);
            var databases = new TenantDatabaseMap(configuration);
            await using var runtime = new SqlConnection(databases.Resolve(key));
            await runtime.OpenAsync(cancellationToken);
            await TenantMigrations.VerifyAsync(runtime, tenant, cancellationToken);
            var catalog = await TenantMigrations.ReadCatalogAsync(runtime, cancellationToken);
            var version = await TenantMigrations.ApplyAsync(databases.ResolveMigration(key), tenant, cancellationToken,
                expectedCatalog: catalog);
            if (await TenantMigrations.VerifyAsync(runtime, tenant, cancellationToken, requireWarehouseAudit: true) != version)
                throw new TenantDatabaseException("TenantDatabaseSchemaUnverified");
            await output.WriteLineAsync(JsonSerializer.Serialize(new { TenantId = tenant, SchemaVersion = version }));
            return 0;
        }
        catch (Exception exception) when (exception is TenantDatabaseException or SqlException or ArgumentException or InvalidOperationException)
        {
            await error.WriteLineAsync((exception as TenantDatabaseException)?.Code ?? "TenantUpgradeUnavailable");
            return 1;
        }
    }

    private static string ProvisioningKey(IConfiguration configuration, Guid tenant) =>
        configuration[$"MultiTenancy:Provisioning:{tenant:D}:Key"] is { } key && TenantDatabaseMap.IsValidKey(key)
            ? key : throw new TenantDatabaseException("TenantProvisioningConfigurationMissing");

    private static async Task<TenantProvisioningReceipt> ProvisionAsync(IConfiguration configuration,
        Guid organization, Guid tenant, Guid operation, CancellationToken cancellationToken)
    {
        if (configuration.GetConnectionString("TenantProvisioningOperator") is not { Length: > 0 } control)
            throw new TenantDatabaseException("TenantProvisioningConfigurationMissing");

        var key = ProvisioningKey(configuration, tenant);
        var databases = new TenantDatabaseMap(configuration);
        var migrationTarget = databases.ResolveMigration(key);
        var runtimeTarget = databases.Resolve(key);
        var controlSettings = new SqlConnectionStringBuilder(control) { Pooling = false, Enlist = false };
        await using var connection = new SqlConnection(controlSettings.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        using (var gate = connection.CreateCommand())
        {
            gate.CommandText = """
                DECLARE @result int;
                EXEC @result = sys.sp_getapplock @Resource = @resource, @LockMode = 'Exclusive',
                    @LockOwner = 'Session', @LockTimeout = 10000;
                IF @result < 0 THROW 51110, 'Tenant provisioning lock unavailable.', 1;
                """;
            gate.Parameters.AddWithValue("@resource", "SerenityApi.Provision:" + tenant.ToString("D").ToUpperInvariant());
            await gate.ExecuteNonQueryAsync(cancellationToken);
        }

        Task<TenantProvisioningReceipt> StepAsync(byte step, long? version = null, string? failure = null) =>
            WriteStepAsync(connection, organization, tenant, operation, key, step, version, failure, cancellationToken);
        var checkpoint = await StepAsync(1);
        if (checkpoint.Phase == "COMPLETED")
            return checkpoint;

        long verifiedVersion;
        try
        {
            if (configuration.GetValue<bool>($"MultiTenancy:Provisioning:{tenant:D}:CreateCatalog"))
                await EnsureCatalogAsync(migrationTarget, cancellationToken);
            var version = await TenantMigrations.ApplyAsync(migrationTarget, tenant, cancellationToken);
            await StepAsync(2, version);

            await using var runtime = new SqlConnection(runtimeTarget);
            await runtime.OpenAsync(cancellationToken);
            verifiedVersion = await TenantMigrations.VerifyAsync(runtime, tenant, cancellationToken, requireWarehouseAudit: true);
        }
        catch (Exception exception) when (exception is TenantDatabaseException or SqlException or InvalidOperationException or ArgumentException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var code = (exception as TenantDatabaseException)?.Code ?? "TenantDatabaseProvisioningFailed";
            await StepAsync(4, failure: code);
            throw new TenantDatabaseException(code);
        }

        return await StepAsync(3, verifiedVersion);
    }

    private static async Task EnsureCatalogAsync(string target, CancellationToken cancellationToken)
    {
        var settings = TenantDatabaseMap.Parse(target);
        var catalog = settings.InitialCatalog;
        settings.InitialCatalog = "master";
        await using var admin = new SqlConnection(settings.ConnectionString);
        await admin.OpenAsync(cancellationToken);
        using var command = admin.CreateCommand();
        command.CommandText = """
            DECLARE @name nvarchar(258) = QUOTENAME(@catalog);
            IF @name IS NULL THROW 51114, 'Invalid tenant catalog identifier.', 1;
            IF DB_ID(@catalog) IS NULL
            BEGIN TRY
                DECLARE @sql nvarchar(300) = CONCAT(N'CREATE DATABASE ', @name);
                EXEC (@sql);
            END TRY
            BEGIN CATCH
                IF ERROR_NUMBER() <> 1801 THROW;
            END CATCH;
            """;
        command.Parameters.Add("@catalog", SqlDbType.NVarChar, 128).Value = catalog;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<TenantProvisioningReceipt> WriteStepAsync(SqlConnection connection,
        Guid organization, Guid tenant, Guid operation, string key, byte step, long? version,
        string? failure, CancellationToken cancellationToken)
    {
        using var command = new SqlCommand("platform.ApplyTenantProvisioningStep", connection)
            { CommandType = CommandType.StoredProcedure };
        command.Parameters.Add("@OrganizationId", SqlDbType.UniqueIdentifier).Value = organization;
        command.Parameters.Add("@TenantId", SqlDbType.UniqueIdentifier).Value = tenant;
        command.Parameters.Add("@OperationId", SqlDbType.UniqueIdentifier).Value = operation;
        command.Parameters.Add("@ConnectionKey", SqlDbType.NVarChar, 128).Value = key;
        command.Parameters.Add("@Step", SqlDbType.TinyInt).Value = step;
        command.Parameters.Add("@SchemaVersion", SqlDbType.BigInt).Value = (object?)version ?? DBNull.Value;
        command.Parameters.Add("@FailureCode", SqlDbType.VarChar, 64).Value = (object?)failure ?? DBNull.Value;
        await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SingleRow, cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            throw new TenantDatabaseException("TenantProvisioningUnavailable");
        return new(reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetString(3), reader.GetInt32(4),
            reader.IsDBNull(5) ? null : reader.GetInt64(5), reader.IsDBNull(6) ? null : reader.GetString(6), reader.GetDateTime(7));
    }
}
