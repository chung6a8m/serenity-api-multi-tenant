using FluentMigrator;

namespace SerenityApi.Migrations.DefaultDB;

[DefaultDB, MigrationKey(20261206_1500)]
public sealed class DefaultDB_20261206_1500_TenantRegistryOperations : Migration
{
    public override void Up()
    {
        Execute.Sql("""
            CREATE FUNCTION platform.AreTenantLabelsValid(@Code nvarchar(max), @DisplayName nvarchar(max))
            RETURNS bit
            WITH SCHEMABINDING
            AS
            BEGIN
                IF @Code IS NULL OR DATALENGTH(@Code) NOT BETWEEN 2 AND 128 OR
                    @DisplayName IS NULL OR DATALENGTH(@DisplayName) NOT BETWEEN 2 AND 400
                    RETURN 0;

                DECLARE @Hyphen int = UNICODE(N'-');
                DECLARE @Index int = 1, @CodeUnit int, @PreviousUnit int = @Hyphen;
                DECLARE @Length int = DATALENGTH(@Code) / 2;
                WHILE @Index <= @Length
                BEGIN
                    -- Use UTF-16 units under BIN2 to reject even embedded NUL and avoid collation equivalence.
                    SET @CodeUnit = UNICODE(SUBSTRING(@Code COLLATE Latin1_General_100_BIN2, @Index, 1));
                    IF @CodeUnit IS NULL OR NOT (@CodeUnit BETWEEN 48 AND 57 OR @CodeUnit BETWEEN 65 AND 90 OR
                        @CodeUnit BETWEEN 97 AND 122 OR
                        (@CodeUnit = @Hyphen AND @PreviousUnit <> @Hyphen AND @Index < @Length))
                        RETURN 0;
                    SET @PreviousUnit = @CodeUnit;
                    SET @Index += 1;
                END

                DECLARE @HasText bit = 0;
                SET @Index = 1;
                SET @Length = DATALENGTH(@DisplayName) / 2;
                WHILE @Index <= @Length
                BEGIN
                    SET @CodeUnit = UNICODE(SUBSTRING(@DisplayName COLLATE Latin1_General_100_BIN2, @Index, 1));
                    IF @CodeUnit IS NULL OR @CodeUnit < 32 OR @CodeUnit BETWEEN 127 AND 159 OR @CodeUnit IN (8232, 8233)
                        RETURN 0;
                    -- Unicode spaces, zero-width space and BOM alone do not form a display name.
                    IF @CodeUnit NOT IN (32, 160, 5760, 8203, 8239, 8287, 12288, 65279)
                        AND @CodeUnit NOT BETWEEN 8192 AND 8202
                        SET @HasText = 1;
                    SET @Index += 1;
                END

                RETURN @HasText;
            END;
            """);

        Execute.Sql("""
            ALTER TABLE platform.Tenants WITH CHECK ADD CONSTRAINT CK_PlatformTenants_RegistryLabels
                CHECK (platform.AreTenantLabelsValid(Code, DisplayName) = 1);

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
                    IF @TenantId IS NOT NULL OR platform.AreTenantLabelsValid(@Code, @DisplayName) = 0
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
