using FluentMigrator;

namespace SerenityApi.Migrations.DefaultDB;

[DefaultDB, MigrationKey(20261206_1700)]
public sealed class DefaultDB_20261206_1700_TenantClients : Migration
{
    public override void Up() => Execute.Sql("""
        CREATE TABLE platform.TenantClients (
            TenantId uniqueidentifier NOT NULL,
            ClientId nvarchar(100) COLLATE Latin1_General_100_BIN2 NOT NULL,
            IsActive bit NOT NULL CONSTRAINT DF_TenantClients_IsActive DEFAULT (1),
            Version rowversion NOT NULL,
            CONSTRAINT PK_TenantClients PRIMARY KEY (TenantId, ClientId),
            CONSTRAINT FK_TenantClients_Tenant FOREIGN KEY (TenantId) REFERENCES platform.Tenants (TenantId),
            CONSTRAINT CK_TenantClients_ClientId CHECK
                (LEN(ClientId) > 0 AND DATALENGTH(ClientId) = DATALENGTH(TRIM(ClientId)))
        );
        """);

    public override void Down() => throw new NotSupportedException(
        "Removing tenant client binding state can restore access for revoked credentials.");
}
