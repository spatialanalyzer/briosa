[CmdletBinding()]
param(
    [string]$Run,
    [string]$PackageDirectory,
    [uri]$ServerAddress,
    [string]$EvidenceDirectory,
    [string]$ScriptCommit,
    [switch]$ConfirmLicensedSpatialAnalyzerTest,
    [switch]$ConfirmStationPreconditions
)

if (-not $ConfirmLicensedSpatialAnalyzerTest) {
    throw 'Not started. Pass -ConfirmLicensedSpatialAnalyzerTest only after the maintainer authorizes this exact run.'
}

function Assert-CliLifecycleReviewedCheckout([string]$ScriptCommit) {
    if ($ScriptCommit -cnotmatch '\A[0-9a-f]{40}\z') {
        throw 'Not started. Provide the full reviewed SHA in -ScriptCommit.'
    }
    $git = Get-Command git -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $git) { throw 'Not started. Git is required to verify the reviewed checkout.' }
    $PSNativeCommandUseErrorActionPreference = $false
    $files = @('Test-LicensedCliLifecycle.ps1', 'Invoke-CliLifecycle.ps1', 'Invoke-CliSmoke.ps1')
    $objects = @('HEAD') + @($files | ForEach-Object { "HEAD:./$_" })
    $reviewed = @(& $git.Source -C $PSScriptRoot rev-parse @objects 2>$null)
    if ($LASTEXITCODE -ne 0 -or $reviewed.Count -ne $objects.Count -or
        -not [string]::Equals($reviewed[0], $ScriptCommit, [StringComparison]::Ordinal)) {
        throw 'Not started. Checkout HEAD must equal the reviewed -ScriptCommit and contain the lifecycle scripts.'
    }
    # Git normalizes checkout line endings and hashes even assume-unchanged files.
    $working = @(& $git.Source -C $PSScriptRoot hash-object -- @files 2>$null)
    if ($LASTEXITCODE -ne 0 -or $working.Count -ne $files.Count) {
        throw 'Not started. The lifecycle scripts must match the reviewed commit.'
    }
    for ($index = 0; $index -lt $working.Count; $index++) {
        if (-not [string]::Equals($working[$index], $reviewed[$index + 1], [StringComparison]::Ordinal)) {
            throw 'Not started. The lifecycle scripts must match the reviewed commit.'
        }
    }
}

$ErrorActionPreference = 'Stop'
Set-StrictMode -Off # Missing JSON members are explicitly checked as null.
if (-not $IsWindows -or -not [Environment]::Is64BitProcess) {
    throw 'Not started. The licensed CLI lifecycle check requires 64-bit Windows PowerShell 7.'
}
if ($Run -cnotin @('A', 'B') -or -not $PackageDirectory -or -not $ServerAddress -or -not $EvidenceDirectory) {
    throw 'Not started. Provide -Run A or B, -PackageDirectory, -ServerAddress and -EvidenceDirectory.'
}
Assert-CliLifecycleReviewedCheckout $ScriptCommit
if (-not $ConfirmStationPreconditions) {
    throw 'Not started. Review the four station preconditions in the procedure before passing -ConfirmStationPreconditions.'
}

. (Join-Path $PSScriptRoot 'Invoke-CliSmoke.ps1')
. (Join-Path $PSScriptRoot 'Invoke-CliLifecycle.ps1')
$endpoint = Get-CliSmokeEndpoint $ServerAddress
if (-not $endpoint) { throw 'Not started. Use a loopback HTTP address with its explicit port.' }
function Invoke-LicensedCliLifecycle([string]$Run, [string]$PackageDirectory, [string]$Endpoint,
    [string]$EvidenceDirectory, [string]$ScriptCommit) {
    $evidence = New-CliLifecycleEvidence
    $evidence.evidence_kind = 'licensed'
    $evidence.run = $Run
    $evidence.script_commit = $ScriptCommit
    $evidence.script_sha256 = [ordered]@{}
    $evidence.package_files = [ordered]@{}
    $evidence.operator_confirmations = [Collections.Generic.List[object]]::new()
    $check = 'evidence_destination'
    $progressFile = $null
    $record = $null
    $profile = $null
    $wire = @{ run = $Run; endpoint = $Endpoint; mcp = $null; mcp_exit_code = $null }
    $failure = $null
    $evidenceIoFailed = $false
    $progress = {
        param($Row)
        $json = $Row | ConvertTo-Json -Depth 10 -Compress
        $progressFile.Write([Text.Encoding]::UTF8.GetBytes($json + [Environment]::NewLine))
        $progressFile.Flush($true)
        if ($Row.step) { Write-Host "CLI lifecycle step $($Row.step) ($($Row.surface) $($Row.command)), $($Row.outcome)." }
    }
    $confirmations = {
        param([string]$Surface)
        $confirmation = [ordered]@{
            surface = $Surface
            package_serves_port = $true
            connected_spatial_analyzer_attestation_omitted = $true
            no_other_sdk_client = $true
            exclusive_station = $true
        }
        $evidence.operator_confirmations.Add($confirmation)
        & $progress $confirmation
    }
    try {
        Initialize-CliSmokeProfile
        $destination = Resolve-CliSmokeDirectory $EvidenceDirectory
        $temp = Resolve-CliSmokeDirectory ([IO.Path]::GetTempPath())
        $localAppData = [Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)
        if (-not $localAppData) { throw 'Local AppData is unavailable.' }
        $realResults = Resolve-CliSmokeDirectory (Join-Path $localAppData 'Briosa\cli\2026.1.0529.7\results')
        foreach ($directory in @($destination, $temp)) {
            if ((Test-CliSmokeDirectoryWithin $directory $realResults) -or
                (Test-CliSmokeDirectoryWithin $realResults $directory)) { throw 'Directory overlaps real results.' }
        }
        for ($ancestor = [IO.DirectoryInfo]::new($destination); $ancestor; $ancestor = $ancestor.Parent) {
            if (Test-Path -LiteralPath (Join-Path $ancestor.FullName '.git')) { throw 'Evidence must be outside the repository.' }
        }
        $null = [IO.Directory]::CreateDirectory($destination)
        Assert-NoReparsePoint $destination
        $baseName = "briosa-cli-lifecycle-licensed-$([Guid]::NewGuid().ToString('N'))"
        $recordPath = Join-Path $destination "$baseName.json"
        $temporaryRecordPath = "$recordPath.tmp"
        $record = [IO.File]::Open($temporaryRecordPath, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write)
        $progressFile = [IO.File]::Open((Join-Path $destination "$baseName.progress.jsonl"),
            [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::Read)
        & $confirmations 'CLI'

        $check = 'package_identity'
        $packageRoot = Resolve-CliSmokeDirectory $PackageDirectory
        foreach ($file in @('Test-LicensedCliLifecycle.ps1', 'Invoke-CliLifecycle.ps1', 'Invoke-CliSmoke.ps1')) {
            $evidence.script_sha256[$file] = (Get-FileHash -LiteralPath (Join-Path $PSScriptRoot $file) -Algorithm SHA256).Hash
        }
        $checksumFile = Get-Item -LiteralPath (Join-Path $packageRoot 'files.sha256') -Force
        if ($checksumFile -isnot [IO.FileInfo] -or ($checksumFile.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw 'The package checksum file is unavailable.'
        }
        $checksums = [IO.File]::ReadAllLines($checksumFile.FullName)
        foreach ($file in @('Briosa.Cli.exe', 'Briosa.Server.exe', 'manifest.json')) {
            $path = Join-Path $packageRoot $file
            $item = Get-Item -LiteralPath $path -Force
            if ($item -isnot [IO.FileInfo] -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                throw 'Package file is unavailable.'
            }
            $hash = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
            $published = @($checksums | Where-Object { $_ -cmatch "^[0-9a-fA-F]{64}  $([regex]::Escape($file))$" })
            if ($published.Count -ne 1 -or -not [string]::Equals($published[0], "$hash  $file", [StringComparison]::OrdinalIgnoreCase)) {
                throw 'Package file checksum did not match.'
            }
            $evidence.package_files[$file] = [ordered]@{ sha256 = $hash }
        }
        $package = Read-CliLifecyclePackage $packageRoot
        $version = $package.briosa_version -split '[-+]', 2
        if ([version]$version[0] -lt [version]'0.12.0') { throw 'Package predates the connected version probe.' }
        $evidence.package = $package
        $wire.exe = Join-Path $packageRoot 'Briosa.Cli.exe'
        $check = 'disposable_profile'
        $profile = New-CliSmokeProfile (Join-Path $temp "$baseName-profile")
        Assert-CliLifecycleProfile $profile.LocalAppData
        $wire.local_app_data = $profile.LocalAppData
        $scenario = @{
            Run = $Run; Endpoint = $Endpoint; Package = $package; Evidence = $evidence; Progress = $progress
            Transport = { param($Surface, $Spec, $Arguments, $Id) Invoke-CliLifecycleWire $wire $Surface $Spec $Arguments $Id }
        }
        $check = 'response'
        Invoke-CliLifecycleScenario @scenario -Surface CLI
        if ($Run -ceq 'A') {
            $check = 'mcp_station_preconditions'
            Write-Host 'Reconfirm that the reviewed package serves the port with its real worker, connected version attestation is absent, no other SDK client is attached, and the desk is exclusive.'
            Write-Host 'Verify that the same single SpatialAnalyzer still owns the SDK communication ports and the SDK is stopped.'
            if (-not (Test-CliSmokeEqual (Read-Host 'Enter CONFIRM to begin MCP') 'CONFIRM')) { throw 'MCP confirmation was withheld.' }
            & $confirmations 'MCP'
            $check = 'mcp_start'
            Start-CliLifecycleMcp $wire $evidence $progress
            Invoke-CliLifecycleScenario @scenario -Surface MCP
        }
    }
    catch {
        if (-not $evidence.failed_check) { $evidence.failed_check = $check }
        $failure = "CLI lifecycle check failed at '$($evidence.failed_check)'."
    }
    finally {
        if ($wire.mcp) {
            try { Stop-CliLifecycleMcp $wire }
            catch { $evidence.secondary_cleanup_diagnostic_codes.Add('mcp_cleanup') }
            $evidence.mcp_process_exit_code = $wire.mcp_exit_code
        }
        if ($profile) {
            $profileRemoved = $false
            try { $profileRemoved = $profile.TryRemove() }
            catch { }
            if (-not $profileRemoved) { $evidence.secondary_cleanup_diagnostic_codes.Add('disposable_profile_removed') }
        }
        if ($evidence.secondary_cleanup_diagnostic_codes.Count -gt 0) {
            Write-Warning ('CLI lifecycle cleanup reported ' + ($evidence.secondary_cleanup_diagnostic_codes -join ', ') + '.')
            if (-not $failure) {
                $evidence.failed_check = $evidence.secondary_cleanup_diagnostic_codes[0]
                $failure = "CLI lifecycle cleanup failed at '$($evidence.failed_check)'."
            }
        }
        if ($progressFile) {
            try { $progressFile.Dispose() }
            catch { $evidenceIoFailed = $true }
        }
        if ($evidence.failed_check -ceq 'progress_write') { $evidenceIoFailed = $true }
        if ($record) {
            $evidence.passed = -not $failure -and -not $evidenceIoFailed
            try {
                $json = $evidence | ConvertTo-Json -Depth 12
                $record.Write([Text.Encoding]::UTF8.GetBytes($json + [Environment]::NewLine))
                $record.Flush($true)
            }
            catch { $evidenceIoFailed = $true }
            finally {
                try { $record.Dispose() }
                catch { $evidenceIoFailed = $true }
            }
            if (-not $evidenceIoFailed) {
                try { [IO.File]::Move($temporaryRecordPath, $recordPath) }
                catch { $evidenceIoFailed = $true }
            }
        }
        if ($evidenceIoFailed) {
            Write-Warning "Could not publish CLI lifecycle evidence. Use $baseName.progress.jsonl and the console. The temporary record is unpublished."
            if (-not $failure) { $failure = 'Could not publish CLI lifecycle evidence.' }
        }
    }
    if ($failure) { throw $failure }
    Write-Host "CLI lifecycle run $Run passed, $($evidence.calls.Count) steps. Evidence file $baseName.json."
}

Invoke-LicensedCliLifecycle $Run $PackageDirectory $endpoint $EvidenceDirectory $ScriptCommit
