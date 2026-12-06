using System.Text.Json;

namespace SerenityApi.Multitenancy;

internal static class TenantRegistryCommand
{
    internal static async Task<int> RunAsync(string[] args, IConfiguration configuration,
        TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        var action = args switch
        {
            ["create", _, _, _, _] => "create",
            ["suspend" or "retire" or "inspect", _, _, _] => args[0],
            ["restore" or "decommission" or "approve-decommission", _, _, _, _] => args[0],
            _ => null
        };
        var requiresChange = action is "restore" or "decommission" or "approve-decommission";
        var changeId = Guid.Empty;
        var tenantId = Guid.Empty;
        if (action is null || !Guid.TryParse(args[1], out var organizationId) ||
            !Guid.TryParse(args[2], out var operationId) ||
            (action != "create" && !Guid.TryParse(args[3], out tenantId)) ||
            (requiresChange && (!Guid.TryParse(args[4], out changeId) || changeId == Guid.Empty)))
        {
            await error.WriteLineAsync("Usage: --tenant-registry create <organization-id> <operation-id> <code> <display-name>");
            await error.WriteLineAsync("       --tenant-registry suspend|retire|inspect <organization-id> <operation-id> <tenant-id>");
            await error.WriteLineAsync("       --tenant-registry restore|approve-decommission|decommission <organization-id> <operation-id> <tenant-id> <change-id>");
            return 2;
        }

        var operatorSetting = action switch
        {
            "restore" or "inspect" => "TenantRestoreOperator",
            "decommission" => "TenantDecommissionOperator",
            "approve-decommission" => "TenantDecommissionApprover",
            _ => "TenantRegistryOperator"
        };
        var connectionString = configuration.GetConnectionString(operatorSetting);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            await error.WriteLineAsync($"Configure ConnectionStrings:{operatorSetting}.");
            TenantLifecycle.RecordOperation(action, "configuration");
            return 1;
        }

        try
        {
            object receipt;
            if (action is "create" or "suspend")
            {
                var registry = new TenantRegistry(connectionString);
                receipt = action == "create"
                    ? await registry.CreateAsync(organizationId, operationId, args[3], args[4], cancellationToken)
                    : await registry.SuspendAsync(organizationId, operationId, tenantId, cancellationToken);
            }
            else
            {
                var operation = action switch
                {
                    "retire" => TenantLifecycleOperation.Retire,
                    "restore" => TenantLifecycleOperation.Restore,
                    "decommission" => TenantLifecycleOperation.Decommission,
                    "approve-decommission" => TenantLifecycleOperation.ApproveDecommission,
                    _ => TenantLifecycleOperation.Inspect
                };
                receipt = await new TenantLifecycle(connectionString, new TenantDatabaseMap(configuration),
                    configuration.GetConnectionString("TenantRestoreVerifier")).ExecuteAsync(
                    operation, organizationId, operationId, tenantId, requiresChange ? changeId : null, cancellationToken);
            }
            await output.WriteLineAsync(JsonSerializer.Serialize(receipt));
            TenantLifecycle.RecordOperation(action, "success");
            return 0;
        }
        catch (TenantRegistryException exception)
        {
            await error.WriteLineAsync(exception.Code);
            TenantLifecycle.RecordOperation(action, exception.Code);
            return 1;
        }
        catch (TenantDatabaseException exception)
        {
            await error.WriteLineAsync(exception.Code);
            TenantLifecycle.RecordOperation(action, exception.Code);
            return 1;
        }
        catch (ArgumentException)
        {
            await error.WriteLineAsync($"Invalid {operatorSetting} configuration.");
            TenantLifecycle.RecordOperation(action, "configuration");
            return 1;
        }
    }
}
