[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$PackagePath,

    [string]$SmokeClientPath,

    [string]$LifecycleClientPath,

    [Parameter(Mandatory)]
    [switch]$ConfirmLicensedSpatialAnalyzerTest,

    [Parameter(Mandatory)]
    [ValidateNotNullOrEmpty()]
    [string]$ActivatedSdkAttestedVersion,

    [Parameter(Mandatory)]
    [ValidateNotNullOrEmpty()]
    [string]$ActivatedSdkAttestationReference,

    [ValidateNotNullOrEmpty()]
    [string]$ConnectedSpatialAnalyzerAttestedVersion,

    [ValidateNotNullOrEmpty()]
    [string]$ConnectedSpatialAnalyzerAttestationReference,

    [ValidateRange(1024, 65535)]
    [int]$Port = 50051,

    [string]$Configuration = "Release",

    [switch]$NoBuild
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "HarnessServer.ps1")

if (-not $ConfirmLicensedSpatialAnalyzerTest) {
    throw "Pass -ConfirmLicensedSpatialAnalyzerTest to acknowledge the licensed-machine prerequisites."
}

$hasConnectedSaAttestation = $PSBoundParameters.ContainsKey("ConnectedSpatialAnalyzerAttestedVersion")
if ($hasConnectedSaAttestation -ne $PSBoundParameters.ContainsKey("ConnectedSpatialAnalyzerAttestationReference")) {
    throw "Supply both -ConnectedSpatialAnalyzerAttestedVersion and -ConnectedSpatialAnalyzerAttestationReference, or omit both."
}

$versions = @($ActivatedSdkAttestedVersion)
$references = @($ActivatedSdkAttestationReference)
if ($hasConnectedSaAttestation) {
    $versions += $ConnectedSpatialAnalyzerAttestedVersion
    $references += $ConnectedSpatialAnalyzerAttestationReference
}
foreach ($version in $versions) {
    if ([string]::IsNullOrWhiteSpace($version) -or
        $version.Length -gt 128 -or
        $version.Contains("`r") -or
        $version.Contains("`n")) {
        throw "Identity attestation versions must be non-empty, single-line values of at most 128 characters."
    }
}

foreach ($reference in $references) {
    if ([string]::IsNullOrWhiteSpace($reference) -or
        $reference.Length -gt 256 -or
        $reference.Contains("`r") -or
        $reference.Contains("`n")) {
        throw "Identity attestation references must be non-empty, single-line values of at most 256 characters."
    }
}

if (-not $IsWindows -or -not [Environment]::Is64BitProcess) {
    throw "The licensed SpatialAnalyzer smoke test requires 64-bit Windows."
}

$repositoryRoot = Split-Path -Parent $PSScriptRoot
$resolvedPackage = [IO.Path]::GetFullPath($PackagePath, $repositoryRoot)
$smokeClientProject = Join-Path $repositoryRoot "tools\Briosa.SmokeClient\Briosa.SmokeClient.csproj"
$lifecycleClientProject = Join-Path $repositoryRoot "tools\Briosa.LifecycleClient\Briosa.LifecycleClient.csproj"
$smokeClientDll = Join-Path $repositoryRoot "tools\Briosa.SmokeClient\bin\$Configuration\net10.0\Briosa.SmokeClient.dll"
$lifecycleClientDll = Join-Path $repositoryRoot "tools\Briosa.LifecycleClient\bin\$Configuration\net10.0\Briosa.LifecycleClient.dll"
$resolvedSmokeClient = if ([string]::IsNullOrWhiteSpace($SmokeClientPath)) {
    $smokeClientDll
}
else {
    [IO.Path]::GetFullPath($SmokeClientPath, $repositoryRoot)
}
$usesPrebuiltSmokeClient = -not [string]::IsNullOrWhiteSpace($SmokeClientPath)
$resolvedLifecycleClient = if ([string]::IsNullOrWhiteSpace($LifecycleClientPath)) {
    $lifecycleClientDll
}
else {
    [IO.Path]::GetFullPath($LifecycleClientPath, $repositoryRoot)
}
$usesPrebuiltLifecycleClient = -not [string]::IsNullOrWhiteSpace($LifecycleClientPath)
$temporaryBase = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$temporaryRoot = Join-Path $temporaryBase "briosa-licensed-smoke-$([Guid]::NewGuid().ToString('N'))"
$settingsRoot = "$temporaryRoot-settings"
$extractRoot = Join-Path $temporaryRoot "package"
$standardOutput = Join-Path $temporaryRoot "server.stdout.log"
$standardError = Join-Path $temporaryRoot "server.stderr.log"
$serverProcess = $null
$beforeWorkers = @(
    Get-Process -Name "Briosa.Worker" -ErrorAction SilentlyContinue |
        Select-Object -ExpandProperty Id)
$beforeSdkProcesses = @(
    Get-Process -Name "SpatialAnalyzerSDK" -ErrorAction SilentlyContinue |
        Select-Object -ExpandProperty Id)

function Wait-ForListener {
    param(
        [Parameter(Mandatory)][Diagnostics.Process]$Process,
        [Parameter(Mandatory)][int]$ListenerPort
    )

    $deadline = [DateTimeOffset]::UtcNow.AddSeconds(30)
    while ([DateTimeOffset]::UtcNow -lt $deadline) {
        if ($Process.HasExited) {
            return $false
        }

        $client = [Net.Sockets.TcpClient]::new()
        try {
            $task = $client.ConnectAsync(
                [Net.IPAddress]::Loopback,
                $ListenerPort)
            if ($task.Wait(250) -and $client.Connected) {
                return $true
            }
        }
        catch {
        }
        finally {
            $client.Dispose()
        }

        Start-Sleep -Milliseconds 100
    }

    return $false
}

function Invoke-HarnessClient {
    param(
        [Parameter(Mandatory)][string]$ClientPath,
        [Parameter(Mandatory)][string[]]$ClientArguments
    )

    if ([IO.Path]::GetExtension($ClientPath) -eq ".dll") {
        & dotnet $ClientPath @ClientArguments 2>&1 | ForEach-Object { [string]$_ }
    } else {
        & $ClientPath @ClientArguments 2>&1 | ForEach-Object { [string]$_ }
    }
}

if (-not (Test-Path -LiteralPath $resolvedPackage -PathType Leaf)) {
    throw "The package archive does not exist."
}

$saProcesses = @(
    Get-CimInstance Win32_Process |
        Where-Object {
            $_.Name -eq "Spatial Analyzer64.exe" -and
            $_.ExecutablePath -like
                "*\SpatialAnalyzer 2026.1.0529.7\x64\Spatial Analyzer64.exe"
        })
if ($saProcesses.Count -ne 1) {
    throw "Exactly one SpatialAnalyzer 2026.1.0529.7 x64 process must already be running."
}

if ($beforeWorkers.Count -ne 0 -or $beforeSdkProcesses.Count -ne 0) {
    throw "Close existing Briosa workers and standalone SpatialAnalyzer SDK clients before this test."
}

$listenerArguments = @{
    LocalPort = $Port
    State = "Listen"
    ErrorAction = "SilentlyContinue"
}
$existingListener = Get-NetTCPConnection @listenerArguments
if ($null -ne $existingListener) {
    throw "The requested loopback port is already in use."
}

[IO.Directory]::CreateDirectory($temporaryRoot) | Out-Null
try {
    if (-not $NoBuild -and -not $usesPrebuiltSmokeClient) {
        & dotnet restore $smokeClientProject --locked-mode
        if ($LASTEXITCODE -ne 0) {
            throw "The standard gRPC smoke client restore failed."
        }

        & dotnet build $smokeClientProject -c $Configuration --no-restore
        if ($LASTEXITCODE -ne 0) {
            throw "The standard gRPC smoke client build failed."
        }
    }

    if (-not $NoBuild -and -not $usesPrebuiltLifecycleClient) {
        & dotnet restore $lifecycleClientProject --locked-mode
        if ($LASTEXITCODE -ne 0) {
            throw "The lifecycle gRPC client restore failed."
        }

        & dotnet build $lifecycleClientProject -c $Configuration --no-restore
        if ($LASTEXITCODE -ne 0) {
            throw "The lifecycle gRPC client build failed."
        }
    }

    if (-not (Test-Path -LiteralPath $resolvedSmokeClient -PathType Leaf)) {
        throw "The standard gRPC smoke client must be built before the licensed test."
    }
    if (-not (Test-Path -LiteralPath $resolvedLifecycleClient -PathType Leaf)) {
        throw "The lifecycle gRPC client must be built before the licensed test."
    }

    Expand-Archive -LiteralPath $resolvedPackage -DestinationPath $extractRoot
    $packageDirectories = @(Get-ChildItem -LiteralPath $extractRoot -Directory)
    if ($packageDirectories.Count -ne 1) {
        throw "The package archive must contain exactly one top-level directory."
    }

    $packageRoot = $packageDirectories[0].FullName
    $serverExecutable = Join-Path $packageRoot "Briosa.Server.exe"
    $diagnosticsOutput = @(& $serverExecutable diagnostics)
    if ($LASTEXITCODE -ne 0) {
        throw "Packaged offline diagnostics failed."
    }

    $diagnostics = ($diagnosticsOutput -join [Environment]::NewLine) |
        ConvertFrom-Json -AsHashtable -NoEnumerate
    if ($diagnostics -isnot [System.Collections.IDictionary] -or
        -not [object]::Equals($diagnostics["ready_to_launch"], $true) -or
        -not (Test-HarnessReportText $diagnostics["spatial_analyzer_target"] "2026.1.0529.7")) {
        throw "The package diagnostics do not match the licensed test target."
    }

    $processArguments = @{
        FilePath = $serverExecutable
        ArgumentList = @(
            "--Briosa:Endpoint:Port=$Port"
            "--Briosa:Desktop:Mode=Disabled"
        )
        WorkingDirectory = $packageRoot
        WindowStyle = "Hidden"
        RedirectStandardOutput = $standardOutput
        RedirectStandardError = $standardError
        PassThru = $true
    }
    $identityEnvironment = @{
        Briosa__SpatialAnalyzer__Identity__ActivatedSdk__OperatorAttestation__Version = $ActivatedSdkAttestedVersion
        Briosa__SpatialAnalyzer__Identity__ActivatedSdk__OperatorAttestation__Reference = $ActivatedSdkAttestationReference
        Briosa__SpatialAnalyzer__Identity__ConnectedSpatialAnalyzer__OperatorAttestation__Version = $(if ($hasConnectedSaAttestation) { $ConnectedSpatialAnalyzerAttestedVersion })
        Briosa__SpatialAnalyzer__Identity__ConnectedSpatialAnalyzer__OperatorAttestation__Reference = $(if ($hasConnectedSaAttestation) { $ConnectedSpatialAnalyzerAttestationReference })
    }
    $serverProcess = Start-HarnessServer $processArguments $identityEnvironment (Join-Path $packageRoot "Briosa.Worker.exe") $saProcesses[0].ExecutablePath $settingsRoot
    if (-not (Wait-ForListener -Process $serverProcess -ListenerPort $Port)) {
        throw "The packaged Briosa server did not open its loopback endpoint."
    }

    Assert-HarnessExecutableArguments $serverProcess.Id (Join-Path $packageRoot "Briosa.Worker.exe") $saProcesses[0].ExecutablePath
    $lifecycleArguments = @(
        "--address", "http://127.0.0.1:$Port",
        "--scenario", "external-connect",
        "--cleanup-failed-handoff",
        "--timeout-seconds", "90")
    if (-not $hasConnectedSaAttestation) {
        $lifecycleArguments += "--require-no-connected-sa-attestation"
    }
    $lifecycleOutput = @(Invoke-HarnessClient $resolvedLifecycleClient $lifecycleArguments)
    $lifecycleExitCode = $LASTEXITCODE
    $lifecycleReport = ConvertFrom-HarnessReport $lifecycleOutput
    $sdkGeneration = $null
    $smokeCompleted = $false
    try {
        if ($lifecycleExitCode -ne 0) {
            $summary = Format-HarnessClientFailure $lifecycleReport "licensed-lifecycle-client-failure-unclassified" -Client Lifecycle
            throw "The public lifecycle RPCs did not establish SpatialAnalyzer readiness ($summary)."
        }
        if ($null -eq $lifecycleReport -or
            -not [object]::Equals($lifecycleReport["success"], $true) -or
            -not (Test-HarnessReportText $lifecycleReport["scenario"] "external-connect") -or
            -not (Test-HarnessReportText $lifecycleReport["outcome"] "external-connected") -or
            -not (Test-HarnessReportText $lifecycleReport["application_ownership"] "EXTERNAL")) {
            throw "The public lifecycle client did not report a ready SDK generation."
        }
        $sdkGeneration = Get-HarnessGeneration $lifecycleReport "sdk_generation"
        if (-not [object]::Equals($lifecycleReport["ready_for_mp"], $true)) {
            throw "The public lifecycle client did not report a ready SDK generation."
        }
        Assert-HarnessConnectedIdentity -Report $lifecycleReport -ClientName "lifecycle client" -AllowAttestation:$hasConnectedSaAttestation

        $clientArguments = @(
            "--address", "http://127.0.0.1:$Port",
            "--scenario", "ready",
            "--timeout-seconds", "30")
        $clientOutput = @(Invoke-HarnessClient $resolvedSmokeClient $clientArguments)
        $smokeExitCode = $LASTEXITCODE
        $report = ConvertFrom-HarnessReport $clientOutput
        if ($smokeExitCode -ne 0) {
            $summary = Format-HarnessClientFailure $report "licensed-client-failure-unclassified" -Client Smoke
            throw "The gRPC client did not complete the licensed smoke test ($summary)."
        }

        if ($report -isnot [System.Collections.IDictionary] -or
            -not [object]::Equals($report["success"], $true) -or
            -not [object]::Equals($report["ready_for_mp"], $true) -or
            -not [object]::Equals($report["operation_succeeded"], $true)) {
            throw "The gRPC client reported an unsuccessful licensed smoke test."
        }
        Assert-HarnessConnectedIdentity -Report $report -ClientName "smoke client" -AllowAttestation:$hasConnectedSaAttestation
        $smokeCompleted = $true
    }
    finally {
        if ($null -ne $sdkGeneration) {
            $stopFailure = "licensed-lifecycle-client-failure-unclassified"
            try {
                $stopArguments = @(
                    "--address", "http://127.0.0.1:$Port",
                    "--scenario", "stop-sdk",
                    "--timeout-seconds", "90",
                    "--expected-sdk-generation", $sdkGeneration.ToString([Globalization.CultureInfo]::InvariantCulture))
                $stopOutput = @(Invoke-HarnessClient $resolvedLifecycleClient $stopArguments)
                if ($LASTEXITCODE -ne 0) {
                    $stopReport = ConvertFrom-HarnessReport $stopOutput
                    if ($null -ne $stopReport -and
                        [object]::Equals($stopReport["success"], $false) -and
                        (Test-HarnessReportText $stopReport["scenario"] "stop-sdk") -and
                        (Test-HarnessReportText $stopReport["diagnostic_code"] "sdk-generation-not-active") -and
                        [object]::Equals($stopReport["sdk_stop_confirmed_after_failure"], $true)) {
                        # Report successful wrapper cleanup to the calling shell.
                        $global:LASTEXITCODE = 0
                        Write-Host "The SDK was already stopped at the start of cleanup."
                    } else {
                        $stopFailure = Format-HarnessClientFailure $stopReport $stopFailure -Client Lifecycle
                        throw "The public lifecycle Stop request failed after the smoke test ($stopFailure)."
                    }
                }
            }
            catch {
                if ($smokeCompleted) { throw }
                Write-Warning "The SDK stop also failed after the licensed smoke test failed ($stopFailure)." -WarningAction Continue
            }
        }
    }

    $errorText = [string](
        Get-Content -LiteralPath $standardError -Raw -ErrorAction SilentlyContinue)
    if (-not [string]::IsNullOrWhiteSpace($errorText)) {
        throw "The packaged server wrote to standard error during the licensed test."
    }

    Write-Host "Licensed SpatialAnalyzer read-only operation smoke tests passed."
    Write-Host "Returned SpatialAnalyzer values were intentionally not logged."
}
finally {
    $cleanupFailures = [Collections.Generic.List[string]]::new()
    try {
        Invoke-HarnessCleanupStep { Stop-HarnessProcess $serverProcess } "The harness server could not be stopped." $cleanupFailures
    }
    finally {
        Invoke-HarnessCleanupStep { Remove-HarnessServerSettings $settingsRoot } "The private harness settings could not be removed." $cleanupFailures
    }

    Invoke-HarnessCleanupStep {
        Start-Sleep -Seconds 2
    } "Waiting for process shutdown failed." $cleanupFailures
    Invoke-HarnessCleanupStep {
        $newWorkers = @(
            Get-Process -Name "Briosa.Worker" -ErrorAction SilentlyContinue |
                Where-Object { $_.Id -notin $beforeWorkers })
        foreach ($worker in $newWorkers) {
            Invoke-HarnessCleanupStep { Stop-HarnessProcess $worker } "A Briosa worker could not be stopped." $cleanupFailures
        }
    } "Checking for remaining Briosa workers failed." $cleanupFailures

    Invoke-HarnessCleanupStep {
        $residualSdkProcesses = @(
            Get-Process -Name "SpatialAnalyzerSDK" -ErrorAction SilentlyContinue |
                Where-Object { $_.Id -notin $beforeSdkProcesses })
        if ($residualSdkProcesses.Count -ne 0) {
            Write-Warning "A SpatialAnalyzerSDK process created during the test remains." -WarningAction Continue
        }
    } "Checking for remaining SpatialAnalyzer processes failed." $cleanupFailures

    Invoke-HarnessCleanupStep {
        $resolvedTemporaryRoot = [IO.Path]::GetFullPath($temporaryRoot)
        if ($resolvedTemporaryRoot.StartsWith(
                $temporaryBase,
                [StringComparison]::OrdinalIgnoreCase) -and
            (Test-Path -LiteralPath $resolvedTemporaryRoot)) {
            Remove-Item -LiteralPath $resolvedTemporaryRoot -Recurse -Force
        }
    } "Cleaning up the harness log directory failed." $cleanupFailures

    foreach ($message in $cleanupFailures) {
        Write-Warning $message -WarningAction Continue
    }
}
if ($cleanupFailures.Count -ne 0) {
    throw "Licensed harness cleanup failed."
}
