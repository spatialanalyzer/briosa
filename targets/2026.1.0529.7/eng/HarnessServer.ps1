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
        $source = $identity["source"]
        if ($source -is [string] -and
            ([string]::Equals($source, "RUNTIME_VERIFICATION", [StringComparison]::Ordinal) -or
                ($AllowAttestation -and [string]::Equals($source, "OPERATOR_ATTESTATION", [StringComparison]::Ordinal)))) {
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

function Format-HarnessClientFailure {
    param([System.Collections.IDictionary]$Report, [string]$DefaultCode)

    if ($null -eq $Report) { return $DefaultCode }

    $code = $Report["diagnostic_code"]
    $rpcCodes = @(
        "unexpected-rpc-CANCELLED", "unexpected-rpc-UNKNOWN", "unexpected-rpc-INVALID_ARGUMENT",
        "unexpected-rpc-DEADLINE_EXCEEDED", "unexpected-rpc-NOT_FOUND", "unexpected-rpc-ALREADY_EXISTS",
        "unexpected-rpc-PERMISSION_DENIED", "unexpected-rpc-RESOURCE_EXHAUSTED",
        "unexpected-rpc-FAILED_PRECONDITION", "unexpected-rpc-ABORTED", "unexpected-rpc-OUT_OF_RANGE",
        "unexpected-rpc-UNIMPLEMENTED", "unexpected-rpc-INTERNAL", "unexpected-rpc-UNAVAILABLE",
        "unexpected-rpc-DATA_LOSS", "unexpected-rpc-UNAUTHENTICATED")
    if ($code -isnot [string] -or
        (-not [regex]::IsMatch($code, '\A[a-z0-9-]{1,128}\z') -and
         -not (Test-HarnessReportTextIn $code $rpcCodes))) {
        $code = $DefaultCode
    }
    $confirmed = $Report["sdk_stop_confirmed_after_failure"]
    if ($confirmed -is [bool]) {
        return "$code, sdk_stop_confirmed_after_failure=$($confirmed.ToString().ToLowerInvariant())"
    }
    return $code
}

function Get-HarnessGeneration {
    param(
        [System.Collections.IDictionary]$Report,
        [Parameter(Mandatory)][string]$Key,
        [switch]$Optional
    )

    $generation = $null
    if ($null -ne $Report) { $generation = $Report[$Key] }
    if (($generation -isnot [int] -and $generation -isnot [long]) -or
        $generation -le 0 -or $generation -gt [int]::MaxValue) {
        if ($Optional) { return }
        throw "The lifecycle report did not contain a valid $Key."
    }
    return [int]$generation
}
