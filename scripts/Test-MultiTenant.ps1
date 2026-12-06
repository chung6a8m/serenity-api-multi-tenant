param(
    [ValidateSet('All', 'Clients')]
    [string] $Scope = 'All',
    [ValidatePattern('^(localhost|127\.0\.0\.1|\(localdb\)\\[A-Za-z0-9_-]+)$')]
    [string] $SqlServer = 'localhost',
    [string] $OutputDirectory
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$repository = Split-Path -Parent $PSScriptRoot
$measurements = [System.Collections.Generic.List[object]]::new()
$started = [DateTimeOffset]::Now
$environment = @{}
foreach ($name in @('SAPI_PROOF_SQL_SERVER', 'SAPI_SQL_TEST_CONNECTION', 'SAPI_PROOF_HOST_DLL', 'SAPI_PROOF_NATIVE_DLL',
    'DOTNET_ENVIRONMENT', 'ASPNETCORE_ENVIRONMENT')) {
    $environment[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
}

function Invoke-Receipt {
    param([string] $Name, [string] $Command, [string[]] $Arguments)
    $log = Join-Path $output "$Name.txt"
    Write-Host "Running $Name"
    $timer = [Diagnostics.Stopwatch]::StartNew()
    & $Command @Arguments 2>&1 | Out-File -LiteralPath $log -Encoding utf8
    $exitCode = $LASTEXITCODE
    $measurements.Add([ordered]@{
        name = $Name
        command = @($Command) + $Arguments
        exitCode = $exitCode
        elapsedSeconds = [Math]::Round($timer.Elapsed.TotalSeconds, 2)
        log = "$Name.txt"
        sha256 = (Get-FileHash -LiteralPath $log).Hash.ToLowerInvariant()
    })
    if ($exitCode -ne 0) {
        throw "$Name exited with code $exitCode. See $Name.txt in $output."
    }
}

Push-Location $repository
try {
    $source = git rev-parse --verify HEAD
    if ($LASTEXITCODE -ne 0) { throw 'Cannot determine the source commit.' }
    git diff --quiet --ignore-cr-at-eol HEAD --
    if ($LASTEXITCODE -gt 1) { throw 'Cannot determine the tracked worktree status.' }
    $trackedMatches = $LASTEXITCODE -eq 0
    $untracked = @(git ls-files --others --exclude-standard)
    if ($LASTEXITCODE -ne 0) { throw 'Cannot determine the untracked worktree status.' }

    if (!$OutputDirectory) {
        $runId = $started.ToString('yyyyMMdd-HHmmss-fff') + '-' + $source.Substring(0, 8)
        $OutputDirectory = "artifacts/mt-08/$runId"
    }
    $output = [IO.Path]::GetFullPath($OutputDirectory, $repository)
    $null = New-Item -ItemType Directory -Path $output
    $repoOutput = [IO.Path]::GetRelativePath($repository, $output)
    $env:SAPI_PROOF_SQL_SERVER = $SqlServer
    $env:SAPI_SQL_TEST_CONNECTION = "Server=$SqlServer;Integrated Security=True;Encrypt=True;TrustServerCertificate=True"
    $env:DOTNET_ENVIRONMENT = $null
    $env:ASPNETCORE_ENVIRONMENT = $null
    $result = 'Failed'
    $contractHashes = [ordered]@{}

    try {
        $sqlQuery = "SET NOCOUNT ON; SELECT CONVERT(varchar(100), SERVERPROPERTY('Edition')), CONVERT(varchar(100), SERVERPROPERTY('ProductVersion'));"
        Invoke-Receipt 'sql-server' 'sqlcmd' @('-S', $SqlServer, '-E', '-C', '-b', '-l', '5', '-W', '-h', '-1', '-Q', $sqlQuery)
        Invoke-Receipt 'dotnet-sdk' 'dotnet' @('--info')
        Invoke-Receipt 'node' 'node' @('--version')
        Invoke-Receipt 'https-development-certificate' 'dotnet' @('dev-certs', 'https', '--check', '--trust')
        $buildOutput = Join-Path $output 'build'
        Invoke-Receipt 'build' 'dotnet' @('build', 'SerenityApi.slnx', '--artifacts-path', $buildOutput, '-p:RestoreLockedMode=true')
        $env:SAPI_PROOF_NATIVE_DLL = Join-Path $buildOutput 'bin/SerenityApi.DotnetProbe/debug/SerenityApi.DotnetProbe.dll'
        Invoke-Receipt 'web-restore' 'npm' @('--prefix', 'clients/web-probe', 'ci', '--ignore-scripts')
        Invoke-Receipt 'web-unit' 'npm' @('--prefix', 'clients/web-probe', 'test')

        $hostOutput = Join-Path $repoOutput 'host'
        Invoke-Receipt 'host-publish' 'pwsh' @('-NoProfile', '-File', 'scripts/Publish-SapiHost.ps1', '-OutputDirectory', $hostOutput)
        $env:SAPI_PROOF_HOST_DLL = Join-Path $output 'host/publish/SerenityApi.Web.dll'
        foreach ($profile in @('api-v1', 'tenant-v1')) {
            $snapshot = Join-Path $output "$profile.openapi.json"
            $tenantMode = if ($profile -eq 'tenant-v1') { 'true' } else { 'false' }
            Invoke-Receipt "export-$profile" 'dotnet' @($env:SAPI_PROOF_HOST_DLL, '--export-openapi', $snapshot,
                '--environment', 'Development', '--Authentication:EnableProofClient=true',
                '--Authentication:EnableManagedHost=false', "--MultiTenancy:Enabled=$tenantMode")
            $digest = (Get-FileHash -LiteralPath $snapshot).Hash
            if ($digest -ne (Get-FileHash -LiteralPath "docs/contracts/$profile.openapi.json").Hash) {
                throw "$profile OpenAPI export differs from the checked-in contract."
            }
            $contractHashes[$profile] = $digest.ToLowerInvariant()
        }
        Invoke-Receipt 'legacy-generated' 'node' @('scripts/api-contract.mjs', 'check')
        Invoke-Receipt 'tenant-generated' 'node' @('scripts/api-contract.mjs', 'check-tenant')

        Invoke-Receipt 'tenant-web-native' 'node' @('scripts/tenant-sdk-proof.mjs')
        Invoke-Receipt 'baseline-auth-web-native' 'node' @('scripts/contract-client-proof.mjs')
        Invoke-Receipt 'baseline-warehouse-web-native' 'node' @('scripts/contract-client-proof.mjs', '--warehouse')
        if ($Scope -eq 'All') {
            Invoke-Receipt 'generator-unit' 'node' @('--test', 'scripts/api-contract.test.mjs')
            Invoke-Receipt 'serialization-fixture' 'node' @('scripts/sdk-fixture.mjs', 'check')
            Invoke-Receipt 'typescript-restore' 'npm' @('--prefix', 'clients/typescript-sdk', 'ci', '--ignore-scripts')
            Invoke-Receipt 'typescript-sdk' 'npm' @('--prefix', 'clients/typescript-sdk', 'test')
            Invoke-Receipt 'dotnet-sdk-unit' 'dotnet' @('test', '--project', 'tests/SerenityApi.SdkTests',
                '--artifacts-path', $buildOutput, '--no-build')
            Invoke-Receipt 'sql-integration' 'dotnet' @('test', '--project', 'tests/SerenityApi.IntegrationTests',
                '--artifacts-path', $buildOutput, '--no-build')
        }
        $result = 'Passed'
    }
    finally {
        $packageManifest = Join-Path $output 'host/package-manifest.json'
        [ordered]@{
            source = $source
            trackedContentMatchesHead = $trackedMatches
            hasUntrackedFiles = $untracked.Count -ne 0
            scope = $Scope
            result = $result
            started = $started.ToString('o')
            finished = [DateTimeOffset]::Now.ToString('o')
            os = [Runtime.InteropServices.RuntimeInformation]::OSDescription
            openApiSha256 = $contractHashes
            packageManifestSha256 = if (Test-Path -LiteralPath $packageManifest) {
                (Get-FileHash -LiteralPath $packageManifest).Hash.ToLowerInvariant()
            }
            receipts = $measurements.ToArray()
        } | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $output 'manifest.json') -Encoding utf8
    }
    Write-Output (Join-Path $output 'manifest.json')
}
finally {
    foreach ($name in $environment.Keys) {
        [Environment]::SetEnvironmentVariable($name, $environment[$name], 'Process')
    }
    Pop-Location
}
