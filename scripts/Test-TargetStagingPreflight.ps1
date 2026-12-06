#requires -Version 7.0
param(
    [Parameter(Mandatory)] [string] $ConfigPath,
    [ValidateSet('All', 'ControlPlane', 'A', 'B')] [string] $Role = 'All',
    [switch] $ValidateOnly
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

try {
    $config = Get-Content -LiteralPath $ConfigPath -Raw | ConvertFrom-Json -AsHashtable
}
catch {
    throw 'BLOCKED: could not read the staging preflight JSON.'
}

$roles = @('ControlPlane', 'A', 'B')
if ($config.Environment -cne 'staging' -or $config.ExpectedHost -notmatch '^[A-Za-z0-9][A-Za-z0-9-]*$') {
    throw 'BLOCKED: set Environment to staging and ExpectedHost to the staging machine name.'
}
foreach ($inputRole in $roles) {
    $entry = $config[$inputRole]
    if (!$entry -or [string]::IsNullOrWhiteSpace($entry.Endpoint) -or
        [string]::IsNullOrWhiteSpace($entry.Catalog) -or [string]::IsNullOrWhiteSpace($entry.ExpectedLogin) -or
        $entry.ConnectionRef -notmatch '^env:([A-Za-z_][A-Za-z0-9_]*)$') {
        throw "BLOCKED: $inputRole needs Endpoint, Catalog, ExpectedLogin and an env: secret reference."
    }
    if ($inputRole -ne 'ControlPlane') {
        $tenantId = [guid]::Empty
        $organizationId = [guid]::Empty
        if (![guid]::TryParse($entry.TenantId, [ref] $tenantId) -or $tenantId -eq [guid]::Empty -or
            ![guid]::TryParse($entry.OrganizationId, [ref] $organizationId) -or $organizationId -eq [guid]::Empty -or
            [string]::IsNullOrWhiteSpace($entry.ConnectionKey)) {
            throw "BLOCKED: $inputRole needs nonempty tenant and organization GUIDs and a ConnectionKey."
        }
    }
}
if (@($roles | ForEach-Object { $config[$_].ConnectionRef } | Sort-Object -Unique).Count -ne 3 -or
    @($roles | ForEach-Object { "$($config[$_].Endpoint)/$($config[$_].Catalog)" } | Sort-Object -Unique).Count -ne 3 -or
    [guid] $config.A.TenantId -eq [guid] $config.B.TenantId -or $config.A.ConnectionKey -eq $config.B.ConnectionKey) {
    throw 'BLOCKED: use distinct runtime references, catalogs, tenant IDs and tenant connection keys.'
}

if ($ValidateOnly) {
    Write-Output 'Input shape verified offline. Staging BLOCKED, production NO-GO.'
    return
}
if ([Environment]::MachineName -ine $config.ExpectedHost) {
    throw 'BLOCKED: run the probe on the named staging host.'
}
[pscustomobject]@{
    Check = 'StagingHost'
    Machine = [Environment]::MachineName
    OS = [Runtime.InteropServices.RuntimeInformation]::OSDescription
    Architecture = [string] [Runtime.InteropServices.RuntimeInformation]::OSArchitecture
    UTC = [datetime]::UtcNow.ToString('o')
}

function Open-PreflightConnection($entry, $target) {
    try {
        $variable = $entry.ConnectionRef.Substring(4)
        $secret = [Environment]::GetEnvironmentVariable($variable, 'Process')
        if ([string]::IsNullOrWhiteSpace($secret)) { throw 'missing secret' }
        $builder = [System.Data.SqlClient.SqlConnectionStringBuilder]::new($secret)
        if ($builder.DataSource -ine $entry.Endpoint -or $builder.InitialCatalog -ine $entry.Catalog -or
            $builder.TrustServerCertificate -or $builder.AttachDBFilename -or $builder.FailoverPartner) {
            throw 'unexpected connection options'
        }
        $builder['Data Source'] = $target.Endpoint
        $builder['Initial Catalog'] = $target.Catalog
        $builder.Encrypt = $true
        $builder.PersistSecurityInfo = $false
        $builder.Pooling = $false
        $builder['Connect Timeout'] = 5
        $builder['ConnectRetryCount'] = 0
        $connection = [System.Data.SqlClient.SqlConnection]::new($builder.ConnectionString)
    }
    catch {
        throw 'BLOCKED: the connection reference is missing or its endpoint, catalog or TLS options differ from the preflight input.'
    }
    try {
        $connection.Open()
        return $connection
    }
    catch {
        $connection.Dispose()
        throw
    }
}

$common = @'
SET NOCOUNT ON;
IF DB_NAME() <> @catalog OR ORIGINAL_LOGIN() <> @login
    THROW 51080, 'Unexpected catalog or login.', 1;
IF IS_SRVROLEMEMBER('sysadmin') = 1 OR IS_MEMBER('db_owner') = 1 OR IS_MEMBER('db_ddladmin') = 1
    OR HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'CONTROL') = 1
    OR HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'ALTER') = 1
    OR HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'ALTER ANY ROLE') = 1
    OR HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'ALTER ANY USER') = 1
    OR HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'CREATE TABLE') = 1
    OR HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'BACKUP DATABASE') = 1
    OR HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'BACKUP LOG') = 1
    THROW 51081, 'Unexpected elevated runtime permissions.', 1;
'@
$controlPlane = @'
IF NOT EXISTS (SELECT 1 FROM platform.Tenants WHERE TenantId = @tenantA AND OrganizationId = @orgA AND ConnectionKey = @keyA AND State = 'ACTIVE')
    OR NOT EXISTS (SELECT 1 FROM platform.Tenants WHERE TenantId = @tenantB AND OrganizationId = @orgB AND ConnectionKey = @keyB AND State = 'ACTIVE')
    THROW 51082, 'Registry mapping or tenant state mismatch.', 1;
IF EXISTS (SELECT 1 FROM (VALUES
   ('platform.TenantMemberships','UPDATE'), ('auth.TokenFamilies','INSERT'), ('auth.TokenFamilies','UPDATE'),
   ('platform.WarehouseWriteFences','INSERT'), ('platform.WarehouseWriteFences','DELETE')
) AS required(ObjectName, PermissionName)
   WHERE COALESCE(HAS_PERMS_BY_NAME(required.ObjectName, 'OBJECT', required.PermissionName), 0) <> 1)
    THROW 51083, 'Missing runtime auth or fence grant.', 1;
IF IS_MEMBER('TenantRegistryOperator') = 1 OR IS_MEMBER('TenantRestoreOperator') = 1 OR IS_MEMBER('TenantRestoreVerifier') = 1
    OR HAS_PERMS_BY_NAME('platform.ApplyTenantRegistryCommand', 'OBJECT', 'EXECUTE') = 1
    THROW 51084, 'Unexpected lifecycle operator access.', 1;
'@
$tenant = @'
IF NOT EXISTS (SELECT 1 FROM dbo.TenantDatabaseIdentity WHERE Id = 1 AND TenantId = @tenant)
    THROW 51085, 'Catalog tenant identity mismatch.', 1;
IF EXISTS (SELECT 1 FROM (VALUES
   ('dbo.Warehouses','SELECT'), ('dbo.Warehouses','INSERT'), ('dbo.Warehouses','UPDATE'), ('dbo.Warehouses','DELETE'),
   ('dbo.WarehouseMutationAudit','INSERT')
) AS required(ObjectName, PermissionName)
   WHERE COALESCE(HAS_PERMS_BY_NAME(required.ObjectName, 'OBJECT', required.PermissionName), 0) <> 1)
    THROW 51086, 'Missing runtime Warehouse or audit grant.', 1;
'@

$selected = if ($Role -eq 'All') { $roles } else { @($Role) }
foreach ($runtime in $selected) {
    $entry = $config[$runtime]
    $connection = $null
    try {
        $connection = Open-PreflightConnection $entry $entry
        $command = $connection.CreateCommand()
        $command.CommandTimeout = 5
        [void] $command.Parameters.AddWithValue('@catalog', [string] $entry.Catalog)
        [void] $command.Parameters.AddWithValue('@login', [string] $entry.ExpectedLogin)
        if ($runtime -eq 'ControlPlane') {
            $command.CommandText = "$common$([Environment]::NewLine)$controlPlane"
            foreach ($peer in @('A', 'B')) {
                [void] $command.Parameters.AddWithValue("@tenant$peer", [guid] $config[$peer].TenantId)
                [void] $command.Parameters.AddWithValue("@org$peer", [guid] $config[$peer].OrganizationId)
                [void] $command.Parameters.AddWithValue("@key$peer", [string] $config[$peer].ConnectionKey)
            }
        }
        else {
            $command.CommandText = "$common$([Environment]::NewLine)$tenant"
            [void] $command.Parameters.AddWithValue('@tenant', [guid] $entry.TenantId)
        }
        [void] $command.ExecuteNonQuery()
        [pscustomobject]@{ Check = $runtime; Catalog = $connection.Database; SQLVersion = $connection.ServerVersion; Result = 'PASS' }
    }
    catch {
        $errorCode = $_.Exception.GetBaseException()
        if ($errorCode -is [System.Data.SqlClient.SqlException]) {
            throw "BLOCKED: $runtime preflight failed with SQL error $($errorCode.Number)."
        }
        throw "BLOCKED: $role preflight did not complete. Check the host's credential reference and SQL client."
    }
    finally {
        if ($connection) { $connection.Dispose() }
    }
}

foreach ($pair in @(@('A', 'B'), @('B', 'A'))) {
    $from, $to = $pair
    if ($from -notin $selected) { continue }
    $peerConnection = $null
    try {
        $peerConnection = Open-PreflightConnection $config[$from] $config[$to]
    }
    catch {
        $errorCode = $_.Exception.GetBaseException()
        if ($errorCode -isnot [System.Data.SqlClient.SqlException] -or $errorCode.Number -notin @(916, 4060, 18456)) {
            throw "BLOCKED: $from to $to did not produce a known SQL access denial."
        }
        [pscustomobject]@{ Check = "$from to $to"; SqlError = $errorCode.Number; Result = 'PASS: denied' }
    }
    finally {
        if ($peerConnection) { $peerConnection.Dispose() }
    }
    if ($peerConnection) { throw "FAIL: runtime $from opened the catalog for $to." }
}
Write-Output "Read-only checks complete for $Role. Keep staging BLOCKED until outstanding checks are verified. Production NO-GO."
