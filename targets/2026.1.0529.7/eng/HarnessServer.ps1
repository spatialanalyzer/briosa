function Remove-HarnessFileAttestations {
    param(
        [System.Text.Json.Nodes.JsonObject]$Settings,
        [string[]]$Parents = @()
    )

    # The JSON provider joins nested property names with colons. It also
    # treats a colon already in a property name as a configuration delimiter.
    foreach ($entry in @($Settings.GetEnumerator())) {
        $segments = $Parents + $entry.Key
        $key = $segments -join ':'
        if ($key -match '^Briosa:SpatialAnalyzer:Identity:(ActivatedSdk|ConnectedSpatialAnalyzer):OperatorAttestation:(Version|Reference)(?::|\z)') {
            $null = $Settings.Remove($entry.Key)
        } elseif ($entry.Value -is [System.Text.Json.Nodes.JsonObject]) {
            Remove-HarnessFileAttestations -Settings $entry.Value -Parents $segments
        }
    }
}

function Get-HarnessExecutableArguments {
    param([string]$WorkerExecutable, [string]$SpatialAnalyzerExecutable)

    "--Briosa:Worker:ExecutablePath=`"$WorkerExecutable`""
    "--Briosa:SpatialAnalyzer:ExecutablePath=`"$SpatialAnalyzerExecutable`""
}

function Start-HarnessServer {
    param(
        [Parameter(Mandatory)][hashtable]$ProcessArguments,
        [Parameter(Mandatory)][System.Collections.IDictionary]$EnvironmentValues,
        [Parameter(Mandatory)][string]$WorkerExecutable,
        [Parameter(Mandatory)][string]$SpatialAnalyzerExecutable,
        [Parameter(Mandatory)][string]$SettingsRoot
    )

    # Stage only the base settings. The explicit environment and content root
    # exclude developer secrets and settings files selected by the caller.
    $SettingsRoot = [IO.Path]::GetFullPath($SettingsRoot)
    $logRoot = [IO.Path]::GetFullPath((Split-Path -Parent $ProcessArguments.RedirectStandardOutput))
    $related = [IO.Path]::GetRelativePath($logRoot, $SettingsRoot)
    if (-not [IO.Path]::IsPathRooted($related) -and
        $related -ne ".." -and -not $related.StartsWith(".." + [IO.Path]::DirectorySeparatorChar, [StringComparison]::Ordinal)) {
        throw "The staged harness settings must be outside the server log directory."
    }
    try {
        $json = Get-Content -LiteralPath (Join-Path $ProcessArguments.WorkingDirectory "appsettings.json") -Raw -ErrorAction Stop
        $jsonOptions = [System.Text.Json.JsonDocumentOptions]::new()
        $jsonOptions.AllowTrailingCommas = $true
        $jsonOptions.CommentHandling = [System.Text.Json.JsonCommentHandling]::Skip
        $settings = [System.Text.Json.Nodes.JsonNode]::Parse($json, $null, $jsonOptions).AsObject()
        Remove-HarnessFileAttestations -Settings $settings
        New-Item -ItemType Directory -Path $settingsRoot -ErrorAction Stop | Out-Null
        [IO.File]::WriteAllText((Join-Path $settingsRoot "appsettings.json"), $settings.ToJsonString())
    }
    catch {
        throw "Could not stage the harness server settings."
    }
    $ProcessArguments.ArgumentList += @(Get-HarnessExecutableArguments $WorkerExecutable $SpatialAnalyzerExecutable)
    $ProcessArguments.ArgumentList += @("--environment=Production", "--contentRoot=`"$settingsRoot`"")

    # .NET normalizes double underscores to colons and strips host prefixes.
    # Clear all inherited spellings before supplying the harness's own values.
    $childValues = @{}
    foreach ($name in [Environment]::GetEnvironmentVariables().Keys) {
        $configurationKey = $name -replace '^(DOTNET_|ASPNETCORE_)', '' -replace '__', ':'
        if ($configurationKey -match '^Briosa:SpatialAnalyzer:Identity:(ActivatedSdk|ConnectedSpatialAnalyzer):OperatorAttestation(?::|\z)' -or
            $configurationKey -match '^Briosa:(Worker|SpatialAnalyzer):ExecutablePath\z') {
            $childValues[$name] = $null
        }
    }
    foreach ($entry in $EnvironmentValues.GetEnumerator()) {
        $childValues[$entry.Key] = $entry.Value
    }

    # Use a scoped environment so this also works on PowerShell 7 versions
    # before Start-Process supported a child-specific environment parameter.
    $previousValues = @{}
    try {
        foreach ($entry in $childValues.GetEnumerator()) {
            $previousValues[$entry.Key] = [Environment]::GetEnvironmentVariable($entry.Key)
            if ($null -eq $entry.Value) {
                Remove-Item -LiteralPath "Env:$($entry.Key)" -ErrorAction SilentlyContinue
            } else {
                [Environment]::SetEnvironmentVariable($entry.Key, $entry.Value)
            }
        }
        Start-Process @ProcessArguments
    }
    finally {
        foreach ($entry in $previousValues.GetEnumerator()) {
            if ($null -eq $entry.Value) {
                Remove-Item -LiteralPath "Env:$($entry.Key)" -ErrorAction SilentlyContinue
            } else {
                [Environment]::SetEnvironmentVariable($entry.Key, $entry.Value)
            }
        }
    }
}

function Remove-HarnessServerSettings {
    param([string]$SettingsRoot)

    if ([IO.Directory]::Exists($SettingsRoot)) {
        [IO.File]::Delete((Join-Path $SettingsRoot "appsettings.json"))
        [IO.Directory]::Delete($SettingsRoot)
    }
}

function Stop-HarnessProcess {
    param($Process)

    if ($null -eq $Process -or $Process.HasExited) { return }
    try {
        Stop-Process -InputObject $Process -Force -ErrorAction Stop
    }
    catch {
        if (-not $Process.HasExited) { throw }
    }
    if (-not $Process.WaitForExit(30000)) {
        throw "The harness process did not exit."
    }
}

function Invoke-HarnessCleanupStep {
    param([scriptblock]$Action, [string]$FailureMessage, [Collections.Generic.List[string]]$Failures)

    try { & $Action }
    catch { $Failures.Add($FailureMessage) }
}

function Assert-HarnessExecutableArguments {
    param(
        [Parameter(Mandatory)][int]$ServerProcessId,
        [Parameter(Mandatory)][string]$WorkerExecutable,
        [Parameter(Mandatory)][string]$SpatialAnalyzerExecutable
    )

    # The listener is up, but the worker has not been started. Check the
    # live host's launch arguments before any SDK lifecycle call.
    $started = Get-CimInstance -ClassName Win32_Process -Filter "ProcessId = $ServerProcessId"
    $commandLine = if ($null -ne $started) { $started.CommandLine }
    foreach ($argument in @(Get-HarnessExecutableArguments $WorkerExecutable $SpatialAnalyzerExecutable)) {
        if ($commandLine -isnot [string] -or
            -not $commandLine.Contains($argument, [StringComparison]::OrdinalIgnoreCase)) {
            throw "The running harness server did not receive its pinned executable paths."
        }
    }
}

function Assert-HarnessFakeWorker {
    param([string]$ProofPath, [string]$WorkerExecutable)

    $path = [IO.Path]::GetFullPath($WorkerExecutable).ToUpperInvariant()
    $expected = [Convert]::ToHexString(
        [Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($path)))
    if (-not (Test-Path -LiteralPath $ProofPath -PathType Leaf) -or
        -not [object]::Equals((Get-Content -LiteralPath $ProofPath -Raw), $expected)) {
        throw "The worker started by the packaged server did not prove it used the fake executable."
    }
}

function Assert-HarnessConnectedIdentity {
    param(
        [Parameter(Mandatory)][System.Collections.IDictionary]$Report,
        [Parameter(Mandatory)][string]$ClientName,
        [switch]$AllowAttestation
    )

    $identity = $Report["connected_spatial_analyzer_identity"]
    if ($identity -is [System.Collections.IDictionary]) {
        $expectedSources = @("RUNTIME_VERIFICATION")
        if ($AllowAttestation) { $expectedSources += "OPERATOR_ATTESTATION" }
        if (Test-HarnessReportTextIn $identity["source"] $expectedSources) {
            return
        }
    }
    throw "The $ClientName did not report an accepted connected SpatialAnalyzer identity source."
}

function ConvertFrom-HarnessReport {
    param([string[]]$OutputLines)

    try {
        $report = ($OutputLines -join [Environment]::NewLine) | ConvertFrom-Json -AsHashtable -NoEnumerate -ErrorAction Stop
        if ($report -is [System.Collections.IDictionary]) {
            return $report
        }
    }
    catch {
    }
}

function Test-HarnessReportText {
    param($Value, [string]$Expected)

    return $Value -is [string] -and [string]::Equals($Value, $Expected, [StringComparison]::Ordinal)
}

function Test-HarnessReportTextIn {
    param($Value, [string[]]$Expected)

    foreach ($text in $Expected) {
        if (Test-HarnessReportText $Value $text) { return $true }
    }
    return $false
}

function Get-HarnessClientDiagnosticCodes {
    param([ValidateSet("Lifecycle", "Smoke")][string]$Client)

    # The gRPC enum names used by both clients, excluding the success status.
    $statuses = @(
        "Cancelled", "Unknown", "InvalidArgument", "DeadlineExceeded", "NotFound", "AlreadyExists",
        "PermissionDenied", "ResourceExhausted", "FailedPrecondition", "Aborted", "OutOfRange",
        "Unimplemented", "Internal", "Unavailable", "DataLoss", "Unauthenticated")

    if ($Client -eq "Lifecycle") {
        @(
            "connected-spatial-analyzer-attestation-not-absent",
            "discovery-did-not-report-ready",
            "expected-runtime-identity-mismatch",
            "external-scenario-requires-one-external-spatial-analyzer",
            "external-spatial-analyzer-was-not-preserved",
            "invalid-expected-generation",
            "lifecycle-address-must-be-loopback-http",
            "lifecycle-client-unexpected-failure",
            "lifecycle-timeout-out-of-range",
            "manual-server-startup-not-inert",
            "owned-cleanup-application-generation-required",
            "owned-cleanup-sdk-stop-unconfirmed",
            "owned-scenario-requires-no-spatial-analyzer",
            "owned-spatial-analyzer-did-not-close",
            "sdk-did-not-become-execution-ready",
            "sdk-did-not-start-disconnected",
            "sdk-generation-did-not-advance",
            "sdk-generation-not-active",
            "sdk-loss-application-not-owned",
            "sdk-loss-incident-not-observed",
            "sdk-loss-prepared-generations-required",
            "sdk-loss-scenario-requires-no-spatial-analyzer",
            "sdk-recovery-did-not-create-disconnected-generation",
            "spatial-analyzer-was-not-launched-owned",
            "unexpected-cleanup-option",
            "unexpected-generation-options",
            "unsupported-lifecycle-scenario"
        )
        foreach ($status in $statuses) {
            "unexpected-rpc-" + [regex]::Replace($status, '(?<!^)[A-Z]', '_$0').ToUpperInvariant()
        }
        return
    }

    @(
        "capability-classification-mismatch",
        "capability-policy-identity-mismatch",
        "capability-target-identity-mismatch",
        "concurrent-connect-unexpectedly-completed",
        "denied-capability-mismatch",
        "detached-connect-ended-unready",
        "detached-connect-generation-changed",
        "detached-connect-readiness-timeout",
        "external-spatial-analyzer-required",
        "interrupted-call-unexpectedly-succeeded",
        "interrupted-connect-unexpectedly-completed",
        "large-result-content-mismatch",
        "large-result-expectation-missing",
        "large-result-length-mismatch",
        "lifecycle-shutdown-not-clean",
        "operation-error-detail-missing",
        "operation-policy-capability-mismatch",
        "operation-unexpectedly-succeeded",
        "sdk-did-not-start-disconnected",
        "sdk-lifecycle-error-detail-missing",
        "server-not-ready-for-mp",
        "server-target-identity-mismatch",
        "server-unexpectedly-ready",
        "smoke-address-must-be-loopback-http",
        "smoke-client-unexpected-failure",
        "smoke-timeout-out-of-range",
        "unexpected-active-collection-success-shape",
        "unexpected-active-units-success-shape",
        "unexpected-collection-count-success-shape",
        "unexpected-collection-name-success-shape",
        "unexpected-detached-connect-ready-shape",
        "unexpected-operation-failure-shape",
        "unexpected-operation-success-shape",
        "unexpected-partial-success-failure-shape",
        "unexpected-partial-success-shape",
        "unexpected-policy-denial-shape",
        "unexpected-sdk-call-fault-shape",
        "unexpected-transition-in-progress-shape",
        "unexpected-unavailable-kind",
        "unexpected-watchdog-failure-shape",
        "unexpected-working-frame-success-shape",
        "unsupported-service-unexpectedly-succeeded",
        "unsupported-smoke-scenario",
        "watchdog-sdk-recovery-not-ready",
        "watchdog-sdk-state-not-faulted"
    )
    foreach ($status in $statuses) { "unexpected-rpc-$status" }

    # SmokeClient's three identified operation reads use a gRPC status fallback
    # or a defined, nonzero OperationFailureKind from a typed trailer.
    $kinds = @(
        "Validation", "Unsupported", "SpatialAnalyzerUnavailable", "WorkerUnavailable",
        "CallerCancelled", "CallerDeadlineExceeded", "WorkerWatchdogTimeout", "WorkerFailure",
        "ExecuteStepRejected", "MpFailure", "OutputRetrievalFailure", "Internal", "PolicyDenied",
        "MpResultRetrievalFailure", "SdkArgumentRejected", "Overloaded", "SdkCallFaulted")
    foreach ($operation in @("active-collection", "active-units", "working-frame")) {
        foreach ($status in $statuses) { "$operation-rpc-$status" }
        foreach ($kind in $kinds) { "$operation-failure-$kind" }
    }
}

function Format-HarnessClientFailure {
    param(
        [System.Collections.IDictionary]$Report,
        [string]$DefaultCode,
        [Parameter(Mandatory)][ValidateSet("Lifecycle", "Smoke")][string]$Client
    )

    if ($null -eq $Report) { return $DefaultCode }

    $code = $Report["diagnostic_code"]
    $allowedCodes = @(Get-HarnessClientDiagnosticCodes $Client)
    if (-not (Test-HarnessReportTextIn $code $allowedCodes)) {
        $code = $DefaultCode
    }
    if ($Client -eq "Lifecycle") {
        $confirmed = $Report["sdk_stop_confirmed_after_failure"]
        if ($confirmed -is [bool]) {
            $code += ", sdk_stop_confirmed_after_failure=$($confirmed.ToString().ToLowerInvariant())"
        }
        $secondary = $Report["secondary_cleanup_diagnostic_codes"]
        if ($secondary -is [array]) {
            $recognized = @(foreach ($value in $secondary) {
                if (Test-HarnessReportTextIn $value $allowedCodes) { $value }
            })
            if ($recognized.Count -gt 0) {
                $code += ", secondary_cleanup_diagnostic_codes=$($recognized -join ',')"
            }
        }
    }
    return $code
}

function Get-HarnessGeneration {
    param(
        [Parameter(Mandatory)][System.Collections.IDictionary]$Report,
        [Parameter(Mandatory)][string]$Key
    )

    $generation = $Report[$Key]
    if (($generation -isnot [int] -and $generation -isnot [long]) -or
        $generation -le 0 -or $generation -gt [int]::MaxValue) {
        throw "The lifecycle report did not contain a valid $Key."
    }
    return [int]$generation
}
