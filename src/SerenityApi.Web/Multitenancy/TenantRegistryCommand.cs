using System.Text.Json;

namespace SerenityApi.Multitenancy;

internal static class TenantRegistryCommand
{
    internal static async Task<int> RunAsync(string[] args, IConfiguration configuration,
        TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        var create = args is ["create", _, _, _, _];
        var suspend = args is ["suspend", _, _, _];
        var tenantId = Guid.Empty;
        if ((!create && !suspend) || !Guid.TryParse(args[1], out var organizationId) ||
            !Guid.TryParse(args[2], out var operationId) ||
            (suspend && !Guid.TryParse(args[3], out tenantId)))
        {
            await error.WriteLineAsync("Usage: --tenant-registry create <organization-id> <operation-id> <code> <display-name>");
            await error.WriteLineAsync("       --tenant-registry suspend <organization-id> <operation-id> <tenant-id>");
            return 2;
        }

        var connectionString = configuration.GetConnectionString("TenantRegistryOperator");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            await error.WriteLineAsync("Configure ConnectionStrings:TenantRegistryOperator.");
            return 1;
        }

        try
        {
            var registry = new TenantRegistry(connectionString);
            var receipt = create
                ? await registry.CreateAsync(organizationId, operationId, args[3], args[4], cancellationToken)
                : await registry.SuspendAsync(organizationId, operationId, tenantId, cancellationToken);
            await output.WriteLineAsync(JsonSerializer.Serialize(receipt));
            return 0;
        }
        catch (TenantRegistryException exception)
        {
            await error.WriteLineAsync(exception.Code);
            return 1;
        }
        catch (ArgumentException)
        {
            await error.WriteLineAsync("Invalid TenantRegistryOperator configuration.");
            return 1;
        }
    }
}
