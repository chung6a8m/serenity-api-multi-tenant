using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using OpenIddict.Validation.AspNetCore;
using SerenityApi.Administration;
using SerenityApi.Authentication;
using SerenityApi.Multitenancy;
using SerenityApi.Warehouse;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SerenityApi.Initialization;

internal static partial class ApiOpenApiDocument
{
    private sealed record TenantPublication(Operation Operation, ApiOperationCapabilities.Requirements Requirements,
        JsonObject[] Parameters);

    private static async Task<string> BuildTenantJsonAsync(WebApplication app)
    {
        var catalog = TenantPublications();
        var explorer = app.Services.GetRequiredService<IApiDescriptionGroupCollectionProvider>();
        var policies = app.Services.GetRequiredService<IAuthorizationPolicyProvider>();
        var paths = new JsonObject();
        var found = new HashSet<string>(StringComparer.Ordinal);
        var endpoints = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.RoutePattern.RawText?.StartsWith("api/v1/", StringComparison.OrdinalIgnoreCase) == true)
            .OrderBy(endpoint => endpoint.RoutePattern.RawText, StringComparer.Ordinal)
            .ThenBy(endpoint => endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.SingleOrDefault(), StringComparer.Ordinal);
        foreach (var endpoint in endpoints)
        {
            var controller = endpoint.Metadata.GetMetadata<ControllerActionDescriptor>();
            if (controller is null || !catalog.TryGetValue((controller.ControllerTypeInfo.AsType(), controller.MethodInfo.Name),
                out var publication))
                throw new InvalidOperationException($"Unknown tenant API route '{endpoint.RoutePattern.RawText}'.");
            var operation = publication.Operation;
            var route = endpoint.RoutePattern.RawText!;
            var methods = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods;
            if (methods?.Count != 1 || !found.Add(operation.Id))
                throw new InvalidOperationException($"Invalid mapping for tenant API operation '{operation.Id}'.");
            var authorization = await AuthorizationPolicy.CombineAsync(policies,
                endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>(), endpoint.Metadata.GetOrderedMetadata<AuthorizationPolicy>());
            if (endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null || authorization?.AuthenticationSchemes is not
                [OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme])
                throw new InvalidOperationException($"Tenant API operation '{operation.Id}' must use the bearer scheme.");

            if (operation.BodyType is { } expected)
            {
                var description = explorer.ApiDescriptionGroups.Items.SelectMany(group => group.Items)
                    .SingleOrDefault(api => api.ActionDescriptor.Id == controller.Id && api.HttpMethod == methods[0]);
                var input = description?.ParameterDescriptions.Where(parameter => parameter.Source == BindingSource.Body).ToArray();
                if (input is not [{ Type: var type }] || type != expected ||
                    description!.SupportedRequestFormats.All(format => format.MediaType != "application/json"))
                    throw new InvalidOperationException($"Invalid JSON binding for tenant API operation '{operation.Id}'.");
            }
            var declaredPath = publication.Parameters.Where(parameter => (string?)parameter["in"] == "path")
                .Select(parameter => (string?)parameter["name"]).ToArray();
            if (!declaredPath.SequenceEqual(endpoint.RoutePattern.Parameters.Select(parameter => parameter.Name), StringComparer.Ordinal))
                throw new InvalidOperationException($"Invalid route parameters for tenant API operation '{operation.Id}'.");
            foreach (var parameter in endpoint.RoutePattern.Parameters)
                route = route.Replace("{" + parameter.Name + ":int}", "{" + parameter.Name + "}", StringComparison.Ordinal);

            var document = Describe(operation, publication.Requirements);
            if (publication.Parameters.Length > 0)
                document["parameters"] = new JsonArray(publication.Parameters.Select(parameter => (JsonNode)parameter.DeepClone()).ToArray());
            if (operation.Administration && methods[0] == HttpMethods.Get)
            {
                var responses = document["responses"]!.AsObject();
                if (operation.Id == "GetTenantRoleReference")
                    responses["413"]!["description"] = "The tenant role catalog exceeds the reference limit.";
                else
                    responses.Remove("413");
                if (publication.Parameters.Any(parameter => (string?)parameter["in"] == "query"))
                {
                    var invalid = responses["403"]!.DeepClone();
                    invalid["description"] = "Invalid query arguments.";
                    responses["400"] = invalid;
                }
            }

            if (paths["/" + route] is not JsonObject methodsObject)
                paths["/" + route] = methodsObject = new JsonObject();
            methodsObject.Add(methods[0].ToLowerInvariant(), document);
        }
        if (found.Count != catalog.Count)
            throw new InvalidOperationException("One or more tenant API operations are missing.");

        var root = new JsonObject
        {
            ["openapi"] = "3.1.0",
            ["info"] = new JsonObject
            {
                ["title"] = "Serenity API Tenant",
                ["version"] = "1.0.0",
                ["description"] = "Tenant data and permissions use the tenant bound to the bearer. Changing tenant requires a new authorization."
            },
            ["x-tenant-selection"] = new JsonObject
            {
                ["authorizationEndpoint"] = "/connect/authorize",
                ["tokenEndpoint"] = "/connect/token",
                ["parameter"] = "tenant",
                ["schema"] = TenantParameterType("uuid"),
                ["required"] = true,
                ["pkceMethod"] = "S256",
                ["verificationPath"] = "/api/v1/me",
                ["description"] = "Send tenant only in the authorize request. Match the returned TenantId and ClientId before using or storing credentials."
            },
            ["paths"] = paths,
            ["components"] = new JsonObject
            {
                ["securitySchemes"] = new JsonObject
                {
                    ["Bearer"] = new JsonObject { ["type"] = "http", ["scheme"] = "bearer" }
                },
                ["schemas"] = ApiOpenApiSchemas.CreateTenant()
            }
        };
        return root.ToJsonString(new JsonSerializerOptions(JsonSerializerOptions.Default)
            { WriteIndented = true, NewLine = "\n" }) + "\n";
    }

    private static Dictionary<(Type, string), TenantPublication> TenantPublications()
    {
        var catalog = new Dictionary<(Type, string), TenantPublication>();
        foreach (var ((controller, action), baseline) in Operations)
        {
            if (controller != typeof(WarehouseEndpoint) && controller != typeof(MeController) &&
                controller != typeof(SessionController))
                continue;
            var operation = controller == typeof(MeController) ? baseline with { Response = "TenantMeResponse" } : baseline;
            catalog.Add((controller == typeof(WarehouseEndpoint) ? typeof(TenantWarehouseEndpoint) : controller, action),
                new(operation, ApiOperationCapabilities.ForOperation(operation.Id), []));
        }
        AddAdmin(nameof(TenantAdministrationController.Members), "ListTenantMembers", "TenantMemberPage", parameters: [Query("after", TenantParameterType("int32", 0))]);
        AddAdmin(nameof(TenantAdministrationController.Member), "RetrieveTenantMember", "TenantMemberResult", parameters: [Path("userId")]);
        AddAdmin(nameof(TenantAdministrationController.Roles), "ListTenantRoles", "TenantRolePage", parameters: [Query("after", TenantParameterType("int32", 0))]);
        AddAdmin(nameof(TenantAdministrationController.Role), "RetrieveTenantRole", "TenantRoleResult", parameters: [Path("roleId")]);
        AddAdmin(nameof(TenantAdministrationController.CreateRole), "CreateTenantRole", "TenantRoleResult", "TenantRoleNameInput",
            typeof(TenantAdministrationController.RoleNameRequest));
        AddAdmin(nameof(TenantAdministrationController.UpdateRole), "UpdateTenantRole", "TenantRoleResult", "TenantRoleNameInput",
            typeof(TenantAdministrationController.RoleNameRequest), Path("roleId"));
        AddAdmin(nameof(TenantAdministrationController.DeleteRole), "DeleteTenantRole", "TenantRoleResult", "TenantRevisionInput",
            typeof(TenantAdministrationController.RevisionRequest), Path("roleId"));
        AddAdmin(nameof(TenantAdministrationController.MemberRoles), "ListTenantMemberRoles", "TenantMemberRolesResult", parameters: [Path("userId")]);
        AddAdmin(nameof(TenantAdministrationController.AssignRoles), "AssignTenantMemberRoles", "TenantMemberRolesResult", "TenantRoleAssignmentInput",
            typeof(TenantAdministrationController.RoleAssignmentRequest), Path("userId"));
        AddAdmin(nameof(TenantAdministrationController.RoleLookup), "LookupTenantRoles", "TenantRoleLookupResult", parameters:
            [Query("skip", TenantParameterType("int32", 0, AdminRequestLimits.MaximumPageSkip)), Query("take", TenantParameterType("int32", 1, 200)),
             Query("search", TenantParameterType(maxLength: 100))]);
        AddAdmin(nameof(TenantAdministrationController.RoleReference), "GetTenantRoleReference", "TenantRoleReferenceResult",
            parameters: [Query("knownRevision", TenantParameterType(maxLength: 64))]);
        AddAdmin(nameof(TenantAdministrationController.PermissionTree), "GetTenantPermissionTree", "TenantPermissionTreeResult");
        AddAdmin(nameof(TenantAdministrationController.RolePermissions), "ListTenantRolePermissions", "TenantRolePermissionsResult", parameters: [Path("roleId")]);
        AddAdmin(nameof(TenantAdministrationController.MemberPermissions), "ListTenantMemberPermissions", "TenantMemberPermissionsResult", parameters: [Path("userId")]);
        AddAdmin(nameof(TenantAdministrationController.ChangeRolePermission), "ChangeTenantRolePermission", "TenantPermissionChangeResult", "TenantRolePermissionInput",
            typeof(TenantAdministrationController.PermissionRequest), Path("roleId"));
        AddAdmin(nameof(TenantAdministrationController.ChangeMemberPermission), "ChangeTenantMemberPermission", "TenantPermissionChangeResult", "TenantMemberPermissionInput",
            typeof(TenantAdministrationController.PermissionRequest), Path("userId"));
        return catalog;

        void AddAdmin(string action, string id, string response, string? request = null, Type? body = null, params JsonObject[] parameters)
        {
            var write = body is not null;
            var operation = new Operation(id, response, !write, request, true,
                BodyType: body, Administration: true, Conflict: write ? "Permission revision conflict or duplicate role name." : null);
            catalog.Add((typeof(TenantAdministrationController), action), new(operation,
                new(write ? [ProofAuthentication.AdministrationReadScope, ProofAuthentication.AdministrationWriteScope] :
                    [ProofAuthentication.AdministrationReadScope], [TenantPermissions.Manage]), parameters));
        }
    }

    private static JsonObject Path(string name) => new()
    {
        ["name"] = name, ["in"] = "path", ["required"] = true, ["schema"] = TenantParameterType("int32", 1)
    };

    private static JsonObject Query(string name, JsonObject schema) => new()
    {
        ["name"] = name, ["in"] = "query", ["required"] = false, ["schema"] = schema
    };

    private static JsonObject TenantParameterType(string? format = null, int? minimum = null, int? maximum = null,
        int? maxLength = null)
    {
        var schema = new JsonObject { ["type"] = format == "int32" ? "integer" : "string" };
        if (format is not null) schema["format"] = format;
        if (minimum.HasValue) schema["minimum"] = minimum.Value;
        if (maximum.HasValue) schema["maximum"] = maximum.Value;
        if (maxLength.HasValue) schema["maxLength"] = maxLength.Value;
        return schema;
    }
}
