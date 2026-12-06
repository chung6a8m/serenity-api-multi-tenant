using FluentMigrator;

namespace SerenityApi.Migrations.DefaultDB;

[DefaultDB, MigrationKey(20261206_2300)]
public sealed class DefaultDB_20261206_2300_TenantLifecycle : Migration
{
    public override void Up()
    {
        Execute.Sql("""
            ALTER TABLE platform.Tenants DROP CONSTRAINT CK_PlatformTenants_State;
            ALTER TABLE platform.Tenants WITH CHECK ADD CONSTRAINT CK_PlatformTenants_State CHECK
                (State IN ('PENDING', 'PROVISIONING', 'ACTIVE', 'SUSPENDED', 'FAILED', 'RETIRED', 'DECOMMISSIONED')
                 AND DATALENGTH(State) = DATALENGTH(TRIM(State)));

            ALTER TABLE platform.TenantRegistryAudit DROP CONSTRAINT CK_TenantRegistryAudit_Operation;
            ALTER TABLE platform.TenantRegistryAudit ADD ChangeId uniqueidentifier NULL, VerifiedSchemaVersion bigint NULL;
            """);

        Execute.Sql("""
            ALTER TABLE platform.TenantRegistryAudit WITH CHECK ADD CONSTRAINT CK_TenantRegistryAudit_Operation CHECK
                ((Operation = 1 AND ResultState = 'PENDING' AND SecurityRevision = 1 AND Changed = 1 AND ChangeId IS NULL AND VerifiedSchemaVersion IS NULL) OR
                 (Operation = 2 AND ResultState = 'SUSPENDED' AND SecurityRevision > 0 AND ChangeId IS NULL AND VerifiedSchemaVersion IS NULL) OR
                 (Operation = 3 AND ResultState = 'RETIRED' AND SecurityRevision > 0 AND ChangeId IS NULL AND VerifiedSchemaVersion IS NULL) OR
                 (Operation = 4 AND ResultState = 'ACTIVE' AND SecurityRevision > 0 AND Changed = 1 AND ChangeId IS NOT NULL
                    AND VerifiedSchemaVersion IS NOT NULL AND VerifiedSchemaVersion = 20261206220000) OR
                 (Operation = 5 AND ResultState = 'DECOMMISSIONED' AND SecurityRevision > 0 AND Changed = 1
                    AND ChangeId IS NOT NULL AND VerifiedSchemaVersion IS NULL) OR
                 (Operation = 7 AND ResultState = 'RETIRED' AND SecurityRevision > 0 AND Changed = 0
                    AND ChangeId IS NOT NULL AND VerifiedSchemaVersion IS NULL));

            CREATE UNIQUE INDEX UX_TenantRegistryAudit_DecommissionApproval
                ON platform.TenantRegistryAudit (OrganizationId, ChangeId) WHERE Operation = 7;

            CREATE ROLE TenantRestoreOperator AUTHORIZATION dbo;
            CREATE ROLE TenantRestoreVerifier AUTHORIZATION dbo;
            CREATE ROLE TenantDecommissionOperator AUTHORIZATION dbo;
            CREATE ROLE TenantDecommissionApprover AUTHORIZATION dbo;
            """);

        // Use the same lock resource and DB principal as create/suspend.
        Execute.Sql("""
            CREATE PROCEDURE platform.LockTenantLifecycleOrganization @OrganizationId uniqueidentifier
            WITH EXECUTE AS OWNER
            AS
            BEGIN
                SET NOCOUNT ON;
                DECLARE @Result int, @Resource nvarchar(255) = UPPER(CONCAT(N'SerenityApi.TenantRegistry:', @OrganizationId));
                EXEC @Result = sys.sp_getapplock @Resource = @Resource, @LockMode = N'Exclusive',
                    @LockOwner = N'Transaction', @LockTimeout = 10000, @DbPrincipal = N'TenantRegistryOperator';
                IF @Result < 0
                    THROW 51104, 'The lifecycle command could not acquire its lock.', 1;
            END;
            """);

        Execute.Sql("""
            CREATE PROCEDURE platform.ApplyTenantLifecycleCommand
                @OrganizationId uniqueidentifier,
                @OperationId uniqueidentifier,
                @Operation tinyint,
                @TenantId uniqueidentifier,
                @ChangeId uniqueidentifier = NULL,
                @ExpectedVersion binary(8) = NULL,
                @VerifiedSchemaVersion bigint = NULL
            AS
            BEGIN
                SET NOCOUNT ON;
                IF @@TRANCOUNT <> 0
                    THROW 51104, 'The lifecycle command must own its transaction.', 1;
                SET XACT_ABORT ON;
                SET IMPLICIT_TRANSACTIONS OFF;

                DECLARE @Empty uniqueidentifier = '00000000-0000-0000-0000-000000000000';
                IF @OrganizationId IS NULL OR @OrganizationId = @Empty OR @TenantId IS NULL OR @TenantId = @Empty OR
                    @OperationId IS NULL OR @OperationId = @Empty OR @Operation IS NULL OR @Operation NOT BETWEEN 3 AND 7 OR
                    (@Operation IN (4, 5, 7) AND (@ChangeId IS NULL OR @ChangeId = @Empty)) OR
                    (@Operation IN (3, 6) AND @ChangeId IS NOT NULL) OR
                    (@Operation <> 4 AND (@ExpectedVersion IS NOT NULL OR @VerifiedSchemaVersion IS NOT NULL)) OR
                    (@Operation = 4 AND ((@ExpectedVersion IS NULL AND @VerifiedSchemaVersion IS NOT NULL) OR
                        (@ExpectedVersion IS NOT NULL AND (@VerifiedSchemaVersion IS NULL OR @VerifiedSchemaVersion <> 20261206220000))))
                    THROW 51100, 'Invalid lifecycle command.', 1;

                IF USER_NAME() <> 'dbo' AND
                    ((@Operation = 3 AND ISNULL(IS_ROLEMEMBER(N'TenantRegistryOperator'), 0) <> 1) OR
                     ((@Operation = 6 OR (@Operation = 4 AND @ExpectedVersion IS NULL))
                        AND ISNULL(IS_ROLEMEMBER(N'TenantRestoreOperator'), 0) <> 1) OR
                     (@Operation = 4 AND @ExpectedVersion IS NOT NULL
                        AND ISNULL(IS_ROLEMEMBER(N'TenantRestoreVerifier'), 0) <> 1) OR
                     (@Operation = 5 AND ISNULL(IS_ROLEMEMBER(N'TenantDecommissionOperator'), 0) <> 1) OR
                     (@Operation = 7 AND ISNULL(IS_ROLEMEMBER(N'TenantDecommissionApprover'), 0) <> 1))
                    THROW 51103, 'Lifecycle operation requires its operator role.', 1;

                DECLARE @Hash binary(32) = HASHBYTES('SHA2_256', CONVERT(binary(16), @TenantId) +
                    CONVERT(binary(16), ISNULL(@ChangeId, @Empty)));
                DECLARE @PriorOperation tinyint, @PriorHash binary(32);
                DECLARE @State varchar(20), @Revision bigint, @Changed bit = 0;
                DECLARE @OrgState varchar(16), @ConnectionKey nvarchar(128), @Version binary(8);

                BEGIN TRY
                    BEGIN TRANSACTION;
                    EXEC platform.LockTenantLifecycleOrganization @OrganizationId;
                    IF @Operation <> 6
                        SELECT @PriorOperation = Operation, @PriorHash = RequestHash, @State = ResultState,
                               @Revision = SecurityRevision, @Changed = Changed
                        FROM platform.TenantRegistryAudit WITH (UPDLOCK, HOLDLOCK)
                        WHERE OrganizationId = @OrganizationId AND OperationId = @OperationId;

                    IF @PriorOperation IS NOT NULL
                    BEGIN
                        IF @PriorOperation <> @Operation OR @PriorHash <> @Hash
                            THROW 51102, 'The lifecycle command conflicts with an existing receipt.', 1;
                    END
                    ELSE
                    BEGIN
                        SELECT @OrgState = State FROM platform.Organizations WITH (HOLDLOCK)
                        WHERE OrganizationId = @OrganizationId;
                        SELECT @State = State, @Revision = SecurityRevision, @ConnectionKey = ConnectionKey, @Version = Version
                        FROM platform.Tenants WITH (UPDLOCK, HOLDLOCK)
                        WHERE TenantId = @TenantId AND OrganizationId = @OrganizationId;
                        IF @State IS NULL
                            THROW 51101, 'The lifecycle target was not found.', 1;

                        IF (@Operation = 3 AND @State NOT IN ('ACTIVE', 'SUSPENDED', 'RETIRED')) OR
                           (@Operation = 4 AND (@State <> 'SUSPENDED' OR @OrgState <> 'ACTIVE' OR @ConnectionKey IS NULL
                                OR (@ExpectedVersion IS NOT NULL AND @ExpectedVersion <> @Version))) OR
                           (@Operation IN (5, 7) AND @State <> 'RETIRED') OR
                           (@Operation = 6 AND (@State NOT IN ('ACTIVE', 'SUSPENDED', 'RETIRED') OR @ConnectionKey IS NULL))
                            THROW 51102, 'The lifecycle command conflicts with the current state.', 1;

                        IF @Operation = 5 AND NOT EXISTS (
                            SELECT 1 FROM platform.TenantRegistryAudit
                            WHERE Operation = 7 AND OrganizationId = @OrganizationId AND TenantId = @TenantId
                                AND ChangeId = @ChangeId AND SecurityRevision = @Revision)
                            THROW 51105, 'Decommission approval is required for this tenant revision.', 1;

                        IF @Operation <> 6 AND (@Operation <> 4 OR @ExpectedVersion IS NOT NULL)
                        BEGIN
                            SET @Changed = CASE WHEN @Operation = 7 OR (@Operation = 3 AND @State = 'RETIRED') THEN 0 ELSE 1 END;
                            SET @State = CASE @Operation WHEN 4 THEN 'ACTIVE' WHEN 5 THEN 'DECOMMISSIONED' ELSE 'RETIRED' END;
                            IF @Changed = 1
                            BEGIN
                                SET @Revision += 1;
                                UPDATE platform.Tenants SET State = @State, SecurityRevision = @Revision
                                WHERE TenantId = @TenantId;
                            END
                            INSERT platform.TenantRegistryAudit
                                (OrganizationId, OperationId, Operation, RequestHash, TenantId, ResultState, SecurityRevision,
                                 Changed, ActorLogin, ChangeId, VerifiedSchemaVersion)
                            VALUES (@OrganizationId, @OperationId, @Operation, @Hash, @TenantId, @State, @Revision,
                                    @Changed, ORIGINAL_LOGIN(), @ChangeId, @VerifiedSchemaVersion);
                        END
                    END
                    COMMIT TRANSACTION;
                END TRY
                BEGIN CATCH
                    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
                    THROW;
                END CATCH;

                SELECT @OrganizationId, @OperationId, @TenantId, @State, @Revision, @Changed,
                    CASE WHEN @Operation = 6 OR (@Operation = 4 AND @ExpectedVersion IS NULL AND @PriorOperation IS NULL)
                         THEN @ConnectionKey END AS VerificationKey,
                    CASE WHEN @Operation = 4 AND @ExpectedVersion IS NULL AND @PriorOperation IS NULL
                         THEN @Version END AS ExpectedVersion;
            END;
            """);

        Execute.Sql("""
            GRANT EXECUTE ON OBJECT::platform.ApplyTenantLifecycleCommand TO TenantRegistryOperator;
            GRANT EXECUTE ON OBJECT::platform.ApplyTenantLifecycleCommand TO TenantRestoreOperator;
            GRANT EXECUTE ON OBJECT::platform.ApplyTenantLifecycleCommand TO TenantRestoreVerifier;
            GRANT EXECUTE ON OBJECT::platform.ApplyTenantLifecycleCommand TO TenantDecommissionOperator;
            GRANT EXECUTE ON OBJECT::platform.ApplyTenantLifecycleCommand TO TenantDecommissionApprover;
            """);
    }

    public override void Down() =>
        throw new NotSupportedException("Tenant lifecycle and audit history require an explicit recovery plan.");
}
