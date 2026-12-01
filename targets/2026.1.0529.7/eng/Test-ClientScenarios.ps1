[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$PackagePath,

    [string]$Configuration = "Release",

    [switch]$NoBuild,

    # A failing scenario copies its server logs and client output here.
    [string]$DiagnosticsDirectory = "artifacts\client-scenarios-diagnostics"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "HarnessServer.ps1")

if (-not $IsWindows -or -not [Environment]::Is64BitProcess) {
    throw "Client host scenarios require 64-bit Windows."
}

$repositoryRoot = Split-Path -Parent $PSScriptRoot
$resolvedPackage = [IO.Path]::GetFullPath($PackagePath, $repositoryRoot)
$smokeClientProject = Join-Path $repositoryRoot "tools\Briosa.SmokeClient\Briosa.SmokeClient.csproj"
$lifecycleClientProject = Join-Path $repositoryRoot "tools\Briosa.LifecycleClient\Briosa.LifecycleClient.csproj"
$smokeWorkerProject = Join-Path $repositoryRoot "tests\Briosa.SmokeWorker\Briosa.SmokeWorker.csproj"
$smokeClientDll = Join-Path $repositoryRoot "tools\Briosa.SmokeClient\bin\$Configuration\net10.0\Briosa.SmokeClient.dll"
$lifecycleClientDll = Join-Path $repositoryRoot "tools\Briosa.LifecycleClient\bin\$Configuration\net10.0\Briosa.LifecycleClient.dll"
$smokeWorkerExe = Join-Path $repositoryRoot "tests\Briosa.SmokeWorker\bin\$Configuration\net10.0-windows\Briosa.SmokeWorker.exe"
$smokeWorkerOutput = Split-Path -Parent $smokeWorkerExe
$temporaryBase = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$temporaryRoot = Join-Path $temporaryBase "briosa-client-scenarios-$([Guid]::NewGuid().ToString('N'))"
$extractRoot = Join-Path $temporaryRoot "package"
$diagnosticsRoot = Join-Path ([IO.Path]::GetFullPath($DiagnosticsDirectory, $repositoryRoot)) `
    ("{0:yyyyMMddTHHmmss}Z-{1}" -f [DateTime]::UtcNow, [Guid]::NewGuid().ToString('N').Substring(0, 8))
# Each client bounds its whole run, not one call. watchdog-recovery waits out
# its watchdog budget before recovering, and a busy machine slows every cold
# server and worker start: under parallel build load that scenario took up to
# 13 s of the former 15 s budget (#302).
$clientTimeoutSeconds = "30"

function Invoke-DotNet {
    param([Parameter(Mandatory)][string[]]$Arguments)

    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet $($Arguments -join ' ') failed with exit code $LASTEXITCODE."
    }
}

function Get-AvailablePort {
    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    try {
        $listener.Start()
        return ([Net.IPEndPoint]$listener.LocalEndpoint).Port
    }
    finally {
        $listener.Stop()
    }
}

function Wait-ForListener {
    param(
        [Parameter(Mandatory)][Diagnostics.Process]$Process,
        [Parameter(Mandatory)][int]$Port
    )

    $deadline = [DateTimeOffset]::UtcNow.AddSeconds(30)
    while ([DateTimeOffset]::UtcNow -lt $deadline) {
        if ($Process.HasExited) {
            return $false
        }

        $client = [Net.Sockets.TcpClient]::new()
        try {
            $task = $client.ConnectAsync([Net.IPAddress]::Loopback, $Port)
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

function Get-ChildProcessRecord {
    param(
        [Parameter(Mandatory)][int]$ParentId,
        [Parameter(Mandatory)][DateTime]$ParentStartTime
    )

    # Identify children by parent process ID and creation time, never by image
    # name. Concurrent runs on one machine (another worktree, the other target,
    # or a test suite) start workers with the same name, and killing them makes
    # those runs fail with Unavailable or not-ready lifecycle errors (#302).
    return @(Get-CimInstance -ClassName Win32_Process `
            -Filter "ParentProcessId = $ParentId" -ErrorAction SilentlyContinue |
        Where-Object { $_.CreationDate -ge $ParentStartTime.AddSeconds(-1) })
}

function Stop-ScenarioProcess {
    param(
        [Diagnostics.Process]$Process,
        [Nullable[DateTime]]$StartTime
    )

    # Stops one process this harness started, then the children it launched
    # (the server's SDK worker). Returns the IDs of processes that did not exit.
    if ($null -eq $Process) {
        return @()
    }

    $children = @()
    if ($null -ne $StartTime) {
        try {
            $children = @(Get-ChildProcessRecord -ParentId $Process.Id -ParentStartTime $StartTime)
        }
        catch {
            # Still stop the process itself; the tree kill covers live children.
            Write-Warning "Could not list child processes of $($Process.Id): $_"
        }
    }
    try {
        if (-not $Process.HasExited) {
            $Process.Kill($true)
        }
    }
    catch {
        if (-not $Process.HasExited) { throw }
    }
    $survivors = [Collections.Generic.List[int]]::new()
    if (-not $Process.WaitForExit(30000)) {
        $survivors.Add($Process.Id)
    }

    foreach ($child in $children) {
        $childProcess = Get-Process -Id $child.ProcessId -ErrorAction SilentlyContinue
        if ($null -eq $childProcess) {
            continue
        }
        try {
            # A recycled process ID belongs to someone else.
            if ([Math]::Abs(($childProcess.StartTime - $child.CreationDate).TotalSeconds) -gt 1) {
                continue
            }
            if (-not $childProcess.HasExited) {
                $childProcess.Kill($true)
            }
        }
        catch {
            if (-not $childProcess.HasExited) { throw }
        }
        if (-not $childProcess.WaitForExit(10000)) {
            $survivors.Add($child.ProcessId)
        }
        $childProcess.Dispose()
    }

    return $survivors.ToArray()
}

function Save-ScenarioDiagnostics {
    param(
        [Parameter(Mandatory)][object]$Scenario,
        [Parameter(Mandatory)][string]$ScenarioRoot,
        [Parameter(Mandatory)][string]$Failure,
        [Parameter(Mandatory)][System.Collections.IDictionary]$Timing
    )

    $destination = Join-Path $diagnosticsRoot $Scenario.Client
    [IO.Directory]::CreateDirectory($destination) | Out-Null
    foreach ($item in @(Get-ChildItem -LiteralPath $ScenarioRoot -Force)) {
        # The fake application directory holds only copied test binaries.
        if ($item.Name -ne "fake-spatial-analyzer") {
            Copy-Item -LiteralPath $item.FullName -Destination $destination -Recurse -Force
        }
    }
    [ordered]@{
        scenario = $Scenario.Client
        worker_scenario = $Scenario.Worker
        watchdog_timeout = $Scenario.Watchdog
        failure = $Failure
        timing_milliseconds = $Timing
    } | ConvertTo-Json -Depth 4 |
        Set-Content -LiteralPath (Join-Path $destination "failure.json") -Encoding utf8
    Write-Host "Saved diagnostics for client scenario '$($Scenario.Client)' to '$destination'."
}

function Write-ScenarioLog {
    param(
        [Parameter(Mandatory)][string]$Title,
        [Parameter(Mandatory)][string]$Path
    )

    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        return
    }

    Write-Host "--- $Title ---"
    foreach ($line in [IO.File]::ReadAllLines($Path)) {
        $redactedLine = $line.Replace($temporaryRoot, "<temporary-root>", [StringComparison]::OrdinalIgnoreCase)
        $redactedLine = $redactedLine.Replace($repositoryRoot, "<repository-root>", [StringComparison]::OrdinalIgnoreCase)
        Write-Host $redactedLine
    }
    Write-Host "--- end $Title ---"
}

function Publish-ScenarioFailure {
    param(
        [Parameter(Mandatory)][object]$Scenario,
        [Parameter(Mandatory)][string]$ScenarioRoot,
        [Parameter(Mandatory)][string]$Failure,
        [Parameter(Mandatory)][System.Collections.IDictionary]$Timing
    )

    # The single path for every rejected scenario, whether startup, a client
    # exit code, report validation, or cleanup failed: print the complete
    # client output and server logs, then keep them with the diagnostics.
    foreach ($log in @(
            [pscustomobject]@{ Title = "lifecycle client output"; Name = "lifecycle-client.log" },
            [pscustomobject]@{ Title = "smoke client output"; Name = "smoke-client.log" },
            [pscustomobject]@{ Title = "server stderr"; Name = "server.stderr.log" },
            [pscustomobject]@{ Title = "server stdout"; Name = "server.stdout.log" })) {
        Write-ScenarioLog `
            -Title "$($log.Title) for $($Scenario.Client)" `
            -Path (Join-Path $ScenarioRoot $log.Name)
    }
    Save-ScenarioDiagnostics `
        -Scenario $Scenario `
        -ScenarioRoot $ScenarioRoot `
        -Failure $Failure `
        -Timing $Timing
}

function Start-ScenarioServer {
    param(
        [Parameter(Mandatory)][string]$ServerExecutable,
        [Parameter(Mandatory)][string]$WorkingDirectory,
        [Parameter(Mandatory)][string]$WorkerScenario,
        [Parameter(Mandatory)][string]$StatePath,
        [Parameter(Mandatory)][int]$Port,
        [Parameter(Mandatory)][string]$StandardOutput,
        [Parameter(Mandatory)][string]$StandardError,
        [Parameter(Mandatory)][string]$SpatialAnalyzerExecutable,
        [Parameter(Mandatory)][string]$WorkerProofPath,
        [Parameter(Mandatory)][string]$SettingsRoot,
        [Parameter(Mandatory)][string]$LogDirectory,
        [string]$WatchdogTimeout,
        [switch]$DenyOperation
    )

    # A [string] parameter coerces an explicit $null to an empty string.
    # Normalize it before setting the environment so the packaged default is
    # not replaced by an invalid empty configuration value on newer runtimes.
    $effectiveWatchdogTimeout = if (
        [string]::IsNullOrWhiteSpace($WatchdogTimeout)) {
        $null
    } else {
        $WatchdogTimeout
    }
    $useAttestation = $WorkerScenario -ne "runtime-verified-match"
    $environmentValues = [ordered]@{


        "BRIOSA_TEST_WORKER_SCENARIO" = $WorkerScenario
        "BRIOSA_TEST_WORKER_PROOF_PATH" = $WorkerProofPath
        "BRIOSA_TEST_WORKER_STATE_PATH" = $StatePath
        "Briosa__Worker__ExecutionWatchdogTimeout" = $effectiveWatchdogTimeout
        "Briosa__Security__Operations__Overrides__file_operations__get_working_directory" = $(if ($DenyOperation) { "deny" } else { $null })
        "Briosa__SpatialAnalyzer__Identity__ActivatedSdk__OperatorAttestation__Version" = $(if ($useAttestation) { "2026.1.0529.7" })
        "Briosa__SpatialAnalyzer__Identity__ActivatedSdk__OperatorAttestation__Reference" = $(if ($useAttestation) { "portable-fake-worker" })
        "Briosa__SpatialAnalyzer__Identity__ConnectedSpatialAnalyzer__OperatorAttestation__Version" = $(if ($useAttestation) { "2026.1.0529.7" })
        "Briosa__SpatialAnalyzer__Identity__ConnectedSpatialAnalyzer__OperatorAttestation__Reference" = $(if ($useAttestation) { "portable-fake-worker" })
        # Keep each scenario's server log with its diagnostics instead of the
        # user's shared Briosa log directory.
        "Briosa__Logging__File__Directory" = $LogDirectory
    }
    $processArguments = @{
        FilePath = $ServerExecutable
        # This harness force-stops its API hosts. A tray monitor would outlive
        # them and retain redirected log handles. Desktop lifecycle coverage
        # runs separately in Test-WindowsPackage.ps1.
        ArgumentList = @("--Briosa:Endpoint:Port=$Port", "--Briosa:Desktop:Mode=Disabled")
        WorkingDirectory = $WorkingDirectory
        WindowStyle = "Hidden"
        RedirectStandardOutput = $StandardOutput
        RedirectStandardError = $StandardError
        PassThru = $true
    }
    return Start-HarnessServer $processArguments $environmentValues $smokeWorkerExe $SpatialAnalyzerExecutable $SettingsRoot
}

if (-not (Test-Path -LiteralPath $resolvedPackage -PathType Leaf)) {
    throw "The package archive does not exist."
}
$scenarios = @(
    [pscustomobject]@{
        Worker = "runtime-verified-match"
        Client = "runtime-verified-match"
        Watchdog = $null
        DenyOperation = $false
        Expected = [pscustomobject]@{
            ReadyForMp = $true
            GrpcStatus = "OK"
            OperationSucceeded = $true
            TypedErrorObserved = $false
            RecoverySucceeded = $false
            FailureKinds = @()
        }
    },
    [pscustomobject]@{
        Worker = "runtime-verified-mismatch"
        Client = "runtime-verified-mismatch"
        Watchdog = $null
        DenyOperation = $false
        Expected = [pscustomobject]@{
            ReadyForMp = $false
            GrpcStatus = "UNAVAILABLE"
            OperationSucceeded = $false
            TypedErrorObserved = $true
            RecoverySucceeded = $false
            FailureKinds = @("SpatialAnalyzerUnavailable", "WorkerUnavailable")
        }
    },
    [pscustomobject]@{
        Worker = "ready"
        Client = "ready"
        Watchdog = $null
        DenyOperation = $false
        Expected = [pscustomobject]@{
            ReadyForMp = $true
            GrpcStatus = "OK"
            OperationSucceeded = $true
            TypedErrorObserved = $false
            RecoverySucceeded = $false
            FailureKinds = @()
        }
    },
    [pscustomobject]@{
        Worker = "disconnected"
        Client = "unavailable"
        Watchdog = $null
        DenyOperation = $false
        Expected = [pscustomobject]@{
            ReadyForMp = $false
            GrpcStatus = "UNAVAILABLE"
            OperationSucceeded = $false
            TypedErrorObserved = $true
            RecoverySucceeded = $false
            FailureKinds = @("SpatialAnalyzerUnavailable", "WorkerUnavailable")
        }
    },
    [pscustomobject]@{
        Worker = "ready"
        Client = "policy-denied"
        Watchdog = $null
        DenyOperation = $true
        Expected = [pscustomobject]@{
            ReadyForMp = $true
            GrpcStatus = "PERMISSION_DENIED"
            OperationSucceeded = $false
            TypedErrorObserved = $true
            RecoverySucceeded = $false
            FailureKinds = @("PolicyDenied")
        }
    },
    [pscustomobject]@{
        Worker = "mp-failure"
        Client = "mp-failure"
        Watchdog = $null
        DenyOperation = $false
        Expected = [pscustomobject]@{
            ReadyForMp = $true
            GrpcStatus = "FAILED_PRECONDITION"
            OperationSucceeded = $false
            TypedErrorObserved = $true
            RecoverySucceeded = $false
            FailureKinds = @("MpFailure")
        }
    },
    [pscustomobject]@{
        Worker = "output-failure"
        Client = "output-failure"
        Watchdog = $null
        DenyOperation = $false
        Expected = [pscustomobject]@{
            ReadyForMp = $true
            GrpcStatus = "DATA_LOSS"
            OperationSucceeded = $false
            TypedErrorObserved = $true
            RecoverySucceeded = $false
            FailureKinds = @("OutputRetrievalFailure")
        }
    },
    [pscustomobject]@{
        Worker = "sdk-call-faulted"
        Client = "sdk-call-faulted"
        Watchdog = $null
        DenyOperation = $false
        Expected = [pscustomobject]@{
            ReadyForMp = $true
            GrpcStatus = "INTERNAL"
            OperationSucceeded = $false
            TypedErrorObserved = $true
            RecoverySucceeded = $false
            FailureKinds = @("SdkCallFaulted")
        }
    },
    [pscustomobject]@{
        Worker = "mp-partial-success"
        Client = "mp-partial-success"
        Watchdog = $null
        DenyOperation = $false
        Expected = [pscustomobject]@{
            ReadyForMp = $true
            GrpcStatus = "OK"
            OperationSucceeded = $true
            # The third call's code 4 arrives inside a typed output failure.
            TypedErrorObserved = $true
            RecoverySucceeded = $false
            FailureKinds = @("OutputRetrievalFailure")
        }
    },
    [pscustomobject]@{
        Worker = "delay-first-execute"
        Client = "deadline"
        Watchdog = $null
        DenyOperation = $false
        Expected = [pscustomobject]@{
            ReadyForMp = $true
            GrpcStatus = "DEADLINE_EXCEEDED"
            OperationSucceeded = $false
            TypedErrorObserved = $false
            RecoverySucceeded = $true
            FailureKinds = @()
        }
    },
    [pscustomobject]@{
        Worker = "delay-first-execute"
        Client = "cancellation"
        Watchdog = $null
        DenyOperation = $false
        Expected = [pscustomobject]@{
            ReadyForMp = $true
            GrpcStatus = "CANCELLED"
            OperationSucceeded = $false
            TypedErrorObserved = $false
            RecoverySucceeded = $true
            FailureKinds = @()
        }
    },
    [pscustomobject]@{
        # The client starts the SDK and connects itself (#305), so the server is
        # not yet ready when it first reads ServerInfo. Its Connect deadline ends
        # while the fake worker holds the first ConnectEx reply; the typed error is
        # the concurrent Connect's transition-in-progress conflict.
        Worker = "delay-first-connect"
        Client = "lifecycle-cancellation"
        Watchdog = $null
        DenyOperation = $false
        Expected = [pscustomobject]@{
            ReadyForMp = $false
            GrpcStatus = "DEADLINE_EXCEEDED"
            OperationSucceeded = $false
            TypedErrorObserved = $true
            RecoverySucceeded = $true
            FailureKinds = @("StateConflict")
        }
    },
    [pscustomobject]@{
        Worker = "hang-first-execute"
        Client = "watchdog-recovery"
        # The scripted hang never returns, so the budget only has to exceed a
        # cold worker's first execution with headroom. 250 ms did not: a slow
        # runner could expire it before the first worker claimed the hang, or
        # on the replacement worker's first call (#302).
        Watchdog = "00:00:05.000"
        DenyOperation = $false
        Expected = [pscustomobject]@{
            ReadyForMp = $true
            GrpcStatus = "UNAVAILABLE"
            OperationSucceeded = $false
            TypedErrorObserved = $true
            RecoverySucceeded = $true
            FailureKinds = @("WorkerWatchdogTimeout")
        }
    },
    [pscustomobject]@{
        Worker = "ready"
        Client = "unsupported-service"
        Watchdog = $null
        DenyOperation = $false
        Expected = [pscustomobject]@{
            ReadyForMp = $true
            GrpcStatus = "UNIMPLEMENTED"
            OperationSucceeded = $false
            TypedErrorObserved = $false
            RecoverySucceeded = $false
            FailureKinds = @("Unsupported")
        }
    },
    # A working directory just under the 1 MiB response budget reaches the
    # generated client whole: the client checks the UTF-8 length and SHA-256 that
    # the conformance contract publishes for its large-result scenario.
    [pscustomobject]@{
        Worker = "large-result"
        Client = "large-result"
        Watchdog = $null
        DenyOperation = $false
        Expected = [pscustomobject]@{
            ReadyForMp = $true
            GrpcStatus = "OK"
            OperationSucceeded = $true
            TypedErrorObserved = $false
            RecoverySucceeded = $false
            FailureKinds = @()
        }
    }
)

$largeResultContract = @((Get-Content -LiteralPath (Join-Path $repositoryRoot "conformance\client\v1\scenarios.json") -Raw |
        ConvertFrom-Json).optional_scenarios | Where-Object { $_.id -eq "large-result" })
if ($largeResultContract.Count -ne 1) {
    throw "The conformance contract does not define the large-result scenario."
}
$largeResultArguments = @(
    "--expected-utf8-length", [string]$largeResultContract[0].expected_working_directory.utf8_length,
    "--expected-sha256", [string]$largeResultContract[0].expected_working_directory.sha256)

[IO.Directory]::CreateDirectory($temporaryRoot) | Out-Null
try {
    if (-not $NoBuild) {
        Invoke-DotNet @("restore", $smokeClientProject, "--locked-mode")
        Invoke-DotNet @("restore", $lifecycleClientProject, "--locked-mode")
        Invoke-DotNet @("restore", $smokeWorkerProject, "--locked-mode")
        $clientBuild = @(
            "build", $smokeClientProject,
            "-c", $Configuration,
            "--no-restore")
        Invoke-DotNet $clientBuild
        $lifecycleClientBuild = @(
            "build", $lifecycleClientProject,
            "-c", $Configuration,
            "--no-restore")
        Invoke-DotNet $lifecycleClientBuild
        $workerBuild = @(
            "build", $smokeWorkerProject,
            "-c", $Configuration,
            "--no-restore")
        Invoke-DotNet $workerBuild
    }

    if (-not (Test-Path -LiteralPath $smokeClientDll -PathType Leaf) -or
        -not (Test-Path -LiteralPath $lifecycleClientDll -PathType Leaf) -or
        -not (Test-Path -LiteralPath $smokeWorkerExe -PathType Leaf)) {
        throw "The smoke client, lifecycle client, and worker must be built before running scenarios."
    }

    Expand-Archive -LiteralPath $resolvedPackage -DestinationPath $extractRoot
    $packageDirectories = @(Get-ChildItem -LiteralPath $extractRoot -Directory)
    if ($packageDirectories.Count -ne 1) {
        throw "The package archive must contain exactly one top-level directory."
    }

    $packageRoot = $packageDirectories[0].FullName
    $serverExecutable = Join-Path $packageRoot "Briosa.Server.exe"
    if (-not (Test-Path -LiteralPath $serverExecutable -PathType Leaf)) {
        throw "The package does not contain Briosa.Server.exe."
    }

    foreach ($scenario in $scenarios) {
        $settingsRoot = "$scenarioRoot-settings"
        $serverProcess = $null
        $serverStartTime = $null
        $fakeApplication = $null
        $fakeApplicationStartTime = $null
        $scenarioFailure = $null
        $timing = [ordered]@{}
        $stopwatch = [Diagnostics.Stopwatch]::StartNew()
        $scenarioRoot = Join-Path $temporaryRoot $scenario.Client
        [IO.Directory]::CreateDirectory($scenarioRoot) | Out-Null
        $statePath = Join-Path $scenarioRoot "worker-state"
        $standardOutput = Join-Path $scenarioRoot "server.stdout.log"
        $standardError = Join-Path $scenarioRoot "server.stderr.log"
        $serverLogDirectory = Join-Path $scenarioRoot "server-logs"
        $lifecycleLog = Join-Path $scenarioRoot "lifecycle-client.log"
        $clientLog = Join-Path $scenarioRoot "smoke-client.log"
        $fakeApplicationRoot = Join-Path $scenarioRoot "fake-spatial-analyzer"
        $fakeApplicationExecutable = Join-Path $fakeApplicationRoot "Spatial Analyzer64.exe"
        try {
            [IO.Directory]::CreateDirectory($fakeApplicationRoot) | Out-Null
            Copy-Item -LiteralPath (Join-Path $smokeWorkerOutput "Briosa.SmokeWorker.dll") -Destination $fakeApplicationRoot
            Copy-Item -LiteralPath (Join-Path $smokeWorkerOutput "Briosa.SmokeWorker.deps.json") -Destination $fakeApplicationRoot
            Copy-Item -LiteralPath (Join-Path $smokeWorkerOutput "Briosa.SmokeWorker.runtimeconfig.json") -Destination $fakeApplicationRoot
            Copy-Item -LiteralPath (Join-Path $smokeWorkerOutput "Briosa.Worker.Control.dll") -Destination $fakeApplicationRoot
            Copy-Item -LiteralPath $smokeWorkerExe -Destination $fakeApplicationExecutable
            $port = Get-AvailablePort
            $fakeApplication = Start-Process `
                -FilePath $fakeApplicationExecutable `
                -ArgumentList @("--hold") `
                -WorkingDirectory $fakeApplicationRoot `
                -WindowStyle Hidden `
                -PassThru
            $fakeApplicationStartTime = $fakeApplication.StartTime
            $workerProofPath = Join-Path $scenarioRoot "worker-image.sha256"
            $serverArguments = @{
                ServerExecutable = $serverExecutable
                WorkingDirectory = $packageRoot
                WorkerScenario = $scenario.Worker
                StatePath = $statePath
                Port = $port
                StandardOutput = $standardOutput
                StandardError = $standardError
                SpatialAnalyzerExecutable = $fakeApplicationExecutable
                WorkerProofPath = $workerProofPath
                SettingsRoot = $settingsRoot
                LogDirectory = $serverLogDirectory
                WatchdogTimeout = $scenario.Watchdog
                DenyOperation = $scenario.DenyOperation
            }
            $serverProcess = Start-ScenarioServer @serverArguments
            $serverStartTime = $serverProcess.StartTime
            if (-not (Wait-ForListener -Process $serverProcess -Port $port)) {
                throw "The packaged server did not listen for scenario '$($scenario.Client)'."
            }
            Assert-HarnessExecutableArguments $serverProcess.Id $smokeWorkerExe $fakeApplicationExecutable
            $timing.listen = $stopwatch.ElapsedMilliseconds

            $lifecycleScenario = switch ($scenario.Worker) {
                "disconnected" { "start-sdk" }
                "runtime-verified-mismatch" { "external-identity-mismatch" }
                # The client drives Start and Connect itself; setup only confirms
                # that the SDK has not started.
                "delay-first-connect" { "inert" }
                default { "external-connect" }
            }
            $lifecycleArguments = @(
                $lifecycleClientDll,
                "--address", "http://127.0.0.1:$port",
                "--scenario", $lifecycleScenario,
                "--timeout-seconds", $clientTimeoutSeconds)
            if ($scenario.Worker -eq "runtime-verified-match") {
                $lifecycleArguments += "--require-no-connected-sa-attestation"
            }
            $phaseStarted = $stopwatch.ElapsedMilliseconds
            $lifecycleOutput = @(
                & dotnet @lifecycleArguments 2>&1 |
                    ForEach-Object { [string]$_ })
            $lifecycleExitCode = $LASTEXITCODE
            $timing.lifecycle = $stopwatch.ElapsedMilliseconds - $phaseStarted
            Set-Content -LiteralPath $lifecycleLog -Value $lifecycleOutput -Encoding utf8
            if ($lifecycleExitCode -ne 0) {
                throw "Lifecycle setup failed scenario '$($scenario.Client)': $($lifecycleOutput -join ' ')"
            }
            if ($scenario.Worker -ne "delay-first-connect") {
                Assert-HarnessFakeWorker $workerProofPath $smokeWorkerExe
            }
            if ($scenario.Worker -eq "runtime-verified-match") {
                $lifecycleReport = ($lifecycleOutput -join [Environment]::NewLine) | ConvertFrom-Json -AsHashtable -NoEnumerate
                Assert-HarnessConnectedIdentity -Report $lifecycleReport -ClientName "lifecycle client"
            }

            $clientArguments = @(
                $smokeClientDll,
                "--address", "http://127.0.0.1:$port",
                "--scenario", $scenario.Client,
                "--timeout-seconds", $clientTimeoutSeconds)
            if ($scenario.Client -eq "large-result") {
                $clientArguments += $largeResultArguments
            }
            $phaseStarted = $stopwatch.ElapsedMilliseconds
            $clientOutput = @(
                & dotnet @clientArguments 2>&1 |
                    ForEach-Object { [string]$_ })
            $clientExitCode = $LASTEXITCODE
            $timing.client = $stopwatch.ElapsedMilliseconds - $phaseStarted
            Set-Content -LiteralPath $clientLog -Value $clientOutput -Encoding utf8
            if ($clientExitCode -ne 0) {
                throw "The client failed scenario '$($scenario.Client)': $($clientOutput -join ' ')"
            }

            $report = ($clientOutput -join [Environment]::NewLine) |
                ConvertFrom-Json -AsHashtable -NoEnumerate
            if ($report -isnot [System.Collections.IDictionary] -or -not [object]::Equals($report["success"], $true)) {
                throw "The client did not report success."
            }
            if ($scenario.Worker -in @("runtime-verified-match", "runtime-verified-mismatch")) {
                Assert-HarnessConnectedIdentity -Report $report -ClientName "smoke client"
            }

            # A timing-sensitive scenario reports its own steps, so each run shows
            # its remaining headroom.
            if ($report["timing_milliseconds"] -is [System.Collections.IDictionary]) {
                foreach ($step in $report["timing_milliseconds"].GetEnumerator()) {
                    $timing["client_$($step.Key)"] = $step.Value
                }
            }

            if (-not [object]::Equals($report["ready_for_mp"], $scenario.Expected.ReadyForMp) -or
                -not [object]::Equals($report["grpc_status"], $scenario.Expected.GrpcStatus) -or
                -not [object]::Equals($report["operation_succeeded"], $scenario.Expected.OperationSucceeded) -or
                -not [object]::Equals($report["typed_error_observed"], $scenario.Expected.TypedErrorObserved) -or
                -not [object]::Equals($report["recovery_succeeded"], $scenario.Expected.RecoverySucceeded)) {
                throw "The client report does not match scenario '$($scenario.Client)'."
            }

            $expectedFailureKinds = @($scenario.Expected.FailureKinds)
            if (($expectedFailureKinds.Count -eq 0 -and
                    $null -ne $report["failure_kind"]) -or
                ($expectedFailureKinds.Count -gt 0 -and
                    ($report["failure_kind"] -isnot [string] -or
                        $expectedFailureKinds -cnotcontains $report["failure_kind"]))) {
                throw "The client failure kind does not match scenario '$($scenario.Client)'."
            }

            Assert-HarnessFakeWorker $workerProofPath $smokeWorkerExe

            # As in the conformance runner, the client must leave the externally
            # owned fake application running.
            if ($fakeApplication.HasExited) {
                throw "The client terminated the externally owned fake application in scenario '$($scenario.Client)'."
            }
        }
        catch {
            $scenarioFailure = $_
        }
        finally {
            # Stop only the processes this scenario started, with their children.
            $survivors = [Collections.Generic.List[string]]::new()
            try {
                foreach ($owned in @(
                        @{ Process = $serverProcess; StartTime = $serverStartTime },
                        @{ Process = $fakeApplication; StartTime = $fakeApplicationStartTime })) {
                    try {
                        foreach ($survivor in @(Stop-ScenarioProcess @owned)) {
                            $survivors.Add([string]$survivor)
                        }
                    }
                    catch {
                        $survivors.Add("A scenario process could not be stopped.")
                    }
                }
            }
            finally {
                Invoke-HarnessCleanupStep { Remove-HarnessServerSettings $settingsRoot } "The private harness settings could not be removed." $survivors
            }
        }

        if ($survivors.Count -gt 0) {
            if ($null -eq $scenarioFailure) {
                $scenarioFailure = "Cleanup failed for scenario '$($scenario.Client)' ($($survivors -join ', '))."
            } else {
                Write-Warning "Additional scenario cleanup issues ($($survivors -join ', '))." -WarningAction Continue
            }
        }
        if ($null -ne $scenarioFailure) {
            try {
                $timing.total = $stopwatch.ElapsedMilliseconds
                Publish-ScenarioFailure `
                    -Scenario $scenario `
                    -ScenarioRoot $scenarioRoot `
                    -Failure "$scenarioFailure" `
                    -Timing $timing
            }
            catch {
                Write-Warning "The failed scenario diagnostics could not be retained." -WarningAction Continue
            }
            throw $scenarioFailure
        }

        $clientSteps = @($timing.Keys | Where-Object { $_ -like "client_*" } |
                ForEach-Object { "{0} {1} ms" -f $_.Substring(7), $timing[$_] })
        Write-Host ("Passed client scenario: {0} (lifecycle {1} ms, client {2} ms{3})" -f
            $scenario.Client, $timing.lifecycle, $timing.client,
            $(if ($clientSteps.Count -gt 0) { "; " + ($clientSteps -join ", ") } else { "" }))
    }

    Write-Host "All packaged client scenarios passed without SpatialAnalyzer."
}
finally {
    $rootCleanupFailures = [Collections.Generic.List[string]]::new()
    Invoke-HarnessCleanupStep {
        $resolvedTemporaryRoot = [IO.Path]::GetFullPath($temporaryRoot)
        if ($resolvedTemporaryRoot.StartsWith(
                $temporaryBase,
                [StringComparison]::OrdinalIgnoreCase) -and
            (Test-Path -LiteralPath $resolvedTemporaryRoot)) {
            Remove-Item -LiteralPath $resolvedTemporaryRoot -Recurse -Force
        }
    } "The packaged scenarios temporary directory could not be removed." $rootCleanupFailures
    foreach ($message in $rootCleanupFailures) { Write-Warning $message -WarningAction Continue }
}
if ($rootCleanupFailures.Count -ne 0) {
    throw "Packaged scenario cleanup failed."
}
