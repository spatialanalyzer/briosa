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
if (-not $PackageDirectory -or -not $ServerAddress -or -not $EvidenceDirectory -or $ScriptCommit -cnotmatch '^[0-9a-f]{40}$') {
    throw 'Not started. Provide -PackageDirectory, -ServerAddress, -EvidenceDirectory and the reviewed SHA in -ScriptCommit.'
}

# The caller starts this PowerShell process with the disposable profile already in
# its environment. Check the same known folder the CLI uses before starting children.
$localAppData = [Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)
$profile = Get-Item -LiteralPath $env:USERPROFILE -ErrorAction SilentlyContinue
if (-not $profile -or -not $profile.PSIsContainer -or
    $profile.Name -cnotmatch '^briosa-cli-smoke-[a-zA-Z0-9]+(?:\.[a-zA-Z0-9]+)?$' -or
    $profile.Parent.FullName -ne [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\') -or
    $localAppData -ne (Join-Path $profile.FullName 'AppData\Local') -or $env:LOCALAPPDATA -ne $localAppData) {
    throw 'Not started. Start PowerShell with the fresh smoke profile described in eng/README.md.'
}

. (Join-Path $PSScriptRoot 'Invoke-CliSmoke.ps1')
Invoke-CliSmoke -Mode licensed -PackageDirectory $PackageDirectory -ServerAddress $ServerAddress `
    -EvidenceDirectory $EvidenceDirectory -ScriptCommit $ScriptCommit -VerifiedLocalAppData $localAppData
