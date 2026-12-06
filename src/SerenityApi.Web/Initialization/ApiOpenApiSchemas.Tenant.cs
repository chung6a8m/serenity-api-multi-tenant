using System.Text.Json.Nodes;
using SerenityApi.Administration;

namespace SerenityApi.Initialization;

internal static partial class ApiOpenApiSchemas
{
    internal static JsonObject CreateTenant()
    {
        var schemas = new JsonObject();
        var baseline = Create();
        foreach (var (name, value) in baseline)
            if (name.StartsWith("Warehouse", StringComparison.Ordinal) || name is "ListInput" or "RetrieveInput" or
                "SessionList" or "SessionInfo" or "RevokeSessionInput" or "RevokeAllSessionsInput" or "EmptyResponse" or
                "ServiceFailure" or "ServiceError" or "AdminRoleLookupItem" or "AdminPermissionTreeNode" or "AdminPermissionTreeResponse")
                schemas[name] = value!.DeepClone();

        schemas["TenantMeResponse"] = Model(("Subject", Text()), ("DisplayName", Text()), ("TenantId", NonEmptyUuid()),
            ("OrganizationId", NonEmptyUuid()), ("ClientId", Text(maxLength: 100)),
            ("Permissions", ArrayOf(Text())), ("Operations", ArrayOf(Text())));
        schemas["TenantMember"] = Model(("UserId", Int32(1)), ("Username", Text()), ("DisplayName", Text()));
        schemas["TenantRole"] = Model(("RoleId", Int32(1)), ("Name", Text(maxLength: 100)));
        schemas["TenantRoleLookupPage"] = Model(("Entities", ArrayOf(Ref("AdminRoleLookupItem"), maxItems: 200)),
            ("Skip", Int32(0)), ("Take", Int32(1, 200)), ("More", Boolean()));
        schemas["TenantRoleReference"] = Model(("Revision", Text(maxLength: 64)), ("Unchanged", Boolean()),
            ("Entities", ArrayOf(Ref("AdminRoleLookupItem"), maxItems: AdminRoleReference.MaximumRows)));
        schemas["TenantPermissionGrant"] = Model(("PermissionKey", Text(maxLength: 128)), ("Granted", Boolean()));
        schemas["TenantPermissionChange"] = Model(("PermissionKey", Text(maxLength: 128)), ("Effect", Effect("Grant", "Deny", "Remove")));
        schemas["TenantRevisionInput"] = Model(("ExpectedRevision", Revision()));
        schemas["TenantRoleNameInput"] = Model(("ExpectedRevision", Revision()), ("Name", Text(maxLength: 100)));
        schemas["TenantRoleAssignmentInput"] = Model(("ExpectedRevision", Revision()),
            ("RoleIds", Unique(ArrayOf(Int32(1), maxItems: AdminRequestLimits.MaximumAssociationCount))));
        schemas["TenantRolePermissionInput"] = Model(("ExpectedRevision", Revision()), ("PermissionKey", Text(maxLength: 128)),
            ("Effect", Effect("Grant", "Remove")));
        schemas["TenantMemberPermissionInput"] = Model(("ExpectedRevision", Revision()), ("PermissionKey", Text(maxLength: 128)),
            ("Effect", Effect("Grant", "Deny", "Remove")));
        schemas["TenantMemberPage"] = Result(ArrayOf(Ref("TenantMember"), maxItems: 100));
        schemas["TenantMemberResult"] = Result(Ref("TenantMember"));
        schemas["TenantRolePage"] = Result(ArrayOf(Ref("TenantRole"), maxItems: 100));
        schemas["TenantRoleResult"] = Result(Ref("TenantRole"));
        schemas["TenantMemberRolesResult"] = Result(ArrayOf(Int32(1)));
        schemas["TenantRoleLookupResult"] = Result(Ref("TenantRoleLookupPage"));
        schemas["TenantRoleReferenceResult"] = Result(Ref("TenantRoleReference"));
        schemas["TenantPermissionTreeResult"] = Result(Ref("AdminPermissionTreeResponse"));
        schemas["TenantRolePermissionsResult"] = Result(ArrayOf(Text()));
        schemas["TenantMemberPermissionsResult"] = Result(ArrayOf(Ref("TenantPermissionGrant")));
        schemas["TenantPermissionChangeResult"] = Result(Ref("TenantPermissionChange"));
        return schemas;
    }

    private static JsonObject Model(params (string Name, JsonObject Schema)[] fields) =>
        Require(Object(fields), fields.Select(field => field.Name).ToArray());

    private static JsonObject Result(JsonObject data) => Model(("Revision", Revision()), ("Data", data));

    private static JsonObject Revision() => new() { ["type"] = "integer", ["format"] = "int64", ["minimum"] = 0 };

    private static JsonObject Effect(params string[] values) => new()
    {
        ["type"] = "string", ["enum"] = new JsonArray(values.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray())
    };
}
