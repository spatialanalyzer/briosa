[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$PackagePath,

    [string]$Configuration = "Release",

    [switch]$NoBuild,

    # A failing session copies its server logs and CLI or MCP output here, beside the
    # client scenarios' diagnostics, which CI and the release workflow upload on failure.
    [string]$DiagnosticsDirectory = "artifacts\client-scenarios-diagnostics\cli"
)

# Runs the packaged Briosa.Cli.exe, as a command line and as a stdio MCP server, against
# the packaged server with the fake application and worker that Test-ClientScenarios.ps1
# uses (#445). Nothing here starts, attaches to, or needs SpatialAnalyzer. Every process
# wait and every read of the MCP server's output is bounded.

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

if (-not $IsWindows -or -not [Environment]::Is64BitProcess) {
    throw "CLI scenarios require 64-bit Windows."
}

$repositoryRoot = Split-Path -Parent $PSScriptRoot
$targetVersion = "2026.1.0529.7"
$resolvedPackage = [IO.Path]::GetFullPath($PackagePath, $repositoryRoot)
$lifecycleClientProject = Join-Path $repositoryRoot "tools\Briosa.LifecycleClient\Briosa.LifecycleClient.csproj"
$smokeWorkerProject = Join-Path $repositoryRoot "tests\Briosa.SmokeWorker\Briosa.SmokeWorker.csproj"
$lifecycleClientDll = Join-Path $repositoryRoot "tools\Briosa.LifecycleClient\bin\$Configuration\net10.0\Briosa.LifecycleClient.dll"
$smokeWorkerExe = Join-Path $repositoryRoot "tests\Briosa.SmokeWorker\bin\$Configuration\net10.0-windows\Briosa.SmokeWorker.exe"
$smokeWorkerOutput = Split-Path -Parent $smokeWorkerExe
$temporaryBase = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$temporaryRoot = Join-Path $temporaryBase "briosa-cli-scenarios-$([Guid]::NewGuid().ToString('N'))"
$extractRoot = Join-Path $temporaryRoot "package"
$diagnosticsRoot = Join-Path ([IO.Path]::GetFullPath($DiagnosticsDirectory, $repositoryRoot)) `
    ("{0:yyyyMMddTHHmmss}Z-{1}" -f [DateTime]::UtcNow, [Guid]::NewGuid().ToString('N').Substring(0, 8))
# One CLI command, or one MCP request, against a ready fake server takes well under a
# second; the bounds leave room for a cold start on a loaded runner.
$commandTimeoutSeconds = 60
$mcpReadTimeoutSeconds = 60
$lifecycleTimeoutSeconds = "30"
$callerRestriction = "profile=read-only; deny=interactive_ui"
# A value sent only inside request bodies. No envelope member, standard error line, or
# MCP notice may repeat it.
$requestMarker = "cli-scenario-$([Guid]::NewGuid().ToString('N').Substring(0, 12))"
$envelopeMembers = @("envelope_version", "command", "outcome", "exit_code", "endpoint", "server", "transport",
    "failure", "execution", "data", "warnings", "guidance")
$executionMembers = @("request_sent", "caller_restriction", "disposition", "disposition_source", "completion_evidence",
    "recovery_guidance", "replay_guidance", "replay_safety", "worker_generation", "mp_execution")
$mcpTools = @("briosa_status", "briosa_list_categories", "briosa_search_operations", "briosa_describe_operation",
    "briosa_query")
# The operations the scenarios use, by their reviewed tiers.
$readOperation = "utility_operations.get_working_frame_properties"
$restrictedOperation = "construction_operations.make_point_name_runtime_select"
$optionOperation = "analysis_operations.query_points_to_objects"
$spillOperation = "file_operations.get_working_directory"

function Invoke-DotNet {
    param([Parameter(Mandatory)][string[]]$Arguments)

    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet $($Arguments -join ' ') failed with exit code $LASTEXITCODE."
    }
}

function Assert-Condition {
    param(
        [Parameter(Mandatory)][bool]$Condition,
        [Parameter(Mandatory)][string]$Message
    )

    if (-not $Condition) {
        throw $Message
    }
}

# The process helpers below mirror Test-ClientScenarios.ps1.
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

    # By parent process ID and creation time, never by image name: other runs on this
    # machine start processes with the same names (#302).
    return @(Get-CimInstance -ClassName Win32_Process `
            -Filter "ParentProcessId = $ParentId" -ErrorAction SilentlyContinue |
        Where-Object { $_.CreationDate -ge $ParentStartTime.AddSeconds(-1) })
}

function Stop-ScenarioProcess {
    param(
        [Diagnostics.Process]$Process,
        [Nullable[DateTime]]$StartTime
    )

    # Stops one process this harness started, then the children it launched. Returns the
    # IDs of processes that did not exit.
    if ($null -eq $Process) {
        return @()
    }

    $children = @()
    if ($null -ne $StartTime) {
        try {
            $children = @(Get-ChildProcessRecord -ParentId $Process.Id -ParentStartTime $StartTime)
        }
        catch {
            Write-Warning "Could not list child processes of $($Process.Id): $_"
        }
    }
    try {
        if (-not $Process.HasExited) {
            $Process.Kill($true)
        }
    }
    catch [InvalidOperationException] {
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
            if ([Math]::Abs(($childProcess.StartTime - $child.CreationDate).TotalSeconds) -gt 1) {
                continue
            }
            if (-not $childProcess.HasExited) {
                $childProcess.Kill($true)
            }
        }
        catch [InvalidOperationException] {
        }
        if (-not $childProcess.WaitForExit(10000)) {
            $survivors.Add($child.ProcessId)
        }
        $childProcess.Dispose()
    }

    return $survivors.ToArray()
}

function Start-ScenarioServer {
    param(
        [Parameter(Mandatory)][string]$ServerExecutable,
        [Parameter(Mandatory)][string]$WorkingDirectory,
        [Parameter(Mandatory)][string]$WorkerScenario,
        [Parameter(Mandatory)][int]$Port,
        [Parameter(Mandatory)][string]$StandardOutput,
        [Parameter(Mandatory)][string]$StandardError,
        [Parameter(Mandatory)][string]$SpatialAnalyzerExecutable,
        [Parameter(Mandatory)][string]$LogDirectory,
        [switch]$AllowInteractiveUi
    )

    $environmentValues = [ordered]@{
        "Briosa__Worker__ExecutablePath" = $smokeWorkerExe
        "Briosa__SpatialAnalyzer__ExecutablePath" = $SpatialAnalyzerExecutable
        "BRIOSA_TEST_WORKER_SCENARIO" = $WorkerScenario
        "BRIOSA_TEST_WORKER_STATE_PATH" = $null
        # A server whose own configuration admits operator UI: the CLI's read-only
        # restriction must still deny a request that opens it (caller-restriction scenario).
        "Briosa__Security__Operations__Flags__interactive_ui" = $(if ($AllowInteractiveUi) { "allow" } else { $null })
        "Briosa__SpatialAnalyzer__Identity__ActivatedSdk__OperatorAttestation__Version" = $targetVersion
        "Briosa__SpatialAnalyzer__Identity__ActivatedSdk__OperatorAttestation__Reference" = "portable-fake-worker"
        "Briosa__SpatialAnalyzer__Identity__ConnectedSpatialAnalyzer__OperatorAttestation__Version" = $targetVersion
        "Briosa__SpatialAnalyzer__Identity__ConnectedSpatialAnalyzer__OperatorAttestation__Reference" = "portable-fake-worker"
        "Briosa__Logging__File__Directory" = $LogDirectory
    }
    $previousValues = [ordered]@{}
    foreach ($entry in $environmentValues.GetEnumerator()) {
        $previousValues[$entry.Key] = [Environment]::GetEnvironmentVariable($entry.Key)
        if ($null -eq $entry.Value) {
            Remove-Item -LiteralPath "Env:$($entry.Key)" -ErrorAction SilentlyContinue
        } else {
            [Environment]::SetEnvironmentVariable($entry.Key, $entry.Value)
        }
    }

    try {
        $processArguments = @{
            FilePath = $ServerExecutable
            ArgumentList = @("--Briosa:Endpoint:Port=$Port", "--Briosa:Desktop:Mode=Disabled")
            WorkingDirectory = $WorkingDirectory
            WindowStyle = "Hidden"
            RedirectStandardOutput = $StandardOutput
            RedirectStandardError = $StandardError
            PassThru = $true
        }
        return Start-Process @processArguments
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

function New-CliProcessStartInfo {
    param([Parameter(Mandatory)][string[]]$Arguments, [Parameter(Mandatory)][string]$WorkingDirectory)

    $startInfo = [Diagnostics.ProcessStartInfo]::new($cliExecutable)
    foreach ($argument in $Arguments) { $startInfo.ArgumentList.Add($argument) }
    $startInfo.WorkingDirectory = $WorkingDirectory
    $startInfo.UseShellExecute = $false
    $startInfo.RedirectStandardInput = $true
    $startInfo.RedirectStandardOutput = $true
    $startInfo.RedirectStandardError = $true
    $startInfo.StandardInputEncoding = [Text.UTF8Encoding]::new($false)
    $startInfo.StandardOutputEncoding = [Text.UTF8Encoding]::new($false)
    $startInfo.StandardErrorEncoding = [Text.UTF8Encoding]::new($false)
    # The package's own runtime runs it, whatever .NET this machine has.
    foreach ($variable in @("DOTNET_ROOT", "DOTNET_ROOT_X64", "DOTNET_ROOT(x86)")) {
        [void]$startInfo.Environment.Remove($variable)
    }
    $startInfo
}

function Invoke-Cli {
    param([Parameter(Mandatory)][string]$Name, [Parameter(Mandatory)][string[]]$Arguments)

    $process = [Diagnostics.Process]::Start((New-CliProcessStartInfo -Arguments $Arguments -WorkingDirectory $cliWorkingDirectory))
    try {
        $process.StandardInput.Close()
        $output = $process.StandardOutput.ReadToEndAsync()
        $errors = $process.StandardError.ReadToEndAsync()
        $stopwatch = [Diagnostics.Stopwatch]::StartNew()
        if (-not $process.WaitForExit($commandTimeoutSeconds * 1000)) {
            $process.Kill($true)
            [void]$process.WaitForExit(10000)
            throw "CLI scenario '$Name' did not finish within $commandTimeoutSeconds seconds."
        }
        $process.WaitForExit()
        $run = [pscustomobject]@{
            Name = $Name
            ExitCode = $process.ExitCode
            Output = $output.GetAwaiter().GetResult()
            Error = $errors.GetAwaiter().GetResult()
            Milliseconds = $stopwatch.ElapsedMilliseconds
        }
        [IO.File]::WriteAllText((Join-Path $logRoot "cli-$Name.stdout.txt"), $run.Output)
        [IO.File]::WriteAllText((Join-Path $logRoot "cli-$Name.stderr.txt"), $run.Error)
        $run
    }
    finally {
        $process.Dispose()
    }
}

function Read-Envelope {
    param(
        [Parameter(Mandatory)]$Run,
        [Parameter(Mandatory)][string]$Command,
        [Parameter(Mandatory)][string]$Outcome,
        [Parameter(Mandatory)][int]$ExitCode
    )

    # Standard output carries exactly one JSON envelope line and nothing else; standard
    # error is empty on success and otherwise one value-free line.
    $name = $Run.Name
    Assert-Condition -Condition ($Run.ExitCode -eq $ExitCode) -Message "CLI scenario '$name' exited with $($Run.ExitCode), not $ExitCode."
    Assert-Condition `
        -Condition ($Run.Output.Length -gt 1 -and $Run.Output[0] -eq '{' -and $Run.Output.EndsWith("}`n", [StringComparison]::Ordinal) -and
            $Run.Output.IndexOf("`n") -eq $Run.Output.Length - 1 -and $Run.Output.IndexOf("`r") -lt 0) `
        -Message "CLI scenario '$name' did not write exactly one JSON line to standard output."
    $envelope = $Run.Output | ConvertFrom-Json
    Assert-Condition `
        -Condition ((@($envelope.PSObject.Properties.Name) -join ',') -ceq ($envelopeMembers -join ',')) `
        -Message "CLI scenario '$name' wrote an envelope whose members differ."
    Assert-Condition `
        -Condition ($envelope.envelope_version -eq 1 -and $envelope.command -ceq $Command -and $envelope.outcome -ceq $Outcome -and
            $envelope.exit_code -eq $ExitCode) `
        -Message "CLI scenario '$name' reported '$($envelope.command)' with outcome '$($envelope.outcome)' and exit code $($envelope.exit_code)."
    if ($ExitCode -eq 0) {
        Assert-Condition -Condition ($Run.Error.Length -eq 0) -Message "CLI scenario '$name' wrote to standard error on success."
    }
    else {
        $code = if ($null -ne $envelope.failure) { $envelope.failure.diagnostic_code } else { $null }
        Assert-Condition `
            -Condition ($Run.Error -ceq "briosa-cli: $Outcome ($code)`n" -or $Run.Error -ceq "briosa-cli: $Outcome ($code)`r`n") `
            -Message "CLI scenario '$name' did not write its one value-free standard error line."
    }
    Assert-Condition `
        -Condition (-not $Run.Error.Contains($requestMarker, [StringComparison]::Ordinal)) `
        -Message "CLI scenario '$name' wrote a request value to standard error."
    # No envelope member repeats a request value either: results come from the fake worker.
    Assert-Condition `
        -Condition (-not $Run.Output.Contains($requestMarker, [StringComparison]::Ordinal)) `
        -Message "CLI scenario '$name' repeated a request value in its envelope."
    if ($Command -eq "call" -or $null -ne $envelope.server) {
        Assert-Condition `
            -Condition ($null -ne $envelope.server -and $envelope.server.verified -eq $true -and
                $envelope.endpoint -ceq $endpoint) `
            -Message "CLI scenario '$name' did not verify the packaged server at its endpoint."
    }
    if ($Command -eq "call") {
        Assert-Condition `
            -Condition ((@($envelope.execution.PSObject.Properties.Name) -join ',') -ceq ($executionMembers -join ',')) `
            -Message "CLI scenario '$name' wrote execution members that differ."
    }
    $envelope
}

function Assert-Warning {
    param([Parameter(Mandatory)]$Envelope, [Parameter(Mandatory)][string]$Code, [Parameter(Mandatory)][string]$Name)

    Assert-Condition `
        -Condition (@($Envelope.warnings | ForEach-Object code) -ccontains $Code) `
        -Message "CLI scenario '$Name' lacks the warning '$Code'."
}

function Write-RequestFile {
    param([Parameter(Mandatory)][string]$Name, [Parameter(Mandatory)][string]$Json)

    $path = Join-Path $scenarioRoot "$Name.request.json"
    [IO.File]::WriteAllText($path, $Json, [Text.UTF8Encoding]::new($false))
    $path
}

function Start-Mcp {
    $process = [Diagnostics.Process]::Start((New-CliProcessStartInfo -Arguments @("mcp", "--endpoint", $endpoint) -WorkingDirectory $cliWorkingDirectory))
    [pscustomobject]@{
        Process = $process
        Errors = $process.StandardError.ReadToEndAsync()
        Lines = [Collections.Generic.List[string]]::new()
        PendingRead = $null
    }
}

function Read-McpLine {
    param([Parameter(Mandatory)]$Mcp)

    # One read at a time, kept across calls, and never waited for without a bound.
    if ($null -eq $Mcp.PendingRead) {
        $Mcp.PendingRead = $Mcp.Process.StandardOutput.ReadLineAsync()
    }
    if (-not $Mcp.PendingRead.Wait($mcpReadTimeoutSeconds * 1000)) {
        throw "The MCP server wrote no line within $mcpReadTimeoutSeconds seconds."
    }
    $line = $Mcp.PendingRead.Result
    $Mcp.PendingRead = $null
    if ($null -ne $line) {
        $Mcp.Lines.Add($line)
    }
    $line
}

function Invoke-Mcp {
    param(
        [Parameter(Mandatory)]$Mcp,
        [Parameter(Mandatory)][int]$Id,
        [Parameter(Mandatory)][string]$Method,
        [Parameter(Mandatory)]$Params
    )

    $request = [ordered]@{ jsonrpc = "2.0"; id = $Id; method = $Method; params = $Params } | ConvertTo-Json -Depth 20 -Compress
    $Mcp.Process.StandardInput.Write($request + "`n")
    $Mcp.Process.StandardInput.Flush()
    while ($true) {
        $line = Read-McpLine $Mcp
        if ($null -eq $line) { throw "The MCP server closed standard output before it answered request $Id ($Method)." }
        $message = $line | ConvertFrom-Json
        if ($null -ne $message.PSObject.Properties["id"] -and $message.id -eq $Id) {
            Assert-Condition `
                -Condition ($null -ne $message.PSObject.Properties["result"] -and $null -eq $message.PSObject.Properties["error"]) `
                -Message "The MCP server answered request $Id ($Method) with an error."
            return $message.result
        }
    }
}

function Send-McpNotification {
    param([Parameter(Mandatory)]$Mcp, [Parameter(Mandatory)][string]$Method)

    $notification = [ordered]@{ jsonrpc = "2.0"; method = $Method } | ConvertTo-Json -Compress
    $Mcp.Process.StandardInput.Write($notification + "`n")
    $Mcp.Process.StandardInput.Flush()
}

function Invoke-McpTool {
    param(
        [Parameter(Mandatory)]$Mcp,
        [Parameter(Mandatory)][int]$Id,
        [Parameter(Mandatory)][string]$Tool,
        [Parameter(Mandatory)]$Arguments,
        [Parameter(Mandatory)][string]$Outcome,
        [Parameter(Mandatory)][bool]$IsError
    )

    $result = Invoke-Mcp $Mcp $Id "tools/call" ([ordered]@{ name = $Tool; arguments = $Arguments })
    $structured = $result.structuredContent
    Assert-Condition `
        -Condition ($result.isError -eq $IsError -and $structured.outcome -ceq $Outcome -and $structured.mcp.tool -ceq $Tool -and
            $structured.mcp.is_error -eq $IsError -and $null -eq $structured.PSObject.Properties["exit_code"]) `
        -Message "The MCP tool call $Id ($Tool) reported outcome '$($structured.outcome)' with isError $($result.isError)."
    $texts = @($result.content | Where-Object type -ceq "text" | ForEach-Object text)
    Assert-Condition `
        -Condition ($texts.Count -eq 2 -and $texts[0] -ceq $structured.mcp.notice -and ($texts[1] | ConvertFrom-Json).outcome -ceq $Outcome) `
        -Message "The MCP tool call $Id ($Tool) did not carry its notice and envelope as text."
    foreach ($text in @($structured.mcp.notice) + $texts[0]) {
        Assert-Condition `
            -Condition (-not $text.Contains($requestMarker, [StringComparison]::Ordinal)) `
            -Message "The MCP tool call $Id ($Tool) repeated a request value in its notice."
    }
    $structured
}

function Stop-Mcp {
    param([Parameter(Mandatory)]$Mcp)

    # Closing standard input ends the server, which then exits 0. Every remaining line
    # it writes is read and checked with the rest.
    $Mcp.Process.StandardInput.Close()
    while ($null -ne (Read-McpLine $Mcp)) { }
    if (-not $Mcp.Process.WaitForExit(30000)) {
        $Mcp.Process.Kill($true)
        throw "The MCP server did not exit within 30 seconds after standard input closed."
    }
    $Mcp.Process.WaitForExit()
    $exitCode = $Mcp.Process.ExitCode
    $errors = $Mcp.Errors.GetAwaiter().GetResult()
    $Mcp.Process.Dispose()
    [IO.File]::WriteAllLines((Join-Path $logRoot "mcp.stdout.txt"), $Mcp.Lines)
    [IO.File]::WriteAllText((Join-Path $logRoot "mcp.stderr.txt"), $errors)
    [pscustomobject]@{ ExitCode = $exitCode; Error = $errors }
}

function Assert-JsonRpcOnly {
    param([Parameter(Mandatory)][AllowEmptyCollection()][Collections.Generic.List[string]]$Lines)

    # Standard output carried JSON-RPC 2.0 messages only, one object per line.
    foreach ($line in $Lines) {
        Assert-Condition -Condition ($line.Length -gt 0 -and $line[0] -eq '{' -and $line[0] -ne [char]0xFEFF) -Message "The MCP server wrote a line that is not a JSON object."
        $message = $line | ConvertFrom-Json
        Assert-Condition -Condition ($message.jsonrpc -ceq "2.0") -Message "The MCP server wrote a line that is not JSON-RPC 2.0."
        Assert-Condition `
            -Condition (-not $line.Contains($requestMarker, [StringComparison]::Ordinal)) `
            -Message "The MCP server repeated a request value in a result."
    }
}

function Save-ScenarioDiagnostics {
    param([Parameter(Mandatory)][string]$Session, [Parameter(Mandatory)][string]$Failure)

    $destination = Join-Path $diagnosticsRoot $Session
    [IO.Directory]::CreateDirectory($destination) | Out-Null
    foreach ($item in @(Get-ChildItem -LiteralPath $scenarioRoot -Force)) {
        if ($item.Name -ne "fake-spatial-analyzer") {
            Copy-Item -LiteralPath $item.FullName -Destination $destination -Recurse -Force
        }
    }
    [IO.File]::WriteAllText((Join-Path $destination "failure.txt"), $Failure)
    Write-Host "Saved diagnostics for CLI scenario session '$Session' to '$destination'."
}

function Invoke-InspectionScenarios {
    # status; ops categories, search, describe; a read-only call; a call refused for its
    # tier; a call that the CLI's read-only restriction denies on the server.
    $run = Invoke-Cli "status" @("status", "--endpoint", $endpoint)
    $status = Read-Envelope $run "status" "succeeded" 0
    Assert-Condition `
        -Condition ($status.data.call_available -eq $true -and $status.data.admission_profile -ceq "standard" -and
            $status.server.execution_supported -eq $true -and $status.server.spatial_analyzer_target -ceq $targetVersion) `
        -Message "status did not report the packaged server as usable for call."
    Write-Host "Passed CLI scenario: status ($($run.Milliseconds) ms)"

    $run = Invoke-Cli "ops-categories" @("ops", "categories", "--endpoint", $endpoint)
    $categories = Read-Envelope $run "ops categories" "succeeded" 0
    $operationCount = (@($categories.data.categories) | Measure-Object -Property operations -Sum).Sum
    Assert-Condition `
        -Condition ($operationCount -gt 0 -and @($categories.data.categories | ForEach-Object category) -ccontains "utility_operations") `
        -Message "ops categories did not list the packaged server's categories."
    Write-Host "Passed CLI scenario: ops categories, $operationCount operations ($($run.Milliseconds) ms)"

    $run = Invoke-Cli "ops-search" @("ops", "search", "--query", "working_frame", "--endpoint", $endpoint)
    $search = Read-Envelope $run "ops search" "succeeded" 0
    $found = @($search.data.operations | Where-Object operation_id -ceq $readOperation)
    Assert-Condition `
        -Condition ($found.Count -eq 1 -and $found[0].tier -ceq "read_only" -and $search.data.total_matches -ge 1) `
        -Message "ops search did not find $readOperation in the read-only tier."
    Write-Host "Passed CLI scenario: ops search, $($search.data.total_matches) matches ($($run.Milliseconds) ms)"

    $run = Invoke-Cli "ops-describe" @("ops", "describe", $readOperation, "--endpoint", $endpoint)
    $describe = Read-Envelope $run "ops describe" "succeeded" 0
    Assert-Condition `
        -Condition ($describe.data.operation.operation_id -ceq $readOperation -and $describe.data.operation.served_by_call -eq $true -and
            $describe.data.request_message -ceq "briosa.GetWorkingFramePropertiesRequest" -and
            -not [string]::IsNullOrWhiteSpace($describe.data.requiredness) -and $null -ne $describe.data.request_schema) `
        -Message "ops describe did not describe $readOperation with its schema and requiredness statement."
    Write-Host "Passed CLI scenario: ops describe ($($run.Milliseconds) ms)"

    $run = Invoke-Cli "call-read" @("call", $readOperation, "--json", "{}", "--endpoint", $endpoint)
    $call = Read-Envelope $run "call" "succeeded" 0
    Assert-Condition `
        -Condition ($call.execution.request_sent -eq $true -and $call.execution.caller_restriction -ceq $callerRestriction -and
            $call.execution.disposition -ceq "EXECUTION_DISPOSITION_COMPLETED" -and $call.execution.disposition_source -ceq "grpc_ok" -and
            $call.execution.completion_evidence -ceq "available" -and
            $call.execution.mp_execution.state -ceq "MP_EXECUTION_STATE_SUCCEEDED" -and $call.execution.mp_execution.mp_result_code -eq 2 -and
            $call.transport.status -ceq "OK" -and $null -eq $call.failure -and
            $call.data.result_delivery -ceq "inline" -and $null -ne $call.data.result -and $call.data.operation.tier -ceq "read_only") `
        -Message "A read-only call did not succeed inline with MP code 2."
    Write-Host "Passed CLI scenario: read-only call ($($run.Milliseconds) ms)"

    $run = Invoke-Cli "call-tier" @("call", $restrictedOperation, "--json", "{}", "--endpoint", $endpoint)
    $tier = Read-Envelope $run "call" "rejected_locally" 3
    Assert-Condition `
        -Condition ($tier.failure.source -ceq "cli" -and $tier.failure.diagnostic_code -ceq "operation-tier-not-served" -and
            $tier.execution.request_sent -eq $false -and $tier.execution.disposition -ceq "EXECUTION_DISPOSITION_NOT_STARTED" -and
            $tier.execution.disposition_source -ceq "cli" -and $tier.data.operation.tier -ceq "read_only_restricted") `
        -Message "A call outside the read-only tier was not refused before its MP request."
    Write-Host "Passed CLI scenario: call refused for its tier ($($run.Milliseconds) ms)"

    # The server's configuration admits operator UI; the CLI's restriction denies it.
    $request = Write-RequestFile "call-restricted" (([ordered]@{
                object_name_list = @([ordered]@{ collection_name = $requestMarker; object_name = $requestMarker; object_type = "OBJECT_TYPE_POINT_GROUP" })
                show_results_dialog = $true
            }) | ConvertTo-Json -Depth 5 -Compress)
    $run = Invoke-Cli "call-restricted" @("call", $optionOperation, "--input", $request, "--endpoint", $endpoint)
    $denied = Read-Envelope $run "call" "not_started" 6
    Assert-Condition `
        -Condition ($denied.failure.source -ceq "server" -and $denied.failure.kind -ceq "OPERATION_FAILURE_KIND_POLICY_DENIED" -and
            $denied.failure.diagnostic_code -ceq "caller-restriction-option-denied" -and
            $denied.failure.policy_denial.rule -ceq "POLICY_DENIAL_RULE_CALLER_FLAG" -and
            $denied.failure.policy_denial.caller_denied_flag -ceq "interactive_ui" -and
            $denied.failure.policy_denial.request_option_field -ceq "show_results_dialog" -and
            $denied.execution.request_sent -eq $true -and $denied.execution.disposition -ceq "EXECUTION_DISPOSITION_NOT_STARTED" -and
            $denied.execution.disposition_source -ceq "operation_error" -and $denied.transport.status -ceq "PERMISSION_DENIED") `
        -Message "The read-only restriction did not deny a request that opens operator UI."
    Assert-Warning $denied "caller-restriction-denied" "call-restricted"
    Write-Host "Passed CLI scenario: call denied by the read-only restriction ($($run.Milliseconds) ms)"
}

function Invoke-McpScenarios {
    # initialize, tools/list, briosa_status, a briosa_query that succeeds, two that are
    # refused, and arguments that break a tool's schema, over stdio.
    $stopwatch = [Diagnostics.Stopwatch]::StartNew()
    $mcp = Start-Mcp
    try {
        $initialize = Invoke-Mcp $mcp 1 "initialize" ([ordered]@{
                protocolVersion = "2025-11-25"
                capabilities = [ordered]@{}
                clientInfo = [ordered]@{ name = "briosa-cli-scenarios"; version = "1.0.0" }
            })
        Assert-Condition `
            -Condition ($initialize.protocolVersion -ceq "2025-11-25" -and $null -ne $initialize.capabilities.tools -and
                -not [string]::IsNullOrWhiteSpace($initialize.instructions)) `
            -Message "The MCP server did not complete initialize."
        Send-McpNotification $mcp "notifications/initialized"

        $tools = Invoke-Mcp $mcp 2 "tools/list" ([ordered]@{})
        $names = @($tools.tools | ForEach-Object name)
        Assert-Condition `
            -Condition (($names | Sort-Object -CaseSensitive) -join ',' -ceq (($mcpTools | Sort-Object -CaseSensitive) -join ',') -and
                @($tools.tools | Where-Object { $_.annotations.readOnlyHint -ne $true }).Count -eq 0) `
            -Message "The MCP server did not list exactly its five read-only tools."

        $status = Invoke-McpTool $mcp 3 "briosa_status" ([ordered]@{}) "succeeded" $false
        Assert-Condition `
            -Condition ($status.mcp.session.state -ceq "attached" -and $status.mcp.do_not_retry -eq $false -and
                $status.mcp.session.endpoint -ceq $endpoint -and $status.server.verified -eq $true) `
            -Message "briosa_status did not attach to the packaged server."

        # The inspection workflow docs/operations/briosa-mcp.md describes: status, search,
        # describe, query.
        $search = Invoke-McpTool $mcp 8 "briosa_search_operations" ([ordered]@{ query = "working_frame" }) "succeeded" $false
        $found = @($search.data.operations | Where-Object operation_id -ceq $readOperation)
        Assert-Condition `
            -Condition ($found.Count -eq 1 -and $found[0].tier -ceq "read_only" -and $search.data.limit -eq 10) `
            -Message "briosa_search_operations did not find $readOperation in the read-only tier."
        $describe = Invoke-McpTool $mcp 9 "briosa_describe_operation" ([ordered]@{ operation_id = $readOperation }) "succeeded" $false
        Assert-Condition `
            -Condition ($describe.data.operation.operation_id -ceq $readOperation -and $null -ne $describe.data.request_schema -and
                -not [string]::IsNullOrWhiteSpace($describe.data.requiredness)) `
            -Message "briosa_describe_operation did not describe $readOperation."

        $query = Invoke-McpTool $mcp 4 "briosa_query" ([ordered]@{ operation_id = $readOperation; request = [ordered]@{} }) "succeeded" $false
        Assert-Condition `
            -Condition ($query.execution.request_sent -eq $true -and $query.execution.caller_restriction -ceq $callerRestriction -and
                $query.execution.disposition -ceq "EXECUTION_DISPOSITION_COMPLETED" -and $query.mcp.do_not_retry -eq $false -and
                $query.data.result_delivery -ceq "inline" -and $query.data.inline_cap_bytes -eq 16384 -and
                $query.mcp.notice.StartsWith("Completed:", [StringComparison]::Ordinal)) `
            -Message "briosa_query did not run a read-only operation."

        $denied = Invoke-McpTool $mcp 5 "briosa_query" ([ordered]@{
                operation_id = $optionOperation
                request = [ordered]@{
                    object_name_list = @([ordered]@{ collection_name = $requestMarker; object_name = $requestMarker; object_type = "OBJECT_TYPE_POINT_GROUP" })
                    show_results_dialog = $true
                }
            }) "not_started" $true
        Assert-Condition `
            -Condition ($denied.failure.policy_denial.rule -ceq "POLICY_DENIAL_RULE_CALLER_FLAG" -and
                $denied.execution.request_sent -eq $true -and $denied.mcp.do_not_retry -eq $false -and
                $denied.mcp.notice.StartsWith("Nothing ran:", [StringComparison]::Ordinal)) `
            -Message "briosa_query was not denied by the read-only restriction."

        $tier = Invoke-McpTool $mcp 6 "briosa_query" ([ordered]@{ operation_id = $restrictedOperation; request = [ordered]@{} }) "rejected_locally" $true
        Assert-Condition `
            -Condition ($tier.failure.diagnostic_code -ceq "operation-tier-not-served" -and $tier.execution.request_sent -eq $false -and
                $tier.mcp.do_not_retry -eq $false -and $tier.mcp.session.state -ceq "attached") `
            -Message "briosa_query was not refused for its tier."

        $invalid = Invoke-McpTool $mcp 7 "briosa_search_operations" ([ordered]@{ limit = 99 }) "usage_error" $true
        Assert-Condition `
            -Condition ($invalid.failure.diagnostic_code -ceq "tool-arguments-invalid" -and $invalid.mcp.argument_error.argument -ceq "limit" -and
                $invalid.mcp.argument_error.rule -ceq "range" -and $invalid.mcp.do_not_retry -eq $false -and
                $invalid.mcp.session.state -ceq "attached") `
            -Message "Arguments outside briosa_search_operations' schema were not answered with mcp.argument_error."
    }
    finally {
        $stopped = Stop-Mcp $mcp
    }

    Assert-Condition -Condition ($stopped.ExitCode -eq 0) -Message "The MCP server exited with $($stopped.ExitCode) after standard input closed."
    Assert-JsonRpcOnly $mcp.Lines
    $errorLines = @($stopped.Error -split "\r?\n" | Where-Object { $_.Length -gt 0 })
    Assert-Condition `
        -Condition (@($errorLines | Where-Object { -not $_.StartsWith("briosa-cli mcp: ", [StringComparison]::Ordinal) }).Count -eq 0 -and
            $errorLines -ccontains "briosa-cli mcp: attached" -and
            $errorLines -ccontains "briosa-cli mcp: briosa_query: not_started (caller-restriction-option-denied)" -and
            $errorLines -ccontains "briosa-cli mcp: briosa_query: rejected_locally (operation-tier-not-served)" -and
            $errorLines -ccontains "briosa-cli mcp: briosa_search_operations: usage_error (tool-arguments-invalid)") `
        -Message "The MCP server's standard error lines differ from its value-free session and outcome lines."
    Assert-Condition `
        -Condition (-not $stopped.Error.Contains($requestMarker, [StringComparison]::Ordinal)) `
        -Message "The MCP server wrote a request value to standard error."
    Write-Host "Passed MCP scenarios: initialize, tools/list, briosa_status, briosa_search_operations, briosa_describe_operation, briosa_query succeeded, denied and refused, schema-invalid arguments ($($stopwatch.ElapsedMilliseconds) ms)"
}

function Invoke-SpillScenario {
    # A result over the 65,536-byte inline cap is written in full to a new file in the
    # per-user spill directory, which the CLI always uses; the envelope names it.
    $run = Invoke-Cli "call-spill" @("call", $spillOperation, "--json", "{}", "--endpoint", $endpoint)
    $call = Read-Envelope $run "call" "succeeded" 0
    $file = $call.data.result_file
    Assert-Condition `
        -Condition ($call.data.result_delivery -ceq "file" -and $null -eq $call.data.result -and $null -ne $file -and
            $file.reason -ceq "inline_cap_exceeded" -and $file.verification -ceq "matched" -and @($file.other_files).Count -eq 0 -and
            $call.data.result_json_bytes -gt $call.data.inline_cap_bytes -and $null -eq $call.data.result_delivery_error -and
            $null -ne $call.data.result_summary) `
        -Message "A result over the inline cap was not spilled to a matched file."
    Assert-Warning $call "result-spilled" "call-spill"
    $path = [IO.Path]::GetFullPath([string]$file.path)
    Assert-Condition `
        -Condition ($path.StartsWith($spillDirectory + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -and
            [IO.Path]::GetFileName($path) -match ('^[0-9]{8}T[0-9]{9}Z-' + [regex]::Escape($spillOperation.Replace('.', '-')) + '-[0-9a-f]+\.json$')) `
        -Message "The spill file is not a file of this call in the per-user spill directory."
    $script:spillFile = $path
    $bytes = [IO.File]::ReadAllBytes($path)
    Assert-Condition `
        -Condition ($bytes.Length -eq $file.bytes -and
            [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)).ToLowerInvariant() -ceq $file.sha256) `
        -Message "The spill file's size or SHA-256 differs from the envelope."
    Assert-Condition `
        -Condition ((@($call.data.result_summary.fields | ForEach-Object name) -join ',') -ceq "directory") `
        -Message "The spill's summary does not name the result's one field."
    $result = [Text.Encoding]::UTF8.GetString($bytes) | ConvertFrom-Json
    $directory = [string]$result.directory
    Assert-Condition `
        -Condition ($directory.Length -eq $largeResult.utf8_length -and
            [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($directory))).ToLowerInvariant() -ceq $largeResult.sha256) `
        -Message "The spill file does not hold the large result the fake worker returned."
    Write-Host "Passed CLI scenario: $($file.bytes)-byte result spilled to a matched file ($($run.Milliseconds) ms)"
}

if (-not (Test-Path -LiteralPath $resolvedPackage -PathType Leaf)) {
    throw "The package archive does not exist."
}
$largeResultContract = @((Get-Content -LiteralPath (Join-Path $repositoryRoot "conformance\client\v1\scenarios.json") -Raw |
        ConvertFrom-Json).optional_scenarios | Where-Object { $_.id -eq "large-result" })
if ($largeResultContract.Count -ne 1) {
    throw "The conformance contract does not define the large-result scenario."
}
$largeResult = $largeResultContract[0].expected_working_directory

# The CLI writes a spill file below the known folder %LOCALAPPDATA%, which no setting
# redirects. The scenario removes the one file it checked, and the directories it
# created if they are then empty.
$spillBase = [Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)
$spillDirectory = [IO.Path]::GetFullPath((Join-Path $spillBase "Briosa\cli\$targetVersion\results"))
$spillDirectories = @(
    (Join-Path $spillBase "Briosa"),
    (Join-Path $spillBase "Briosa\cli"),
    (Join-Path $spillBase "Briosa\cli\$targetVersion"),
    $spillDirectory)
$createdSpillDirectories = @($spillDirectories | Where-Object { -not (Test-Path -LiteralPath $_) })
$spillFile = $null

[IO.Directory]::CreateDirectory($temporaryRoot) | Out-Null
try {
    if (-not $NoBuild) {
        Invoke-DotNet @("restore", $lifecycleClientProject, "--locked-mode")
        Invoke-DotNet @("restore", $smokeWorkerProject, "--locked-mode")
        Invoke-DotNet @("build", $lifecycleClientProject, "-c", $Configuration, "--no-restore")
        Invoke-DotNet @("build", $smokeWorkerProject, "-c", $Configuration, "--no-restore")
    }
    if (-not (Test-Path -LiteralPath $lifecycleClientDll -PathType Leaf) -or
        -not (Test-Path -LiteralPath $smokeWorkerExe -PathType Leaf)) {
        throw "The lifecycle client and the smoke worker must be built before running CLI scenarios."
    }

    Expand-Archive -LiteralPath $resolvedPackage -DestinationPath $extractRoot
    $packageDirectories = @(Get-ChildItem -LiteralPath $extractRoot -Directory)
    if ($packageDirectories.Count -ne 1) {
        throw "The package archive must contain exactly one top-level directory."
    }
    $packageRoot = $packageDirectories[0].FullName
    $serverExecutable = Join-Path $packageRoot "Briosa.Server.exe"
    $cliExecutable = Join-Path $packageRoot "Briosa.Cli.exe"
    foreach ($required in @($serverExecutable, $cliExecutable)) {
        if (-not (Test-Path -LiteralPath $required -PathType Leaf)) {
            throw "The package does not contain $([IO.Path]::GetFileName($required))."
        }
    }

    foreach ($session in @(
            [pscustomobject]@{ Name = "inspection"; Worker = "ready"; AllowInteractiveUi = $true; Run = { Invoke-InspectionScenarios; Invoke-McpScenarios } },
            [pscustomobject]@{ Name = "spill"; Worker = "large-result"; AllowInteractiveUi = $false; Run = { Invoke-SpillScenario } })) {
        $serverProcess = $null
        $serverStartTime = $null
        $fakeApplication = $null
        $fakeApplicationStartTime = $null
        $sessionFailure = $null
        $scenarioRoot = Join-Path $temporaryRoot $session.Name
        $logRoot = Join-Path $scenarioRoot "output"
        $cliWorkingDirectory = Join-Path $scenarioRoot "cli-cwd"
        $fakeApplicationRoot = Join-Path $scenarioRoot "fake-spatial-analyzer"
        $fakeApplicationExecutable = Join-Path $fakeApplicationRoot "Spatial Analyzer64.exe"
        foreach ($directory in @($scenarioRoot, $logRoot, $cliWorkingDirectory, $fakeApplicationRoot)) {
            [IO.Directory]::CreateDirectory($directory) | Out-Null
        }
        try {
            foreach ($file in @("Briosa.SmokeWorker.dll", "Briosa.SmokeWorker.deps.json", "Briosa.SmokeWorker.runtimeconfig.json", "Briosa.Worker.Control.dll")) {
                Copy-Item -LiteralPath (Join-Path $smokeWorkerOutput $file) -Destination $fakeApplicationRoot
            }
            Copy-Item -LiteralPath $smokeWorkerExe -Destination $fakeApplicationExecutable
            $port = Get-AvailablePort
            $endpoint = "http://127.0.0.1:$port"
            $fakeApplication = Start-Process -FilePath $fakeApplicationExecutable -ArgumentList @("--hold") `
                -WorkingDirectory $fakeApplicationRoot -WindowStyle Hidden -PassThru
            $fakeApplicationStartTime = $fakeApplication.StartTime
            $serverArguments = @{
                ServerExecutable = $serverExecutable
                WorkingDirectory = $packageRoot
                WorkerScenario = $session.Worker
                Port = $port
                StandardOutput = Join-Path $scenarioRoot "server.stdout.log"
                StandardError = Join-Path $scenarioRoot "server.stderr.log"
                SpatialAnalyzerExecutable = $fakeApplicationExecutable
                LogDirectory = Join-Path $scenarioRoot "server-logs"
                AllowInteractiveUi = $session.AllowInteractiveUi
            }
            $serverProcess = Start-ScenarioServer @serverArguments
            $serverStartTime = $serverProcess.StartTime
            if (-not (Wait-ForListener -Process $serverProcess -Port $port)) {
                throw "The packaged server did not listen for CLI scenario session '$($session.Name)'."
            }

            # The CLI attaches only; a lifecycle client starts and connects the fake SDK first.
            $lifecycleOutput = @(& dotnet $lifecycleClientDll --address $endpoint --scenario external-connect `
                    --timeout-seconds $lifecycleTimeoutSeconds 2>&1 | ForEach-Object { [string]$_ })
            $lifecycleExitCode = $LASTEXITCODE
            Set-Content -LiteralPath (Join-Path $logRoot "lifecycle-client.log") -Value $lifecycleOutput -Encoding utf8
            if ($lifecycleExitCode -ne 0) {
                throw "Lifecycle setup failed for CLI scenario session '$($session.Name)'."
            }

            & $session.Run

            if ($fakeApplication.HasExited) {
                throw "The CLI scenarios terminated the externally owned fake application in session '$($session.Name)'."
            }
        }
        catch {
            $sessionFailure = $_
        }
        finally {
            $survivors = [Collections.Generic.List[string]]::new()
            foreach ($owned in @(
                    @{ Process = $serverProcess; StartTime = $serverStartTime },
                    @{ Process = $fakeApplication; StartTime = $fakeApplicationStartTime })) {
                try {
                    foreach ($survivor in @(Stop-ScenarioProcess @owned)) {
                        $survivors.Add([string]$survivor)
                    }
                }
                catch {
                    $survivors.Add("cleanup of process $($owned.Process.Id) failed: $_")
                }
            }
        }

        if ($null -eq $sessionFailure -and $survivors.Count -gt 0) {
            $sessionFailure = "Processes started for CLI scenario session '$($session.Name)' did not stop: $($survivors -join '; ')."
        }
        if ($null -ne $sessionFailure) {
            Save-ScenarioDiagnostics -Session $session.Name -Failure "$sessionFailure"
            throw $sessionFailure
        }
    }

    Write-Host "All packaged CLI and MCP scenarios passed without SpatialAnalyzer."
}
finally {
    if ($null -ne $spillFile -and (Test-Path -LiteralPath $spillFile -PathType Leaf)) {
        Remove-Item -LiteralPath $spillFile -Force
    }
    [array]::Reverse($createdSpillDirectories)
    foreach ($directory in $createdSpillDirectories) {
        # Only a directory this run created, and only while it is empty.
        if ((Test-Path -LiteralPath $directory -PathType Container) -and
            @(Get-ChildItem -LiteralPath $directory -Force).Count -eq 0) {
            Remove-Item -LiteralPath $directory -Force
        }
    }
    $resolvedTemporaryRoot = [IO.Path]::GetFullPath($temporaryRoot)
    if ($resolvedTemporaryRoot.StartsWith($temporaryBase, [StringComparison]::OrdinalIgnoreCase) -and
        (Test-Path -LiteralPath $resolvedTemporaryRoot)) {
        Remove-Item -LiteralPath $resolvedTemporaryRoot -Recurse -Force
    }
}
