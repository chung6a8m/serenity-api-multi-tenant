using FluentMigrator;

namespace SerenityApi.Migrations.DefaultDB;

[DefaultDB, MigrationKey(20261206_1600)]
public sealed class DefaultDB_20261206_1600_TenantMemberships : Migration
{
    public override void Up() => Execute.Sql("""
        CREATE TABLE platform.TenantMemberships (
            TenantId uniqueidentifier NOT NULL,
            UserId int NOT NULL,
            IsActive bit NOT NULL CONSTRAINT DF_TenantMemberships_IsActive DEFAULT (1),
            Version rowversion NOT NULL,
            CONSTRAINT PK_TenantMemberships PRIMARY KEY (TenantId, UserId),
            CONSTRAINT FK_TenantMemberships_Tenant FOREIGN KEY (TenantId) REFERENCES platform.Tenants (TenantId),
            CONSTRAINT FK_TenantMemberships_User FOREIGN KEY (UserId) REFERENCES dbo.Users (UserId) ON DELETE CASCADE
        );
        """);

    public override void Down() => throw new NotSupportedException(
        "Removing tenant membership state can restore access for revoked credentials.");
}
