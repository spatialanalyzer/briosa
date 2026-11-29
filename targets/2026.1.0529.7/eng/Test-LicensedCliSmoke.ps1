[CmdletBinding()]
param(
    [string]$PackageDirectory,
    [uri]$ServerAddress,
    [string]$EvidenceDirectory,
    [string]$ScriptCommit,
    [switch]$ConfirmLicensedSpatialAnalyzerTest
)

if (-not $ConfirmLicensedSpatialAnalyzerTest) {
    throw 'Not started. Pass -ConfirmLicensedSpatialAnalyzerTest only after the maintainer authorizes this exact run.'
}

$ErrorActionPreference = 'Stop'
if (-not $IsWindows -or -not [Environment]::Is64BitProcess) {
    throw 'Not started. The licensed CLI smoke check requires 64-bit Windows PowerShell 7.'
}
if (-not $PackageDirectory -or -not $ServerAddress -or -not $EvidenceDirectory -or $ScriptCommit -cnotmatch '\A[0-9a-f]{40}\z') {
    throw 'Not started. Provide -PackageDirectory, -ServerAddress, -EvidenceDirectory and the reviewed SHA in -ScriptCommit.'
}

# Compare the working file bytes as Git sees them, including checkout line-ending
# normalization. This also detects edits to files marked assume-unchanged.
$git = Get-Command git -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $git) { throw 'Not started. Git is required to verify the reviewed checkout.' }
$reviewed = @(& $git.Source -C $PSScriptRoot rev-parse HEAD HEAD:./Test-LicensedCliSmoke.ps1 HEAD:./Invoke-CliSmoke.ps1 2>$null)
if ($LASTEXITCODE -ne 0 -or $reviewed.Count -ne 3 -or
    -not [string]::Equals($reviewed[0], $ScriptCommit, [StringComparison]::Ordinal)) {
    throw 'Not started. Checkout HEAD must equal the reviewed -ScriptCommit and contain both smoke scripts.'
}
$working = @(& $git.Source -C $PSScriptRoot hash-object -- Test-LicensedCliSmoke.ps1 Invoke-CliSmoke.ps1 2>$null)
if ($LASTEXITCODE -ne 0 -or $working.Count -ne 2 -or
    -not [string]::Equals($working[0], $reviewed[1], [StringComparison]::Ordinal) -or
    -not [string]::Equals($working[1], $reviewed[2], [StringComparison]::Ordinal)) {
    throw 'Not started. Both smoke scripts must match the reviewed commit.'
}

. (Join-Path $PSScriptRoot 'Invoke-CliSmoke.ps1')
Invoke-CliSmokeWithProfile -Mode licensed -PackageDirectory $PackageDirectory -ServerAddress $ServerAddress `
    -EvidenceDirectory $EvidenceDirectory -ScriptCommit $ScriptCommit
