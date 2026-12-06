using FluentMigrator;

namespace SerenityApi.Migrations.DefaultDB;

[DefaultDB, MigrationKey(20261206_2100)]
public sealed class DefaultDB_20261206_2100_TenantAclAudit : Migration
{
    public override void Up() => Execute.Sql("""
        CREATE TABLE platform.TenantAclAudit (
            AuditId bigint IDENTITY NOT NULL CONSTRAINT PK_TenantAclAudit PRIMARY KEY,
            TenantId uniqueidentifier NOT NULL,
            ActorUserId int NOT NULL,
            ClientId nvarchar(100) NOT NULL,
            CorrelationId nvarchar(128) NOT NULL,
            Operation varchar(32) NOT NULL,
            TargetUserId int NULL,
            TargetRoleId int NULL,
            Revision bigint NOT NULL,
            RecordedAtUtc datetime2 NOT NULL CONSTRAINT DF_TenantAclAudit_RecordedAtUtc DEFAULT (SYSUTCDATETIME()),
            Changes nvarchar(max) NOT NULL,
            CONSTRAINT FK_TenantAclAudit_Tenant FOREIGN KEY (TenantId) REFERENCES platform.Tenants (TenantId),
            CONSTRAINT CK_TenantAclAudit_Changes CHECK (ISJSON(Changes) = 1)
        );
        CREATE INDEX IX_TenantAclAudit_Tenant ON platform.TenantAclAudit (TenantId, AuditId);
        """);

    public override void Down() => throw new NotSupportedException("Tenant authorization audit is forward-only.");
}
