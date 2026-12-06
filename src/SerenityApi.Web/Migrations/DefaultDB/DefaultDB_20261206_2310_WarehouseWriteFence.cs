using FluentMigrator;

namespace SerenityApi.Migrations.DefaultDB;

[DefaultDB, MigrationKey(20261206_2310)]
public sealed class DefaultDB_20261206_2310_WarehouseWriteFence : Migration
{
    public override void Up()
    {
        Execute.Sql("""
            CREATE TABLE platform.WarehouseWriteFences (
                FenceId uniqueidentifier NOT NULL PRIMARY KEY,
                TenantId uniqueidentifier NOT NULL,
                OrganizationId uniqueidentifier NOT NULL,
                UserId int NOT NULL,
                ClientId nvarchar(100) COLLATE Latin1_General_100_BIN2 NOT NULL,
                FamilyId uniqueidentifier NOT NULL,
                AuthorizationId nvarchar(100) NOT NULL,
                CorrelationId nvarchar(128) NOT NULL,
                CreatedAtUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME()
            );

            CREATE INDEX IX_WarehouseWriteFences_Tenant ON platform.WarehouseWriteFences (TenantId, UserId, ClientId);
            CREATE INDEX IX_WarehouseWriteFences_Organization ON platform.WarehouseWriteFences (OrganizationId);
            CREATE INDEX IX_WarehouseWriteFences_User ON platform.WarehouseWriteFences (UserId);
            CREATE INDEX IX_WarehouseWriteFences_Client ON platform.WarehouseWriteFences (ClientId);
            CREATE INDEX IX_WarehouseWriteFences_Family ON platform.WarehouseWriteFences (FamilyId);
            CREATE INDEX IX_WarehouseWriteFences_Authorization ON platform.WarehouseWriteFences (AuthorizationId);
            """);

        Execute.Sql(Protect("platform.Tenants", "fence.TenantId = prior.TenantId"));
        Execute.Sql(Protect("platform.Organizations", "fence.OrganizationId = prior.OrganizationId"));
        Execute.Sql(Protect("platform.TenantMemberships", "fence.TenantId = prior.TenantId AND fence.UserId = prior.UserId"));
        Execute.Sql(Protect("platform.TenantClients", "fence.TenantId = prior.TenantId AND fence.ClientId = prior.ClientId COLLATE Latin1_General_100_BIN2"));
        // All grant tables advance this row in the same SQL transaction as their change.
        Execute.Sql(Protect("platform.TenantAclVersions", "fence.TenantId = prior.TenantId"));
        Execute.Sql(Protect("dbo.Users", "fence.UserId = prior.UserId"));
    }

    internal static string Protect(string table, string match) =>
        $"""
            CREATE TRIGGER {table}_ProtectWarehouseWrites ON {table} AFTER UPDATE, DELETE AS
            BEGIN
                SET NOCOUNT ON;
                IF EXISTS (
                    SELECT 1 FROM deleted AS prior
                    INNER JOIN platform.WarehouseWriteFences AS fence WITH (UPDLOCK, HOLDLOCK) ON {match}
                )
                    THROW 51068, 'An authorized Warehouse write is still in progress.', 1;
            END;
            """;

    public override void Down() => throw new NotSupportedException("Removing the write fence can permit stale authority to commit.");
}
