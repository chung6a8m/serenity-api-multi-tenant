using FluentMigrator;

namespace SerenityApi.Migrations.DefaultDB;

[DefaultDB, MigrationKey(20261206_1500)]
public sealed class DefaultDB_20261206_1500_TenantRegistryOperations : Migration
{
    public override void Up()
    {
        Execute.Sql("""
            CREATE TABLE platform.TenantRegistryAudit
            (
                OrganizationId uniqueidentifier NOT NULL,
                OperationId uniqueidentifier NOT NULL,
                Operation tinyint NOT NULL,
                RequestHash binary(32) NOT NULL,
                TenantId uniqueidentifier NOT NULL,
                ResultState varchar(20) COLLATE Latin1_General_100_BIN2 NOT NULL,
                SecurityRevision bigint NOT NULL,
                Changed bit NOT NULL,
                ActorLogin sysname NOT NULL,
                RecordedAtUtc datetime2(3) NOT NULL CONSTRAINT DF_TenantRegistryAudit_At DEFAULT SYSUTCDATETIME(),
                CONSTRAINT PK_TenantRegistryAudit PRIMARY KEY (OrganizationId, OperationId),
                CONSTRAINT FK_TenantRegistryAudit_Organization FOREIGN KEY (OrganizationId)
                    REFERENCES platform.Organizations (OrganizationId),
                CONSTRAINT FK_TenantRegistryAudit_Tenant FOREIGN KEY (TenantId)
                    REFERENCES platform.Tenants (TenantId),
                CONSTRAINT CK_TenantRegistryAudit_Operation CHECK
                    ((Operation = 1 AND ResultState = 'PENDING' AND SecurityRevision = 1 AND Changed = 1) OR
                     (Operation = 2 AND ResultState = 'SUSPENDED' AND SecurityRevision > 0))
            );

            CREATE ROLE TenantRegistryOperator AUTHORIZATION dbo;
            """);

        Execute.Sql("""
            CREATE PROCEDURE platform.ApplyTenantRegistryCommand
                @OrganizationId uniqueidentifier,
                @OperationId uniqueidentifier,
                @Operation tinyint,
                @TenantId uniqueidentifier = NULL,
                @Code nvarchar(max) = NULL,
                @DisplayName nvarchar(max) = NULL
            AS
            BEGIN
                SET NOCOUNT ON;
                IF @@TRANCOUNT <> 0
                    THROW 51104, 'The registry command must own its transaction.', 1;
                SET XACT_ABORT ON;
                SET IMPLICIT_TRANSACTIONS OFF;

                DECLARE @EmptyId uniqueidentifier = '00000000-0000-0000-0000-000000000000';
                IF @OrganizationId IS NULL OR @OrganizationId = @EmptyId OR
                    @OperationId IS NULL OR @OperationId = @EmptyId OR
                    @Operation IS NULL OR @Operation NOT IN (1, 2)
                    THROW 51100, 'Invalid registry command.', 1;

                DECLARE @RequestHash binary(32);
                IF @Operation = 1
                BEGIN
                    IF @TenantId IS NOT NULL OR @Code IS NULL OR @DisplayName IS NULL OR
                        LEN(TRIM(@Code)) = 0 OR DATALENGTH(@Code) > 128 OR
                        DATALENGTH(@Code) <> DATALENGTH(TRIM(@Code)) OR
                        LEN(TRIM(@DisplayName)) = 0 OR DATALENGTH(@DisplayName) > 400
                        THROW 51100, 'Invalid registry command.', 1;
                    SET @RequestHash = HASHBYTES('SHA2_256',
                        HASHBYTES('SHA2_256', @Code) + HASHBYTES('SHA2_256', @DisplayName));
                END
                ELSE
                BEGIN
                    IF @TenantId IS NULL OR @TenantId = @EmptyId OR @Code IS NOT NULL OR @DisplayName IS NOT NULL
                        THROW 51100, 'Invalid registry command.', 1;
                    SET @RequestHash = HASHBYTES('SHA2_256', CONVERT(binary(16), @TenantId));
                END

                DECLARE @ResultTenantId uniqueidentifier, @ResultState varchar(20), @Revision bigint, @Changed bit;
                DECLARE @PriorOperation tinyint, @PriorHash binary(32);
                DECLARE @OrgState varchar(16), @PreviousState varchar(20);
                DECLARE @LockResult int;
                DECLARE @Resource nvarchar(255) = UPPER(CONCAT(N'SerenityApi.TenantRegistry:', @OrganizationId));

                BEGIN TRY
                    BEGIN TRANSACTION;
                    EXEC @LockResult = sys.sp_getapplock @Resource = @Resource, @LockMode = N'Exclusive',
                        @LockOwner = N'Transaction', @LockTimeout = 10000, @DbPrincipal = N'TenantRegistryOperator';
                    IF @LockResult < 0
                        THROW 51104, 'The registry command could not acquire its lock.', 1;

                    SELECT @PriorOperation = Operation, @PriorHash = RequestHash, @ResultTenantId = TenantId,
                           @ResultState = ResultState, @Revision = SecurityRevision, @Changed = Changed
                    FROM platform.TenantRegistryAudit
                    WHERE OrganizationId = @OrganizationId AND OperationId = @OperationId;

                    IF @PriorOperation IS NOT NULL
                    BEGIN
                        IF @PriorOperation <> @Operation OR @PriorHash <> @RequestHash
                            THROW 51102, 'The registry command conflicts with existing state.', 1;
                    END
                    ELSE
                    BEGIN
                        SELECT @OrgState = State FROM platform.Organizations WITH (HOLDLOCK)
                        WHERE OrganizationId = @OrganizationId;
                        IF @OrgState IS NULL
                            THROW 51101, 'The registry target was not found.', 1;

                        IF @Operation = 1
                        BEGIN
                            IF @OrgState <> 'ACTIVE' OR EXISTS (
                                SELECT 1 FROM platform.Tenants WITH (UPDLOCK, HOLDLOCK)
                                WHERE OrganizationId = @OrganizationId AND Code = CONVERT(nvarchar(64), @Code))
                                THROW 51102, 'The registry command conflicts with existing state.', 1;

                            SET @ResultTenantId = NEWID();
                            SET @ResultState = 'PENDING';
                            SET @Revision = 1;
                            SET @Changed = 1;
                            INSERT platform.Tenants (TenantId, OrganizationId, Code, DisplayName, State, SecurityRevision)
                            VALUES (@ResultTenantId, @OrganizationId, @Code, @DisplayName, @ResultState, @Revision);
                        END
                        ELSE
                        BEGIN
                            SELECT @PreviousState = State, @Revision = SecurityRevision
                            FROM platform.Tenants WITH (UPDLOCK, HOLDLOCK)
                            WHERE TenantId = @TenantId AND OrganizationId = @OrganizationId;
                            IF @PreviousState IS NULL
                                THROW 51101, 'The registry target was not found.', 1;
                            IF @PreviousState NOT IN ('ACTIVE', 'SUSPENDED')
                                THROW 51102, 'The registry command conflicts with existing state.', 1;

                            SET @ResultTenantId = @TenantId;
                            SET @ResultState = 'SUSPENDED';
                            SET @Changed = CASE WHEN @PreviousState = 'ACTIVE' THEN 1 ELSE 0 END;
                            IF @Changed = 1
                            BEGIN
                                SET @Revision += 1;
                                UPDATE platform.Tenants SET State = @ResultState, SecurityRevision = @Revision
                                WHERE TenantId = @TenantId;
                            END
                        END

                        INSERT platform.TenantRegistryAudit
                            (OrganizationId, OperationId, Operation, RequestHash, TenantId, ResultState,
                             SecurityRevision, Changed, ActorLogin)
                        VALUES (@OrganizationId, @OperationId, @Operation, @RequestHash, @ResultTenantId,
                                @ResultState, @Revision, @Changed, ORIGINAL_LOGIN());
                    END

                    COMMIT TRANSACTION;
                END TRY
                BEGIN CATCH
                    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
                    THROW;
                END CATCH;

                SELECT @OrganizationId, @OperationId, @ResultTenantId, @ResultState, @Revision, @Changed;
            END;
            """);

        Execute.Sql("GRANT EXECUTE ON OBJECT::platform.ApplyTenantRegistryCommand TO TenantRegistryOperator;");
    }

    public override void Down() =>
        throw new NotSupportedException("Registry commands and audit receipts must be preserved on rollback.");
}
