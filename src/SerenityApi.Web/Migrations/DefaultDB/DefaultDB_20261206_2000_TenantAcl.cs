using FluentMigrator;

namespace SerenityApi.Migrations.DefaultDB;

[DefaultDB, MigrationKey(20261206_2000)]
public sealed class DefaultDB_20261206_2000_TenantAcl : Migration
{
    public override void Up()
    {
        Execute.Sql("""
            CREATE TABLE platform.TenantAclVersions (
                TenantId uniqueidentifier NOT NULL CONSTRAINT PK_TenantAclVersions PRIMARY KEY,
                Revision bigint NOT NULL CONSTRAINT DF_TenantAclVersions_Revision DEFAULT (0),
                CONSTRAINT FK_TenantAclVersions_Tenant FOREIGN KEY (TenantId) REFERENCES platform.Tenants (TenantId)
            );
            INSERT platform.TenantAclVersions (TenantId) SELECT TenantId FROM platform.Tenants;

            CREATE TABLE platform.TenantRoles (
                TenantId uniqueidentifier NOT NULL,
                RoleId int IDENTITY NOT NULL,
                Name nvarchar(100) COLLATE Latin1_General_100_CI_AS NOT NULL,
                CONSTRAINT PK_TenantRoles PRIMARY KEY (TenantId, RoleId),
                CONSTRAINT UQ_TenantRoles_Name UNIQUE (TenantId, Name),
                CONSTRAINT FK_TenantRoles_Tenant FOREIGN KEY (TenantId) REFERENCES platform.Tenants (TenantId),
                CONSTRAINT CK_TenantRoles_Name CHECK (LEN(Name) > 0 AND DATALENGTH(Name) = DATALENGTH(TRIM(Name)))
            );
            CREATE TABLE platform.TenantUserRoles (
                TenantId uniqueidentifier NOT NULL,
                UserId int NOT NULL,
                RoleId int NOT NULL,
                CONSTRAINT PK_TenantUserRoles PRIMARY KEY (TenantId, UserId, RoleId),
                CONSTRAINT FK_TenantUserRoles_Member FOREIGN KEY (TenantId, UserId)
                    REFERENCES platform.TenantMemberships (TenantId, UserId) ON DELETE CASCADE,
                CONSTRAINT FK_TenantUserRoles_Role FOREIGN KEY (TenantId, RoleId)
                    REFERENCES platform.TenantRoles (TenantId, RoleId) ON DELETE CASCADE
            );
            CREATE INDEX IX_TenantUserRoles_Role ON platform.TenantUserRoles (TenantId, RoleId, UserId);
            CREATE TABLE platform.TenantRolePermissions (
                TenantId uniqueidentifier NOT NULL,
                RoleId int NOT NULL,
                PermissionKey nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                CONSTRAINT PK_TenantRolePermissions PRIMARY KEY (TenantId, RoleId, PermissionKey),
                CONSTRAINT FK_TenantRolePermissions_Role FOREIGN KEY (TenantId, RoleId)
                    REFERENCES platform.TenantRoles (TenantId, RoleId) ON DELETE CASCADE
            );
            CREATE TABLE platform.TenantUserPermissions (
                TenantId uniqueidentifier NOT NULL,
                UserId int NOT NULL,
                PermissionKey nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                Granted bit NOT NULL,
                CONSTRAINT PK_TenantUserPermissions PRIMARY KEY (TenantId, UserId, PermissionKey),
                CONSTRAINT FK_TenantUserPermissions_Member FOREIGN KEY (TenantId, UserId)
                    REFERENCES platform.TenantMemberships (TenantId, UserId) ON DELETE CASCADE
            );
            """);
        Execute.Sql("""
            CREATE TRIGGER platform.Tenants_InitializeAclVersion ON platform.Tenants AFTER INSERT AS
            BEGIN
                SET NOCOUNT ON;
                INSERT platform.TenantAclVersions (TenantId) SELECT TenantId FROM inserted;
            END;
            """);
        foreach (var table in new[] { "TenantRoles", "TenantUserRoles", "TenantRolePermissions", "TenantUserPermissions" })
        {
            Execute.Sql($"""
                CREATE TRIGGER platform.{table}_AdvanceAclVersion ON platform.{table} AFTER INSERT, UPDATE, DELETE AS
                BEGIN
                    SET NOCOUNT ON;
                    UPDATE v SET Revision = Revision + 1
                    FROM platform.TenantAclVersions AS v
                    INNER JOIN (SELECT TenantId FROM inserted UNION SELECT TenantId FROM deleted) AS changes
                        ON changes.TenantId = v.TenantId;
                END;
                """);
        }
    }

    public override void Down() => throw new NotSupportedException("Tenant authorization state is forward-only.");
}
