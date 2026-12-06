using FluentMigrator;

namespace SerenityApi.Migrations.DefaultDB;

/// <summary>
/// MT-01A: Control-plane catalog only. Does not enable tenant routing,
/// tenant authorization or provisioning.
/// </summary>
[DefaultDB, MigrationKey(20261206_1400)]
public sealed class DefaultDB_20261206_1400_ControlPlaneTenantRegistry : Migration
{
    public override void Up()
    {
        Execute.Sql("""
            IF SCHEMA_ID(N'platform') IS NULL
                EXEC(N'CREATE SCHEMA [platform]');

            CREATE TABLE platform.Systems
            (
                SystemId tinyint NOT NULL CONSTRAINT PK_PlatformSystems PRIMARY KEY,
                DisplayName nvarchar(100) NOT NULL,
                CONSTRAINT CK_PlatformSystems_OnlyOne CHECK (SystemId = 1)
            );

            INSERT INTO platform.Systems (SystemId, DisplayName)
            VALUES (1, N'Platform');

            CREATE TABLE platform.Organizations
            (
                OrganizationId uniqueidentifier NOT NULL CONSTRAINT PK_PlatformOrganizations PRIMARY KEY,
                SystemId tinyint NOT NULL CONSTRAINT DF_PlatformOrganizations_SystemId DEFAULT (1),
                Code nvarchar(64) COLLATE Latin1_General_100_CI_AS NOT NULL,
                DisplayName nvarchar(200) NOT NULL,
                State varchar(16) COLLATE Latin1_General_100_BIN2 NOT NULL CONSTRAINT DF_PlatformOrganizations_State DEFAULT ('ACTIVE'),
                SecurityRevision bigint NOT NULL CONSTRAINT DF_PlatformOrganizations_SecurityRevision DEFAULT (1),
                Version rowversion NOT NULL,
                CreatedAtUtc datetime2(3) NOT NULL
                    CONSTRAINT DF_PlatformOrganizations_CreatedAtUtc DEFAULT SYSUTCDATETIME(),
                CONSTRAINT FK_PlatformOrganizations_System FOREIGN KEY (SystemId)
                    REFERENCES platform.Systems(SystemId),
                CONSTRAINT CK_PlatformOrganizations_State CHECK
                    (State IN ('ACTIVE', 'SUSPENDED')
                     AND DATALENGTH(State) = DATALENGTH(TRIM(State))),
                CONSTRAINT CK_PlatformOrganizations_Code CHECK
                    (LEN(TRIM(Code)) > 0 AND DATALENGTH(Code) = DATALENGTH(TRIM(Code))),
                CONSTRAINT CK_PlatformOrganizations_Name CHECK (LEN(TRIM(DisplayName)) > 0),
                CONSTRAINT CK_PlatformOrganizations_SecurityRevision CHECK (SecurityRevision > 0)
            );

            CREATE UNIQUE INDEX UX_PlatformOrganizations_Code
                ON platform.Organizations (Code);

            CREATE TABLE platform.Tenants
            (
                TenantId uniqueidentifier NOT NULL CONSTRAINT PK_PlatformTenants PRIMARY KEY,
                OrganizationId uniqueidentifier NOT NULL,
                Code nvarchar(64) COLLATE Latin1_General_100_CI_AS NOT NULL,
                DisplayName nvarchar(200) NOT NULL,
                State varchar(20) COLLATE Latin1_General_100_BIN2 NOT NULL CONSTRAINT DF_PlatformTenants_State DEFAULT ('PENDING'),
                ConnectionKey nvarchar(128) COLLATE Latin1_General_100_BIN2 NULL,
                SecurityRevision bigint NOT NULL CONSTRAINT DF_PlatformTenants_SecurityRevision DEFAULT (1),
                Version rowversion NOT NULL,
                CreatedAtUtc datetime2(3) NOT NULL
                    CONSTRAINT DF_PlatformTenants_CreatedAtUtc DEFAULT SYSUTCDATETIME(),
                CONSTRAINT FK_PlatformTenants_Organization FOREIGN KEY (OrganizationId)
                    REFERENCES platform.Organizations(OrganizationId),
                CONSTRAINT CK_PlatformTenants_State CHECK
                    (State IN ('PENDING', 'PROVISIONING', 'ACTIVE',
                               'SUSPENDED', 'FAILED', 'DECOMMISSIONED')
                     AND DATALENGTH(State) = DATALENGTH(TRIM(State))),
                CONSTRAINT CK_PlatformTenants_ActiveHasConnection CHECK
                    (State <> 'ACTIVE' OR ConnectionKey IS NOT NULL),
                -- SQL Server string equality ignores trailing spaces, even with BIN2.
                -- Compare byte lengths to enforce canonical lookup keys.
                CONSTRAINT CK_PlatformTenants_ConnectionKey CHECK
                    (ConnectionKey IS NULL OR
                     (LEN(TRIM(ConnectionKey)) > 0
                      AND DATALENGTH(ConnectionKey) = DATALENGTH(TRIM(ConnectionKey)))),
                CONSTRAINT CK_PlatformTenants_Code CHECK
                    (LEN(TRIM(Code)) > 0 AND DATALENGTH(Code) = DATALENGTH(TRIM(Code))),
                CONSTRAINT CK_PlatformTenants_Name CHECK (LEN(TRIM(DisplayName)) > 0),
                CONSTRAINT CK_PlatformTenants_SecurityRevision CHECK (SecurityRevision > 0)
            );

            CREATE UNIQUE INDEX UX_PlatformTenants_OrgCode
                ON platform.Tenants (OrganizationId, Code);

            -- Distinct tenants must not silently share a server-managed DB mapping.
            CREATE UNIQUE INDEX UX_PlatformTenants_ConnectionKey
                ON platform.Tenants (ConnectionKey)
                WHERE ConnectionKey IS NOT NULL;

            CREATE INDEX IX_PlatformTenants_OrgState
                ON platform.Tenants (OrganizationId, State);
            """);
    }

    public override void Down() =>
        throw new NotSupportedException(
            "Tenant registry metadata must not be dropped by an automatic migration rollback.");
}
