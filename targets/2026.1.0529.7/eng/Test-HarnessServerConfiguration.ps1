[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "HarnessServer.ps1")

$root = Join-Path ([IO.Path]::GetTempPath()) "briosa harness settings $([Guid]::NewGuid().ToString('N'))"
$serverRoot = Join-Path $root "fixture"
$baseline = '{"Briosa":{"Security":{"Operations":{"Profile":"standard"}}}}'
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
}
$ambient = @{}
foreach ($aliasName in $aliases) {
    $ambient[$aliasName] = "fixture-value"
}
$ambient["DOTNET_ENVIRONMENT"] = "Development"
$ambient["ASPNETCORE_CONTENTROOT"] = $serverRoot
$expectedChild = @{}

function Start-Process {
    param($FilePath, $WorkingDirectory, $ArgumentList, $RedirectStandardOutput)

    $settingsRoot = Join-Path (Split-Path -Parent $RedirectStandardOutput) "server-settings"
    if ($ArgumentList -cnotcontains "--environment=Production" -or
        $ArgumentList -cnotcontains "--contentRoot=`"$settingsRoot`"") {
        throw "The child must use the isolated content root and the Production environment."
    }
    if (@(Get-ChildItem -LiteralPath $settingsRoot -Force).Count -ne 1 -or
        (Get-Content -LiteralPath (Join-Path $settingsRoot "appsettings.json") -Raw) -cne $baseline) {
        throw "The child content root must contain only the base settings."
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
        RedirectStandardOutput = Join-Path $root "server.stdout.log"
    }
    if ((Start-HarnessServer $launch @{}) -cne "isolated-launch") {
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
    if ((Start-HarnessServer $launch $expectedChild) -cne "isolated-launch") {
        throw "The launch with an activated SDK attestation was not called."
    }
    foreach ($entry in $ambient.GetEnumerator()) {
        if ([Environment]::GetEnvironmentVariable($entry.Key) -cne $entry.Value) {
            throw "The harness did not restore the parent environment."
        }
    }
    Write-Host "Passed the isolated launch with $($aliases.Count) seeded identity aliases and two ambient settings files."
    Write-Host "Passed the isolated launch with a multi-word activated SDK reference."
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
