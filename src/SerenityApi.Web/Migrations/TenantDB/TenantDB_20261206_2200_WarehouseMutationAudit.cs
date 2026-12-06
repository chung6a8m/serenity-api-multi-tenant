using FluentMigrator;

namespace SerenityApi.Migrations.TenantDB;

[FluentMigrator.Tags("db:Tenant"), MigrationKey(20261206_2200)]
public sealed class TenantDB_20261206_2200_WarehouseMutationAudit : Migration
{
    public override void Up() => Execute.Sql("""
        ALTER TABLE dbo.TenantDatabaseIdentity
            ADD CONSTRAINT UQ_TenantDatabaseIdentity_TenantId UNIQUE (TenantId);

        CREATE TABLE dbo.WarehouseMutationAudit (
            AuditId bigint IDENTITY NOT NULL CONSTRAINT PK_WarehouseMutationAudit PRIMARY KEY,
            TenantId uniqueidentifier NOT NULL,
            OrganizationId uniqueidentifier NOT NULL,
            WarehouseId uniqueidentifier NOT NULL,
            Operation varchar(6) COLLATE Latin1_General_100_BIN2 NOT NULL,
            ActorUserId int NOT NULL,
            OwnerUserId int NULL,
            ClientId nvarchar(100) NOT NULL,
            CorrelationId nvarchar(128) NOT NULL,
            PreviousVersion uniqueidentifier NULL,
            ResultVersion uniqueidentifier NULL,
            RecordedAtUtc datetime2 NOT NULL CONSTRAINT DF_WarehouseMutationAudit_RecordedAtUtc DEFAULT (SYSUTCDATETIME()),
            CONSTRAINT FK_WarehouseMutationAudit_Tenant FOREIGN KEY (TenantId) REFERENCES dbo.TenantDatabaseIdentity (TenantId),
            CONSTRAINT CK_WarehouseMutationAudit_Versions CHECK (
                (Operation = 'Create' AND PreviousVersion IS NULL AND ResultVersion IS NOT NULL)
                OR (Operation = 'Update' AND PreviousVersion IS NOT NULL AND ResultVersion IS NOT NULL AND PreviousVersion <> ResultVersion)
                OR (Operation = 'Delete' AND PreviousVersion IS NOT NULL AND ResultVersion IS NULL)
            )
        );
        CREATE INDEX IX_WarehouseMutationAudit_Warehouse ON dbo.WarehouseMutationAudit (WarehouseId, AuditId);
        CREATE INDEX IX_WarehouseMutationAudit_CorrelationId ON dbo.WarehouseMutationAudit (CorrelationId);
        """);

    public override void Down() => throw new NotSupportedException("Warehouse audit is forward-only.");
}
