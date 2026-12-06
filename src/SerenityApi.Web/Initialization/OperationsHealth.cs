using Microsoft.Data.SqlClient;
using SerenityApi.Authentication;
using System.Data;
using SerenityApi.Multitenancy;

namespace SerenityApi.Initialization;

internal sealed class OperationsHealth(IConfiguration configuration, ILogger<OperationsHealth> logger, TenantMode tenantMode)
{
    private int databaseUnavailable;
    private int keysUnavailable;
    private int clientUnavailable;

    internal static IResult ProbeResponse(HttpContext context, bool ready)
    {
        context.Response.Headers.CacheControl = "no-store";
        return Results.Json(new { Status = ready ? "ok" : "unavailable" }, JSON.Defaults.Strict,
            statusCode: ready ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable);
    }

    internal async Task<bool> DatabaseReadyAsync(bool administrationReads, bool administrationWrites, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            await using var connection = NewConnection();
            await connection.OpenAsync(deadline.Token);
            using var command = connection.CreateCommand();
            command.CommandTimeout = 5;
            // Resolve the schema and permissions of both migration owners with one bounded round trip.
            command.CommandText = """
                IF COALESCE(CONVERT(nvarchar(60), DATABASEPROPERTYEX(DB_NAME(), 'Updateability')), '') <> 'READ_WRITE'
                    OR COALESCE(CONVERT(nvarchar(60), DATABASEPROPERTYEX(DB_NAME(), 'UserAccess')), '') <> 'MULTI_USER'
                    OR NOT EXISTS (
                        SELECT 1 FROM sys.triggers
                        WHERE object_id = OBJECT_ID(N'dbo.Users_QueueTokenRevocation', N'TR')
                            AND parent_id = OBJECT_ID(N'dbo.Users', N'U') AND is_disabled = 0
                    )
                    THROW 51044, 'Security database readiness preconditions failed.', 1;
                SELECT TOP (0) SecurityRevision, IsActive, Version FROM dbo.Users;
                IF @administrationReads = 1
                BEGIN
                    SELECT TOP (0) RoleId, Version FROM dbo.Roles;
                    SELECT TOP (0) UserId, RoleId FROM dbo.UserRoles;
                    SELECT TOP (0) UserId, PermissionKey, Granted FROM dbo.UserPermissions;
                    SELECT TOP (0) RoleId, PermissionKey FROM dbo.RolePermissions;
                END;
                SELECT TOP (0) ClientId, ApplicationId, Generation FROM auth.ManagedClients;
                SELECT TOP (0) * FROM dbo.PermissionGeneration;
                IF @tenantMode = 1
                BEGIN
                    SELECT TOP (0) TenantId, ConnectionKey, Version FROM platform.Tenants;
                    SELECT TOP (0) TenantId, UserId, IsActive, Version FROM platform.TenantMemberships;
                    SELECT TOP (0) TenantId, ClientId, IsActive, Version FROM platform.TenantClients;
                    SELECT TOP (0) TenantId, Revision FROM platform.TenantAclVersions;
                    SELECT TOP (0) TenantId, RoleId FROM platform.TenantRoles;
                    SELECT TOP (0) TenantId, UserId, RoleId FROM platform.TenantUserRoles;
                    SELECT TOP (0) TenantId, RoleId, PermissionKey FROM platform.TenantRolePermissions;
                    SELECT TOP (0) TenantId, UserId, PermissionKey, Granted FROM platform.TenantUserPermissions;
                    SELECT TOP (0) TenantId, Revision, Operation FROM platform.TenantAclAudit;
                    IF EXISTS (
                        SELECT 1 FROM (VALUES (N'TenantRoles'), (N'TenantUserRoles'),
                            (N'TenantRolePermissions'), (N'TenantUserPermissions')) AS objects(Name)
                        WHERE NOT EXISTS (
                            SELECT 1 FROM sys.triggers AS t
                            WHERE t.parent_id = OBJECT_ID(N'platform.' + objects.Name, N'U')
                                AND t.name = objects.Name + N'_AdvanceAclVersion' AND t.is_disabled = 0
                        )
                    )
                        THROW 51044, 'Tenant ACL version triggers are unavailable.', 1;
                    IF COALESCE(HAS_PERMS_BY_NAME(N'platform.TenantMemberships', 'OBJECT', 'UPDATE'), 0) <> 1
                        THROW 51045, 'Required tenant session write permissions are unavailable.', 1;
                    IF @administrationWrites = 1 AND EXISTS (
                        SELECT 1 FROM (VALUES
                            (N'platform.TenantRoles', N'INSERT'), (N'platform.TenantRoles', N'UPDATE'),
                            (N'platform.TenantRoles', N'DELETE'), (N'platform.TenantUserRoles', N'INSERT'),
                            (N'platform.TenantUserRoles', N'DELETE'), (N'platform.TenantUserPermissions', N'INSERT'),
                            (N'platform.TenantUserPermissions', N'UPDATE'), (N'platform.TenantUserPermissions', N'DELETE'),
                            (N'platform.TenantRolePermissions', N'INSERT'), (N'platform.TenantRolePermissions', N'DELETE'),
                            (N'platform.TenantAclAudit', N'INSERT')
                        ) AS required(ObjectName, PermissionName)
                        WHERE COALESCE(HAS_PERMS_BY_NAME(required.ObjectName, 'OBJECT', required.PermissionName), 0) <> 1
                    )
                        THROW 51045, 'Required tenant administration write permissions are unavailable.', 1;
                END
                ELSE
                    SELECT TOP (0) * FROM dbo.Warehouses;
                SELECT TOP (0) UserId, SecurityRevision, CompletedAt FROM dbo.AccountTokenRevocations;
                SELECT TOP (0) Id, SecurityRevision, ClientGeneration, TenantId, TenantBinding, RevokedAt, CleanupCompletedAt FROM auth.TokenFamilies;
                SELECT TOP (0) Id, RevokedAt FROM auth.BrowserLoginSessions;
                SELECT TOP (0) Id, ClientId FROM auth.OpenIddictApplications;
                SELECT TOP (0) Id, Status FROM auth.OpenIddictAuthorizations;
                SELECT TOP (0) Id, Status FROM auth.OpenIddictTokens;
                SELECT TOP (0) Id, Name FROM auth.OpenIddictScopes;
                IF EXISTS (
                    SELECT 1
                    FROM (VALUES
                        (N'dbo.Users', N'UPDATE'),
                        (N'dbo.AccountTokenRevocations', N'UPDATE'),
                        (N'auth.BrowserLoginSessions', N'INSERT'),
                        (N'auth.BrowserLoginSessions', N'UPDATE'),
                        (N'auth.TokenFamilies', N'INSERT'),
                        (N'auth.TokenFamilies', N'UPDATE'),
                        (N'auth.OpenIddictAuthorizations', N'INSERT'),
                        (N'auth.OpenIddictAuthorizations', N'UPDATE'),
                        (N'auth.OpenIddictTokens', N'INSERT'),
                        (N'auth.OpenIddictTokens', N'UPDATE')
                    ) AS required(ObjectName, PermissionName)
                    WHERE COALESCE(HAS_PERMS_BY_NAME(required.ObjectName, 'OBJECT', required.PermissionName), 0) <> 1
                )
                    THROW 51045, 'Required security or business write permissions are unavailable.', 1;

                IF @tenantMode = 0 AND (
                    COALESCE(HAS_PERMS_BY_NAME(N'dbo.Warehouses', 'OBJECT', 'INSERT'), 0) <> 1 OR
                    COALESCE(HAS_PERMS_BY_NAME(N'dbo.Warehouses', 'OBJECT', 'UPDATE'), 0) <> 1 OR
                    COALESCE(HAS_PERMS_BY_NAME(N'dbo.Warehouses', 'OBJECT', 'DELETE'), 0) <> 1)
                    THROW 51045, 'Required business write permissions are unavailable.', 1;

                IF @tenantMode = 0 AND @administrationWrites = 1 AND COL_LENGTH(N'dbo.AdministrationAudit', N'PermissionDelta') IS NULL
                    THROW 51044, 'Administration audit schema is unavailable.', 1;

                IF @tenantMode = 0 AND @administrationWrites = 1 AND EXISTS (
                    SELECT 1
                    FROM (VALUES
                        (N'dbo.Users', N'INSERT'),
                        (N'dbo.Users', N'DELETE'),
                        (N'dbo.Roles', N'INSERT'),
                        (N'dbo.Roles', N'UPDATE'),
                        (N'dbo.Roles', N'DELETE'),
                        (N'dbo.UserRoles', N'INSERT'),
                        (N'dbo.UserRoles', N'DELETE'),
                        (N'dbo.UserPermissions', N'INSERT'),
                        (N'dbo.UserPermissions', N'DELETE'),
                        (N'dbo.RolePermissions', N'INSERT'),
                        (N'dbo.RolePermissions', N'DELETE'),
                        (N'dbo.AdministrationAudit', N'INSERT')
                    ) AS required(ObjectName, PermissionName)
                    WHERE COALESCE(HAS_PERMS_BY_NAME(required.ObjectName, 'OBJECT', required.PermissionName), 0) <> 1
                )
                    THROW 51045, 'Required administration write permissions are unavailable.', 1;
                """;
            command.Parameters.Add("@administrationReads", SqlDbType.Bit).Value = administrationReads;
            command.Parameters.Add("@tenantMode", SqlDbType.Bit).Value = tenantMode.Enabled;
            command.Parameters.Add("@administrationWrites", SqlDbType.Bit).Value = administrationWrites;
            await command.ExecuteNonQueryAsync(deadline.Token);
            if (Interlocked.Exchange(ref databaseUnavailable, 0) != 0)
                logger.LogInformation("Security database readiness recovered.");
            return true;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested &&
            exception is SqlException or InvalidOperationException or OperationCanceledException or ArgumentException)
        {
            if (Interlocked.Exchange(ref databaseUnavailable, 1) == 0)
                logger.LogWarning("Security database readiness failed with {FailureCategory} and SQL error {SqlErrorNumber}.",
                    exception.GetType().Name, (exception as SqlException)?.Number);
            return false;
        }
    }

    internal async Task WarnOnStaleCleanupAsync(TimeProvider clock, CancellationToken cancellationToken)
    {
        var warningAge = TimeSpan.FromSeconds(configuration.GetValue("Operations:CleanupWarningAgeSeconds", 300));
        var now = clock.GetUtcNow();
        await using var connection = NewConnection();
        await connection.OpenAsync(cancellationToken);
        using var command = connection.CreateCommand();
        command.CommandTimeout = 5;
        command.CommandText = """
            SELECT 'Account', MIN(CreatedAt) FROM dbo.AccountTokenRevocations WHERE CompletedAt IS NULL AND CreatedAt <= @cutoff
            UNION ALL
            SELECT 'TokenFamily', MIN(RevokedAt) FROM auth.TokenFamilies WHERE CleanupCompletedAt IS NULL AND RevokedAt <= @cutoff;
            """;
        command.Parameters.Add("@cutoff", SqlDbType.DateTimeOffset).Value = now - warningAge;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            if (!reader.IsDBNull(1))
                logger.LogWarning("Revocation cleanup backlog is stale for {Queue}; oldest item age is {AgeSeconds} seconds.",
                    reader.GetString(0), (long)(now - reader.GetDateTimeOffset(1)).TotalSeconds);
        }
    }

    internal bool KeysReady(ManagedAuthenticationKeys keys, IServiceProvider services)
    {
        var ready = keys.ActiveCertificatesAreValid();
        if (ready)
        {
            try
            {
                keys.ValidateKeyRing(services);
            }
            catch (InvalidOperationException)
            {
                ready = false;
            }
        }

        if (ready && Interlocked.Exchange(ref keysUnavailable, 0) != 0)
            logger.LogInformation("Authentication key readiness recovered.");
        else if (!ready && Interlocked.Exchange(ref keysUnavailable, 1) == 0)
            logger.LogWarning("Authentication key readiness failed with {FailureCategory}.",
                keys.ActiveCertificatesAreValid() ? "CookieKeyRingUnavailable" : "TokenCertificateInvalid");
        return ready;
    }

    internal async Task<bool> ManagedClientReadyAsync(ManagedClientRegistry registry, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        bool ready;
        try
        {
            ready = await registry.IsReadyAsync(deadline.Token);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested &&
            exception is SqlException or InvalidOperationException or OperationCanceledException)
        {
            ready = false;
        }

        if (ready && Interlocked.Exchange(ref clientUnavailable, 0) != 0)
            logger.LogInformation("Managed client registration readiness recovered.");
        else if (!ready && Interlocked.Exchange(ref clientUnavailable, 1) == 0)
            logger.LogWarning("Managed client registration readiness failed. Verify the configured client against the auth store.");
        return ready;
    }

    private SqlConnection NewConnection()
    {
        var settings = new SqlConnectionStringBuilder(configuration["ConnectionStrings:Default:ConnectionString"]);
        settings.ConnectTimeout = settings.ConnectTimeout == 0 ? 5 : Math.Min(settings.ConnectTimeout, 5);
        return new SqlConnection(settings.ConnectionString);
    }
}
