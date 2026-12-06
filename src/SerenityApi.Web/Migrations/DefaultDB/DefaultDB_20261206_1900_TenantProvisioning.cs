using FluentMigrator;

namespace SerenityApi.Migrations.DefaultDB;

[DefaultDB, MigrationKey(20261206_1900)]
public sealed class DefaultDB_20261206_1900_TenantProvisioning : Migration
{
    public override void Up()
    {
        Execute.Sql("""
            CREATE TABLE platform.TenantProvisioning (
                TenantId uniqueidentifier NOT NULL CONSTRAINT PK_TenantProvisioning PRIMARY KEY,
                OrganizationId uniqueidentifier NOT NULL,
                OperationId uniqueidentifier NOT NULL,
                ConnectionKey nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                Phase varchar(12) NOT NULL,
                Attempts int NOT NULL,
                SchemaVersion bigint NULL,
                FailureCode varchar(64) NULL,
                ActorLogin sysname NOT NULL,
                UpdatedAtUtc datetime2 NOT NULL,
                CONSTRAINT FK_TenantProvisioning_Tenant FOREIGN KEY (TenantId) REFERENCES platform.Tenants (TenantId),
                CONSTRAINT UQ_TenantProvisioning_Operation UNIQUE (OrganizationId, OperationId),
                CONSTRAINT CK_TenantProvisioning_Phase CHECK (
                    (Phase = 'STARTED' AND SchemaVersion IS NULL) OR
                    (Phase IN ('MIGRATED', 'COMPLETED') AND SchemaVersion IS NOT NULL)
                )
            );
            CREATE ROLE TenantProvisioningOperator AUTHORIZATION dbo;
            """);
        Execute.Sql("""
            CREATE PROCEDURE platform.ApplyTenantProvisioningStep
                @OrganizationId uniqueidentifier, @TenantId uniqueidentifier, @OperationId uniqueidentifier,
                @ConnectionKey nvarchar(128), @Step tinyint, @SchemaVersion bigint = NULL, @FailureCode varchar(64) = NULL
            AS
            BEGIN
                SET NOCOUNT ON;
                SET XACT_ABORT ON;
                DECLARE @Resource nvarchar(255) = CONCAT(N'SerenityApi.Provision:', UPPER(CONVERT(nvarchar(36), @TenantId)));
                IF @@TRANCOUNT <> 0 OR APPLOCK_MODE(N'public', @Resource, N'Session') <> 'Exclusive'
                    THROW 51111, 'Tenant provisioning requires its session lock.', 1;

                BEGIN TRANSACTION;
                DECLARE @State varchar(20), @RegisteredKey nvarchar(128), @Phase varchar(12), @SavedOperation uniqueidentifier;
                SELECT @State = t.State, @RegisteredKey = t.ConnectionKey
                FROM platform.Tenants AS t WITH (UPDLOCK, HOLDLOCK)
                INNER JOIN platform.Organizations AS o WITH (HOLDLOCK) ON o.OrganizationId = t.OrganizationId
                WHERE t.TenantId = @TenantId AND t.OrganizationId = @OrganizationId AND o.State = 'ACTIVE';
                IF @State IS NULL
                    THROW 51112, 'Tenant unavailable for provisioning.', 1;
                IF @RegisteredKey IS NOT NULL AND @RegisteredKey COLLATE Latin1_General_100_BIN2 <> @ConnectionKey
                    THROW 51113, 'Tenant provisioning conflict.', 1;

                SELECT @Phase = Phase, @SavedOperation = OperationId
                FROM platform.TenantProvisioning WITH (UPDLOCK, HOLDLOCK)
                WHERE TenantId = @TenantId;
                IF @SavedOperation IS NOT NULL AND @SavedOperation <> @OperationId
                    THROW 51113, 'Tenant provisioning conflict.', 1;

                IF @Step = 1 AND @Phase = 'COMPLETED'
                BEGIN
                    -- Return the historical completion receipt even if the tenant was later suspended.
                    SET @Step = 0;
                END
                ELSE IF @Step = 1 AND @State IN ('PENDING', 'PROVISIONING', 'FAILED')
                BEGIN
                    IF @SavedOperation IS NULL
                        INSERT platform.TenantProvisioning
                            (TenantId, OrganizationId, OperationId, ConnectionKey, Phase, Attempts, ActorLogin, UpdatedAtUtc)
                        VALUES (@TenantId, @OrganizationId, @OperationId, @ConnectionKey, 'STARTED', 1, ORIGINAL_LOGIN(), SYSUTCDATETIME());
                    ELSE
                        UPDATE platform.TenantProvisioning SET Attempts = Attempts + 1, FailureCode = NULL,
                            ActorLogin = ORIGINAL_LOGIN(), UpdatedAtUtc = SYSUTCDATETIME() WHERE TenantId = @TenantId;
                    IF @State <> 'PROVISIONING'
                        UPDATE platform.Tenants SET State = 'PROVISIONING', ConnectionKey = @ConnectionKey,
                            SecurityRevision = SecurityRevision + 1 WHERE TenantId = @TenantId;
                END
                ELSE IF @Step = 2 AND @State = 'PROVISIONING' AND @Phase IN ('STARTED', 'MIGRATED') AND @SchemaVersion > 0
                BEGIN
                    UPDATE platform.TenantProvisioning SET Phase = 'MIGRATED', SchemaVersion = @SchemaVersion,
                        UpdatedAtUtc = SYSUTCDATETIME() WHERE TenantId = @TenantId;
                END
                ELSE IF @Step = 3 AND @State = 'PROVISIONING' AND @Phase = 'MIGRATED'
                    AND EXISTS (SELECT 1 FROM platform.TenantProvisioning WHERE TenantId = @TenantId AND SchemaVersion = @SchemaVersion)
                BEGIN
                    UPDATE platform.TenantProvisioning SET Phase = 'COMPLETED', UpdatedAtUtc = SYSUTCDATETIME()
                        WHERE TenantId = @TenantId;
                    UPDATE platform.Tenants SET State = 'ACTIVE', SecurityRevision = SecurityRevision + 1 WHERE TenantId = @TenantId;
                END
                ELSE IF @Step = 4 AND @State = 'PROVISIONING' AND @Phase IN ('STARTED', 'MIGRATED') AND @FailureCode IS NOT NULL
                BEGIN
                    UPDATE platform.TenantProvisioning SET FailureCode = @FailureCode, UpdatedAtUtc = SYSUTCDATETIME()
                        WHERE TenantId = @TenantId;
                    UPDATE platform.Tenants SET State = 'FAILED', SecurityRevision = SecurityRevision + 1 WHERE TenantId = @TenantId;
                END
                ELSE
                    THROW 51113, 'Tenant provisioning conflict.', 1;

                COMMIT TRANSACTION;
                SELECT OrganizationId, TenantId, OperationId, Phase, Attempts, SchemaVersion, FailureCode, UpdatedAtUtc
                FROM platform.TenantProvisioning WHERE TenantId = @TenantId;
            END;
            """);
        Execute.Sql("GRANT EXECUTE ON OBJECT::platform.ApplyTenantProvisioningStep TO TenantProvisioningOperator;");
    }

    public override void Down() => throw new NotSupportedException("Provisioning receipts are forward-only.");
}
