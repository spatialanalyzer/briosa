[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "HarnessServer.ps1")

$sourceCases = @(
    @{ Json = '{"source":"RUNTIME_VERIFICATION"}'; Accepted = $true }
    @{ Json = '{"source":"OPERATOR_ATTESTATION"}'; Accepted = $false; WithPair = $true }
    @{ Json = '{"source":true}'; Accepted = $false }
    @{ Json = '{"source":["RUNTIME_VERIFICATION"]}'; Accepted = $false }
    @{ Json = '{"source":["OPERATOR_ATTESTATION"]}'; Accepted = $false }
    @{ Json = '{"source":1}'; Accepted = $false }
    @{ Json = '{"source":null}'; Accepted = $false }
    @{ Json = '{}'; Accepted = $false }
)
foreach ($allow in @($false, $true)) {
    foreach ($case in $sourceCases) {
        $report = ('{"connected_spatial_analyzer_identity":' + $case.Json + '}') | ConvertFrom-Json -AsHashtable
        $expected = $case.Accepted -or ($allow -and $case["WithPair"])
        $accepted = $true
        try {
            Assert-HarnessConnectedIdentity $report "fixture" -AllowAttestation:$allow
        }
        catch {
            if ($_.Exception.Message -cne "The fixture did not report an accepted connected SpatialAnalyzer identity source.") {
                throw
            }
            $accepted = $false
        }
        if ($accepted -ne $expected) {
            throw "The fixture report acceptance did not match its expected result."
        }
    }
}
Write-Host "Passed $($sourceCases.Count * 2) identity-source cases with omission and with a supplied pair."

$textCases = @(
    @{ Json = '"WorkerUnavailable"'; Accepted = $true }
    @{ Json = '"Worker\u0000Unavailable"'; Accepted = $false }
    @{ Json = '"Worker\u00adUnavailable"'; Accepted = $false }
    @{ Json = '"workerUnavailable"'; Accepted = $false }
    @{ Json = 'true'; Accepted = $false }
    @{ Json = '1'; Accepted = $false }
    @{ Json = '["WorkerUnavailable"]'; Accepted = $false }
    @{ Json = 'null'; Accepted = $false }
)
foreach ($case in $textCases) {
    $report = ('{"failure_kind":' + $case.Json + '}') | ConvertFrom-Json -AsHashtable
    if ((Test-HarnessReportText $report["failure_kind"] "WorkerUnavailable") -ne $case.Accepted -or
        (Test-HarnessReportTextIn $report["failure_kind"] @("Deadline", "WorkerUnavailable")) -ne $case.Accepted) {
        throw "The fixture text comparison did not match its expected result."
    }
}
Write-Host "Passed $($textCases.Count * 2) ordinal report-text comparisons."

$invalidGenerations = @('true', '"1"', '[1]', '1.5', 'null', '0', '-1', '2147483648')
foreach ($value in $invalidGenerations) {
    $report = ('{"sdk_generation":' + $value + '}') | ConvertFrom-Json -AsHashtable
    try {
        Get-HarnessGeneration $report "sdk_generation"
        throw "The fixture accepted an invalid SDK generation."
    }
    catch {
        if ($_.Exception.Message -cne "The lifecycle report did not contain a valid sdk_generation.") { throw }
    }
}
if ((Get-HarnessGeneration (@{ sdk_generation = 1L }) "sdk_generation") -ne 1) {
    throw "The fixture rejected a valid SDK generation."
}
Write-Host "Passed $($invalidGenerations.Count + 1) generation value cases."

$root = Join-Path ([IO.Path]::GetTempPath()) "briosa harness settings $([Guid]::NewGuid().ToString('N'))"
$serverRoot = Join-Path $root "fixture"
$executables = @{
    WorkerExecutable = Join-Path $root "fake worker.exe"
    SpatialAnalyzerExecutable = Join-Path $root "Spatial Analyzer64.exe"
}
$baseline = @'
{
  "bRiOsA": {
    "Security": {"Operations": {"Profile": "standard"}},
    "SpatialAnalyzer": {"Identity": {
      "ActivatedSdk": {"OperatorAttestation": {"Version": "2024.1.0508.5"}},
      "ConnectedSpatialAnalyzer:OperatorAttestation": {"Reference": "ambient"}
    }}
  },
  "BRIOSA:SpatialAnalyzer:Identity:ActivatedSdk:operatorAttestation:Reference": "ambient",
  "Briosa:SpatialAnalyzer:Identity:ConnectedSpatialAnalyzer:OperatorAttestation:Version": "2024.1.0508.5",
  "Unrelated": {"Version": "2024.1.0508.5", "Reference": "retained", "Timestamp": "2026-12-01T00:00:00Z"}
}
'@
$expectedSettings = @'
{
  "bRiOsA": {
    "Security": {"Operations": {"Profile": "standard"}},
    "SpatialAnalyzer": {"Identity": {
      "ActivatedSdk": {"OperatorAttestation": {}},
      "ConnectedSpatialAnalyzer:OperatorAttestation": {}
    }}
  },
  "Unrelated": {"Version": "2024.1.0508.5", "Reference": "retained", "Timestamp": "2026-12-01T00:00:00Z"}
}
'@
$identityPaths = foreach ($identity in @("ActivatedSdk", "ConnectedSpatialAnalyzer")) {
    foreach ($suffix in @("Version", "Reference")) {
        "bRiOsA:SpatialAnalyzer:Identity:${identity}:OperatorAttestation:$suffix"
    }
}
$aliases = foreach ($prefix in @("", "dOtNeT_", "aSpNeTcOrE_")) {
    foreach ($identityPath in $identityPaths) {
        "$prefix$identityPath"
        $prefix + $identityPath.Replace(":", "__")
        $prefix + $identityPath.Replace(":Identity:", "__Identity:")
    }
    foreach ($pathKey in @("bRiOsA:Worker:ExecutablePath", "bRiOsA:SpatialAnalyzer:ExecutablePath")) {
        "$prefix$pathKey"
        $prefix + $pathKey.Replace(":", "__")
        $prefix + $pathKey.Replace(":ExecutablePath", "__ExecutablePath")
    }
}
$ambient = @{}
foreach ($aliasName in $aliases) {
    $ambient[$aliasName] = "fixture-value"
}
$ambient["DOTNET_ENVIRONMENT"] = "Development"
$ambient["ASPNETCORE_CONTENTROOT"] = $serverRoot
$expectedChild = @{}
$script:launchCount = 0

function Start-Process {
    param($FilePath, $WorkingDirectory, $ArgumentList, $RedirectStandardOutput)

    ++$script:launchCount
    if ($ArgumentList -cnotcontains "--environment=Production" -or
        $ArgumentList -cnotcontains "--contentRoot=`"$privateSettings`"" -or
        $ArgumentList -cnotcontains "--Briosa:Worker:ExecutablePath=`"$($executables.WorkerExecutable)`"" -or
        $ArgumentList -cnotcontains "--Briosa:SpatialAnalyzer:ExecutablePath=`"$($executables.SpatialAnalyzerExecutable)`"") {
        throw "The child must receive the isolated settings and both explicit executable paths."
    }
    $staged = Get-Content -LiteralPath (Join-Path $privateSettings "appsettings.json") -Raw
    if (@(Get-ChildItem -LiteralPath $privateSettings -Force).Count -ne 1 -or
        [System.Text.Json.Nodes.JsonNode]::Parse($staged).ToJsonString() -cne
        [System.Text.Json.Nodes.JsonNode]::Parse($expectedSettings).ToJsonString()) {
        throw "The settings must preserve the profile and unrelated values while removing both base identity pairs."
    }
    $logDirectory = Split-Path -Parent $RedirectStandardOutput
    if (@(Get-ChildItem -LiteralPath $logDirectory -Recurse -Filter "appsettings.json").Count -gt 0) {
        throw "Staged settings entered the diagnostic tree."
    }
    foreach ($aliasName in $aliases) {
        if ([Environment]::GetEnvironmentVariable($aliasName) -cne $expectedChild[$aliasName]) {
            throw "The child received an unexpected identity setting."
        }
    }
    "isolated-launch"
}

$previous = @{}
try {
    New-Item -ItemType Directory -Path $serverRoot -Force | Out-Null
    $omittedRoot = Join-Path $root "omitted"
    New-Item -ItemType Directory -Path $omittedRoot | Out-Null
    Set-Content -LiteralPath (Join-Path $serverRoot "appsettings.json") -Value $baseline -NoNewline
    foreach ($environmentName in @("Development", "Production")) {
        Set-Content -LiteralPath (Join-Path $serverRoot "appsettings.$environmentName.json") -Value "{}"
    }
    foreach ($entry in $ambient.GetEnumerator()) {
        $previous[$entry.Key] = [Environment]::GetEnvironmentVariable($entry.Key)
        [Environment]::SetEnvironmentVariable($entry.Key, $entry.Value)
    }
    $launch = @{
        FilePath = Join-Path $serverRoot "unused"
        WorkingDirectory = $serverRoot
        ArgumentList = @("--test")
        RedirectStandardOutput = Join-Path $omittedRoot "server.stdout.log"
    }
    $privateSettings = "$omittedRoot-settings"
    if ((Start-HarnessServer $launch @{} @executables -SettingsRoot $privateSettings) -cne "isolated-launch") {
        throw "The isolated launch was not called."
    }
    $suppliedRoot = Join-Path $root "supplied"
    New-Item -ItemType Directory -Path $suppliedRoot | Out-Null
    $launch.ArgumentList = @("--test")
    $launch.RedirectStandardOutput = Join-Path $suppliedRoot "server.stdout.log"
    $expectedChild = @{
        Briosa__SpatialAnalyzer__Identity__ActivatedSdk__OperatorAttestation__Version = "2026.1.0529.7"
        Briosa__SpatialAnalyzer__Identity__ActivatedSdk__OperatorAttestation__Reference = "fixture record"
    }
    $privateSettings = "$suppliedRoot-settings"
    if ((Start-HarnessServer $launch $expectedChild @executables -SettingsRoot $privateSettings) -cne "isolated-launch") {
        throw "The launch with an activated SDK attestation was not called."
    }
    $bothRoot = Join-Path $root "both"
    New-Item -ItemType Directory -Path $bothRoot | Out-Null
    $launch.ArgumentList = @("--test")
    $launch.RedirectStandardOutput = Join-Path $bothRoot "server.stdout.log"
    $expectedChild["Briosa__SpatialAnalyzer__Identity__ConnectedSpatialAnalyzer__OperatorAttestation__Version"] = "2026.1.0529.7"
    $expectedChild["Briosa__SpatialAnalyzer__Identity__ConnectedSpatialAnalyzer__OperatorAttestation__Reference"] = "connected fixture"
    $privateSettings = "$bothRoot-settings"
    if ((Start-HarnessServer $launch $expectedChild @executables -SettingsRoot $privateSettings) -cne "isolated-launch") {
        throw "The launch with both explicit pairs was not called."
    }
    try {
        Start-HarnessServer $launch $expectedChild @executables -SettingsRoot (Join-Path $bothRoot "server-settings")
        throw "The launch accepted a staged content root inside its diagnostics."
    }
    catch {
        if ($_.Exception.Message -cne "The staged harness settings must be outside the server log directory.") { throw }
    }
    $invalidRoot = Join-Path $root "invalid"
    New-Item -ItemType Directory -Path $invalidRoot | Out-Null
    $launch.ArgumentList = @("--test")
    $launch.RedirectStandardOutput = Join-Path $invalidRoot "server.stdout.log"
    Set-Content -LiteralPath (Join-Path $serverRoot "appsettings.json") -Value "{ invalid }"
    try {
        Start-HarnessServer $launch @{} @executables -SettingsRoot "$invalidRoot-settings"
        throw "The launch accepted malformed settings."
    }
    catch {
        if ($_.Exception.Message -cne "Could not stage the harness server settings.") { throw }
    }
    if ($script:launchCount -ne 3) {
        throw "Malformed settings reached the launch."
    }
    foreach ($entry in $ambient.GetEnumerator()) {
        if ([Environment]::GetEnvironmentVariable($entry.Key) -cne $entry.Value) {
            throw "The harness did not restore the parent environment."
        }
    }
    Write-Host "Passed the isolated launch with $($aliases.Count) seeded identity and executable-path aliases and two ambient settings files."
    Write-Host "Passed the isolated launch with a multi-word activated SDK reference."
    Write-Host "Passed the isolated launch with both explicitly supplied pairs."
    Write-Host "Passed rejection of malformed settings before startup."
    Write-Host "Passed isolation of staged settings from retained diagnostics."
}
finally {
    foreach ($entry in $previous.GetEnumerator()) {
        if ($null -eq $entry.Value) {
            Remove-Item -LiteralPath "Env:$($entry.Key)" -ErrorAction SilentlyContinue
        } else {
            [Environment]::SetEnvironmentVariable($entry.Key, $entry.Value)
        }
    }
    if (Test-Path -LiteralPath $root) {
        $resolvedRoot = [IO.Path]::GetFullPath($root)
        if ($resolvedRoot -eq $root -and [IO.Path]::GetDirectoryName($resolvedRoot) -eq [IO.Path]::GetTempPath().TrimEnd('\')) {
            Remove-Item -LiteralPath $resolvedRoot -Recurse -Force
        }
    }
}
