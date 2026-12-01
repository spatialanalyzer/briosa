[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateSet("OwnedApplication", "ExternalApplication", "SdkLossRecovery")]
    [string]$Scenario,

    [Parameter(Mandatory)]
    [switch]$ConfirmLicensedSpatialAnalyzerTest,

    [Parameter(Mandatory)]
    [ValidateNotNullOrEmpty()]
    [string]$SpatialAnalyzerExecutablePath,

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

    [string]$ServerPath,

    [string]$LifecycleClientPath,

    [ValidateRange(1024, 65535)]
    [int]$Port = 50051,

    [string]$Configuration = "Debug",

    [switch]$NoBuild
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "HarnessServer.ps1")

if (-not $ConfirmLicensedSpatialAnalyzerTest) {
    throw "Pass -ConfirmLicensedSpatialAnalyzerTest to acknowledge that this test controls a licensed local SpatialAnalyzer installation."
}

$hasConnectedSaAttestation = $PSBoundParameters.ContainsKey("ConnectedSpatialAnalyzerAttestedVersion")
if ($hasConnectedSaAttestation -ne $PSBoundParameters.ContainsKey("ConnectedSpatialAnalyzerAttestationReference")) {
    throw "Supply both -ConnectedSpatialAnalyzerAttestedVersion and -ConnectedSpatialAnalyzerAttestationReference, or omit both."
}

if (-not $IsWindows -or -not [Environment]::Is64BitProcess) {
    throw "The licensed lifecycle test requires a 64-bit Windows process."
}

$targetVersion = "2026.1.0529.7"
$repositoryRoot = Split-Path -Parent $PSScriptRoot
$serverProject = Join-Path $repositoryRoot "src\Briosa.Server\Briosa.Server.csproj"
$workerProject = Join-Path $repositoryRoot "src\Briosa.Worker\Briosa.Worker.csproj"
$clientProject = Join-Path $repositoryRoot "tools\Briosa.LifecycleClient\Briosa.LifecycleClient.csproj"
$defaultServer = Join-Path $repositoryRoot "src\Briosa.Server\bin\$Configuration\net10.0-windows\Briosa.Server.exe"
$workerExecutable = Join-Path $repositoryRoot "src\Briosa.Worker\bin\$Configuration\net10.0-windows\Briosa.Worker.exe"
$defaultClient = Join-Path $repositoryRoot "tools\Briosa.LifecycleClient\bin\$Configuration\net10.0\Briosa.LifecycleClient.dll"
$resolvedServer = if ([string]::IsNullOrWhiteSpace($ServerPath)) {
    $defaultServer
}
else {
    [IO.Path]::GetFullPath($ServerPath, $repositoryRoot)
}
$resolvedClient = if ([string]::IsNullOrWhiteSpace($LifecycleClientPath)) {
    $defaultClient
}
else {
    [IO.Path]::GetFullPath($LifecycleClientPath, $repositoryRoot)
}
$resolvedSaExecutable = [IO.Path]::GetFullPath($SpatialAnalyzerExecutablePath)
$temporaryBase = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$temporaryRoot = Join-Path $temporaryBase "briosa-lifecycle-$([Guid]::NewGuid().ToString('N'))"
$settingsRoot = "$temporaryRoot-settings"
$serverOutput = Join-Path $temporaryRoot "server.stdout.log"
$serverError = Join-Path $temporaryRoot "server.stderr.log"
$serverProcess = $null
$scenarioCompleted = $false

function Assert-SafeText {
    param(
        [Parameter(Mandatory)][string]$Value,
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][int]$MaximumLength
    )

    if ([string]::IsNullOrWhiteSpace($Value) -or
        $Value.Length -gt $MaximumLength -or
        $Value.Contains("`r") -or
        $Value.Contains("`n")) {
        throw "$Name must be a non-empty, single-line value of at most $MaximumLength characters."
    }
}

function Get-ProcessIds {
    param([Parameter(Mandatory)][string]$Name)

    return @(
        Get-Process -Name $Name -ErrorAction SilentlyContinue |
            Select-Object -ExpandProperty Id |
            Sort-Object)
}

function Get-EligibleSpatialAnalyzerProcesses {
    return @(
        Get-CimInstance Win32_Process |
            Where-Object {
                $_.Name -eq "Spatial Analyzer64.exe" -and
                -not [string]::IsNullOrWhiteSpace($_.ExecutablePath) -and
                [string]::Equals(
                    [IO.Path]::GetFullPath($_.ExecutablePath),
                    $resolvedSaExecutable,
                    [StringComparison]::OrdinalIgnoreCase)
            })
}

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
            $connect = $client.ConnectAsync([Net.IPAddress]::Loopback, $ListenerPort)
            if ($connect.Wait(250) -and $client.Connected) {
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

function Invoke-LifecycleClient {
    param(
        [Parameter(Mandatory)][string]$ClientScenario,
        [int]$ExpectedSdkGeneration,
        [int]$ExpectedApplicationGeneration,
        [hashtable]$PreparationHandoff
    )

    $arguments = @(
        "--address", "http://127.0.0.1:$Port",
        "--scenario", $ClientScenario,
        "--timeout-seconds", "180")
    if (-not $hasConnectedSaAttestation) {
        $arguments += "--require-no-connected-sa-attestation"
    }
    if ($PSBoundParameters.ContainsKey("ExpectedSdkGeneration")) {
        $arguments += @("--expected-sdk-generation", $ExpectedSdkGeneration.ToString([Globalization.CultureInfo]::InvariantCulture))
    }
    if ($PSBoundParameters.ContainsKey("ExpectedApplicationGeneration")) {
        $arguments += @("--expected-application-generation", $ExpectedApplicationGeneration.ToString([Globalization.CultureInfo]::InvariantCulture))
    }
    $output = @(if ([IO.Path]::GetExtension($resolvedClient) -eq ".dll") {
        & dotnet $resolvedClient @arguments 2>&1 | ForEach-Object { [string]$_ }
    } else {
        & $resolvedClient @arguments 2>&1 | ForEach-Object { [string]$_ }
    })
    $clientExitCode = $LASTEXITCODE
    $report = ConvertFrom-HarnessReport $output
    if ($null -ne $PreparationHandoff) {
        $PreparationHandoff.Sdk = Get-HarnessGeneration $report "sdk_generation" -Optional
        $PreparationHandoff.Application = Get-HarnessGeneration $report "application_generation" -Optional
    }
    if ($clientExitCode -ne 0) {
        $summary = Format-HarnessClientFailure $report "licensed-lifecycle-client-failure-unclassified"
        $failure = [InvalidOperationException]::new("The lifecycle client failed during '$ClientScenario' ($summary).")
        $failure.Data["LifecycleFailureSummary"] = $summary
        throw $failure
    }

    if ($report -isnot [System.Collections.IDictionary] -or -not [object]::Equals($report["success"], $true)) {
        throw "The lifecycle client returned an unsuccessful report."
    }
    if ($ClientScenario -in @("owned", "external", "sdk-loss-prepare", "sdk-loss-recover")) {
        Assert-HarnessConnectedIdentity -Report $report -ClientName "lifecycle client" -AllowAttestation:$hasConnectedSaAttestation
    }

    return $report
}

Assert-SafeText -Value $ActivatedSdkAttestedVersion -Name "Identity attestation version" -MaximumLength 128
Assert-SafeText -Value $ActivatedSdkAttestationReference -Name "Identity attestation reference" -MaximumLength 256
if ($hasConnectedSaAttestation) {
    Assert-SafeText -Value $ConnectedSpatialAnalyzerAttestedVersion -Name "Identity attestation version" -MaximumLength 128
    Assert-SafeText -Value $ConnectedSpatialAnalyzerAttestationReference -Name "Identity attestation reference" -MaximumLength 256
}

if (-not (Test-Path -LiteralPath $resolvedSaExecutable -PathType Leaf) -or
    -not [string]::Equals(
        [IO.Path]::GetFileName($resolvedSaExecutable),
        "Spatial Analyzer64.exe",
        [StringComparison]::OrdinalIgnoreCase)) {
    throw "SpatialAnalyzerExecutablePath must identify the exact-target Spatial Analyzer64.exe."
}

$beforeWorkers = @(Get-ProcessIds -Name "Briosa.Worker")
$beforeSdk = @(Get-ProcessIds -Name "SpatialAnalyzerSDK")
$beforeApplicationIds = @(Get-EligibleSpatialAnalyzerProcesses | ForEach-Object { [int]$_.ProcessId })
if ($beforeWorkers.Count -ne 0 -or $beforeSdk.Count -ne 0) {
    throw "Close existing Briosa workers and standalone SpatialAnalyzer SDK clients before this test."
}
if ($Scenario -eq "ExternalApplication") {
    if ($beforeApplicationIds.Count -ne 1) {
        throw "ExternalApplication requires exactly one exact-target SpatialAnalyzer process started outside Briosa."
    }
}
elseif ($beforeApplicationIds.Count -ne 0) {
    throw "$Scenario requires no exact-target SpatialAnalyzer process at startup."
}

$existingListener = Get-NetTCPConnection `
    -LocalPort $Port `
    -State Listen `
    -ErrorAction SilentlyContinue
if ($null -ne $existingListener) {
    throw "The requested loopback port is already in use."
}

[IO.Directory]::CreateDirectory($temporaryRoot) | Out-Null
try {
    if (-not $NoBuild) {
        & dotnet restore $serverProject --locked-mode
        if ($LASTEXITCODE -ne 0) {
            throw "The Briosa server restore failed."
        }
        & dotnet restore $workerProject --locked-mode
        if ($LASTEXITCODE -ne 0) {
            throw "The Briosa worker restore failed."
        }
        & dotnet restore $clientProject --locked-mode
        if ($LASTEXITCODE -ne 0) {
            throw "The lifecycle client restore failed."
        }
        & dotnet build $serverProject -c $Configuration --no-restore
        if ($LASTEXITCODE -ne 0) {
            throw "The Briosa server build failed."
        }
        & dotnet build $workerProject -c $Configuration --no-restore
        if ($LASTEXITCODE -ne 0) {
            throw "The Briosa worker build failed."
        }
        & dotnet build $clientProject -c $Configuration --no-restore
        if ($LASTEXITCODE -ne 0) {
            throw "The lifecycle client build failed."
        }
    }

    if (-not (Test-Path -LiteralPath $resolvedServer -PathType Leaf) -or
        -not (Test-Path -LiteralPath $workerExecutable -PathType Leaf) -or
        -not (Test-Path -LiteralPath $resolvedClient -PathType Leaf)) {
        throw "The server, worker, and lifecycle client must exist before the test runs."
    }

    $processArguments = @{
        FilePath = $resolvedServer
        ArgumentList = @(
            "--Briosa:Endpoint:Port=$Port")
        WorkingDirectory = [IO.Path]::GetDirectoryName($resolvedServer)
        WindowStyle = "Hidden"
        RedirectStandardOutput = $serverOutput
        RedirectStandardError = $serverError
        PassThru = $true
    }
    $identityEnvironment = @{
        Briosa__SpatialAnalyzer__Identity__ActivatedSdk__OperatorAttestation__Version = $ActivatedSdkAttestedVersion
        Briosa__SpatialAnalyzer__Identity__ActivatedSdk__OperatorAttestation__Reference = $ActivatedSdkAttestationReference
        Briosa__SpatialAnalyzer__Identity__ConnectedSpatialAnalyzer__OperatorAttestation__Version = $(if ($hasConnectedSaAttestation) { $ConnectedSpatialAnalyzerAttestedVersion })
        Briosa__SpatialAnalyzer__Identity__ConnectedSpatialAnalyzer__OperatorAttestation__Reference = $(if ($hasConnectedSaAttestation) { $ConnectedSpatialAnalyzerAttestationReference })
    }
    $serverProcess = Start-HarnessServer $processArguments $identityEnvironment $workerExecutable $resolvedSaExecutable $settingsRoot
    if (-not (Wait-ForListener -Process $serverProcess -ListenerPort $Port)) {
        throw "The Briosa server did not open its loopback endpoint."
    }

    Assert-HarnessExecutableArguments $serverProcess.Id $workerExecutable $resolvedSaExecutable
    $inert = Invoke-LifecycleClient -ClientScenario "inert"
    if (@(Get-ProcessIds -Name "Briosa.Worker").Count -ne 0 -or
        @(Get-ProcessIds -Name "SpatialAnalyzerSDK").Count -ne 0) {
        throw "Manual server startup caused an SDK or worker side effect."
    }

    switch ($Scenario) {
        "OwnedApplication" {
            $report = Invoke-LifecycleClient -ClientScenario "owned"
            if (-not (Test-HarnessReportText $report["outcome"] "owned-complete")) {
                throw "The owned lifecycle scenario did not complete."
            }
        }
        "ExternalApplication" {
            $externalProcessId = $beforeApplicationIds[0]
            $report = Invoke-LifecycleClient -ClientScenario "external"
            if (-not (Test-HarnessReportText $report["outcome"] "external-preserved") -or
                $null -eq (Get-Process -Id $externalProcessId -ErrorAction SilentlyContinue)) {
                throw "The external SpatialAnalyzer process was not preserved."
            }
        }
        "SdkLossRecovery" {
            $sdkBeforePrepare = @(Get-ProcessIds -Name "SpatialAnalyzerSDK")
            $handoff = @{ Sdk = $null; Application = $null }
            $recoveryCompleted = $false
            try {
                $prepare = Invoke-LifecycleClient -ClientScenario "sdk-loss-prepare" -PreparationHandoff $handoff
                if (-not (Test-HarnessReportText $prepare["outcome"] "awaiting-sdk-loss") -or
                    -not [object]::Equals($prepare["ready_for_mp"], $true) -or
                    -not (Test-HarnessReportText $prepare["application_ownership"] "SERVER_LAUNCHED") -or
                    $null -eq $handoff.Sdk -or $null -eq $handoff.Application) {
                    throw "The lifecycle client did not report an owned application and a ready SDK for the loss scenario."
                }
                $newSdk = @(
                    Get-Process -Name "SpatialAnalyzerSDK" -ErrorAction SilentlyContinue |
                        Where-Object { $_.Id -notin $sdkBeforePrepare })
                if ($newSdk.Count -ne 1) {
                    throw "The SDK-loss test could not identify exactly one SDK process owned by the current generation."
                }

                Stop-Process -Id $newSdk[0].Id -Force
                $newSdk[0].WaitForExit()
                $recovered = Invoke-LifecycleClient -ClientScenario "sdk-loss-recover" `
                    -ExpectedSdkGeneration $handoff.Sdk -ExpectedApplicationGeneration $handoff.Application
                if (-not (Test-HarnessReportText $recovered["outcome"] "sdk-loss-recovered") -or
                    -not (Test-HarnessReportText $recovered["incident_kind"] "SDK_PROCESS_EXITED")) {
                    throw "The SDK-loss recovery scenario did not preserve the expected incident."
                }
                $recoveryCompleted = $true
            }
            finally {
                if (-not $recoveryCompleted -and ($null -ne $handoff.Sdk -or $null -ne $handoff.Application)) {
                    try {
                        $cleanup = @{}
                        if ($null -ne $handoff.Sdk) { $cleanup.ExpectedSdkGeneration = $handoff.Sdk }
                        if ($null -ne $handoff.Application) {
                            $cleanup.ExpectedApplicationGeneration = $handoff.Application
                            $null = Invoke-LifecycleClient -ClientScenario "cleanup-owned" @cleanup
                        } else {
                            $null = Invoke-LifecycleClient -ClientScenario "stop-sdk" @cleanup
                        }
                    }
                    catch {
                        $summary = $_.Exception.Data["LifecycleFailureSummary"]
                        if ($summary -is [string]) {
                            Write-Warning "Cleanup of the prepared lifecycle generations also failed ($summary)." -WarningAction Continue
                        } else {
                            Write-Warning "Cleanup of the prepared lifecycle generations also failed." -WarningAction Continue
                        }
                    }
                }
            }
        }
    }

    $newSdkAfter = @(
        Get-Process -Name "SpatialAnalyzerSDK" -ErrorAction SilentlyContinue |
            Where-Object { $_.Id -notin $beforeSdk })
    $newApplicationsAfter = @(
        Get-EligibleSpatialAnalyzerProcesses |
            Where-Object { $_.ProcessId -notin $beforeApplicationIds })
    if ($newSdkAfter.Count -ne 0 -or $newApplicationsAfter.Count -ne 0) {
        throw "A process created by the lifecycle scenario remains; stop and inspect it manually."
    }

    $scenarioCompleted = $true
    Write-Host "Licensed local lifecycle scenario '$Scenario' passed for SpatialAnalyzer $targetVersion."
    Write-Host "No MP values, paths, identity references, or proprietary data were logged."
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
        $residualSdk = @(
            Get-Process -Name "SpatialAnalyzerSDK" -ErrorAction SilentlyContinue |
                Where-Object { $_.Id -notin $beforeSdk })
        if ($residualSdk.Count -ne 0) {
            Write-Warning "An SDK process created during the test remains. It was not broadly terminated." -WarningAction Continue
        }

        $residualApplications = @(
            Get-EligibleSpatialAnalyzerProcesses |
                Where-Object { $_.ProcessId -notin $beforeApplicationIds })
        if ($residualApplications.Count -ne 0) {
            Write-Warning "A SpatialAnalyzer process created during the test remains. It was not forcefully terminated." -WarningAction Continue
        }
    } "Checking for remaining SpatialAnalyzer processes failed." $cleanupFailures

    Invoke-HarnessCleanupStep {
        $resolvedTemporaryRoot = [IO.Path]::GetFullPath($temporaryRoot)
        if ($scenarioCompleted -and $resolvedTemporaryRoot.StartsWith(
                $temporaryBase,
                [StringComparison]::OrdinalIgnoreCase) -and
            (Test-Path -LiteralPath $resolvedTemporaryRoot)) {
            Remove-Item -LiteralPath $resolvedTemporaryRoot -Recurse -Force
        }
        elseif (Test-Path -LiteralPath $resolvedTemporaryRoot) {
            Write-Warning "The failed lifecycle run retained its local server stdout/stderr logs at $resolvedTemporaryRoot." -WarningAction Continue
        }
    } "Cleaning up the harness log directory failed." $cleanupFailures

    foreach ($message in $cleanupFailures) {
        Write-Warning $message -WarningAction Continue
    }
}
if ($cleanupFailures.Count -ne 0) {
    throw "Licensed harness cleanup failed."
}
