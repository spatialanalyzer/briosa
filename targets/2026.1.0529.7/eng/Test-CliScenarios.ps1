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

# Runs the packaged Briosa.Cli.exe, as a command line and as a stdio MCP server (#445):
# against the packaged server with the fake application and worker that
# Test-ClientScenarios.ps1 uses, and, through the PackagedCliTests class, against the
# test fake server for what only a controllable server can produce. Nothing here starts,
# attaches to, or needs SpatialAnalyzer.
#
# The run's temporary directory is created new and held open until cleanup, which
# deletes it only while its path still names it. Every packaged CLI and MCP process, the
# PackagedCliTests cases' included, runs with a profile this run created below it:
# Windows expands a process's Local AppData folder from USERPROFILE in its own
# environment, so setting it for the child moves
# Environment.GetFolderPath(LocalApplicationData), and with it the CLI's result files,
# into that profile. The script checks that redirection for each profile before any call
# that can write a result file and refuses to continue without it, checks that every
# result file the CLI names is a new file in that profile, and checks that the real
# per-user results directory is unchanged at the end. Every process wait, every read of
# a child's output, and every write to the MCP server has a deadline.

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "HarnessServer.ps1")

if (-not $IsWindows -or -not [Environment]::Is64BitProcess) {
    throw "CLI scenarios require 64-bit Windows."
}

$repositoryRoot = Split-Path -Parent $PSScriptRoot
$targetVersion = "2026.1.0529.7"
$resolvedPackage = [IO.Path]::GetFullPath($PackagePath, $repositoryRoot)
$lifecycleClientProject = Join-Path $repositoryRoot "tools\Briosa.LifecycleClient\Briosa.LifecycleClient.csproj"
$smokeWorkerProject = Join-Path $repositoryRoot "tests\Briosa.SmokeWorker\Briosa.SmokeWorker.csproj"
$cliTestsProject = Join-Path $repositoryRoot "tests\Briosa.Cli.Tests\Briosa.Cli.Tests.csproj"
$lifecycleClientDll = Join-Path $repositoryRoot "tools\Briosa.LifecycleClient\bin\$Configuration\net10.0\Briosa.LifecycleClient.dll"
$smokeWorkerExe = Join-Path $repositoryRoot "tests\Briosa.SmokeWorker\bin\$Configuration\net10.0-windows\Briosa.SmokeWorker.exe"
$smokeWorkerOutput = Split-Path -Parent $smokeWorkerExe
$temporaryBase = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$temporaryRoot = Join-Path $temporaryBase "briosa-cli-scenarios-$([Guid]::NewGuid().ToString('N'))"
$extractRoot = Join-Path $temporaryRoot "package"
$profilesRoot = Join-Path $temporaryRoot "profiles"
$harnessRoot = Join-Path $temporaryRoot "harness"
$diagnosticsRoot = Join-Path ([IO.Path]::GetFullPath($DiagnosticsDirectory, $repositoryRoot)) `
    ("{0:yyyyMMddTHHmmss}Z-{1}" -f [DateTime]::UtcNow, [Guid]::NewGuid().ToString('N').Substring(0, 8))
# One CLI command, or one MCP request, against a ready fake server takes well under a
# second; the bounds leave room for a cold start on a loaded runner.
$commandTimeoutSeconds = 60
$mcpRequestTimeoutSeconds = 60
$mcpShutdownTimeoutSeconds = 30
$drainTimeoutSeconds = 10
$lifecycleTimeoutSeconds = "30"
# Scenarios this machine cannot run, each named in the final summary.
$skippedScenarios = [Collections.Generic.List[string]]::new()
$callerRestriction = "profile=read-only; deny=interactive_ui"
# A value sent only inside request bodies. No envelope member, standard error line, or
# MCP message may repeat it.
$requestMarker = "cli-scenario-$([Guid]::NewGuid().ToString('N').Substring(0, 12))"
$envelopeMembers = @("envelope_version", "command", "outcome", "exit_code", "endpoint", "server", "transport",
    "failure", "execution", "data", "warnings", "guidance")
$mcpEnvelopeMembers = @("envelope_version", "command", "outcome", "endpoint", "server", "transport", "failure",
    "execution", "data", "warnings", "guidance", "mcp")
$mcpMembers = @("tool", "is_error", "do_not_retry", "notice", "argument_error", "session")
$executionMembers = @("request_sent", "caller_restriction", "disposition", "disposition_source", "completion_evidence",
    "recovery_guidance", "replay_guidance", "replay_safety", "worker_generation", "mp_execution")
$mcpTools = @("briosa_status", "briosa_list_categories", "briosa_search_operations", "briosa_describe_operation",
    "briosa_query", "briosa_lifecycle_status")
$sdkLifecycleTools = @("briosa_start_spatial_analyzer_sdk", "briosa_connect_to_spatial_analyzer",
    "briosa_reconnect_to_spatial_analyzer", "briosa_recover_spatial_analyzer_sdk", "briosa_stop_spatial_analyzer_sdk")
$applicationLifecycleTools = @("briosa_launch_spatial_analyzer", "briosa_close_owned_spatial_analyzer")
# The operations the scenarios use, by their reviewed tiers.
$readOperation = "utility_operations.get_working_frame_properties"
$readMethod = "/briosa.UtilityOperations/GetWorkingFrameProperties"
$restrictedOperation = "construction_operations.make_point_name_runtime_select"
$optionOperation = "analysis_operations.query_points_to_objects"
$optionMethod = "/briosa.AnalysisOperations/QueryPointsToObjects"
$validationOperation = "analysis_operations.get_ith_point_from_group"
$validationMethod = "/briosa.AnalysisOperations/GetIthPointFromGroup"
$spillOperation = "file_operations.get_working_directory"
$spillMethod = "/briosa.FileOperations/GetWorkingDirectory"
$discoveryMethod = "/briosa.DiscoveryService/ListCapabilities"
# What the fake worker's outputs make of the working frame, through the packaged server.
# The fake returns an object type of its own, so the operation's Frame fallback does not apply.
$expectedFrameJson = '{"frame_name":"scripted-output","collection_name":"scripted-output","working_frame":{"collection_name":"Collection","object_name":"Object","object_type":"OBJECT_TYPE_POINT_GROUP"}}'
# The fixed texts these scenarios depend on, as the CLI writes them.
$namedFieldGuidance = "The server rejected the request before running it. Correct the field named in " +
    "failure.request_validation, which is the first invalid field the server found, and send it again."
$validationNotice = "Nothing ran: the server rejected the request before running it. failure.request_validation " +
    "names the first invalid field the server found and the constraint it broke; correct that field before calling again."
# The packaged-executable tests (tests/Briosa.Cli.Tests/PackagedCliTests.cs), one entry per case.
$packagedTests = @(
    "ABrokenOrMissingErrorTrailerLeavesCompletionUnknown(trailer: `"undecodable`")",
    "ABrokenOrMissingErrorTrailerLeavesCompletionUnknown(trailer: `"missing`")",
    "AnEarlierServerReleaseIsRefusedAfterOneDiscoveryRead(version: `"0.8.0`", major: 1, revision: 0)",
    "AnEarlierServerReleaseIsRefusedAfterOneDiscoveryRead(version: `"0.9.2`", major: 2, revision: 0)",
    "AnEarlierServerReleaseIsRefusedAfterOneDiscoveryRead(version: `"0.10.0`", major: 3, revision: 0)",
    "AnEarlierServerReleaseIsRefusedAfterOneDiscoveryRead(version: `"0.10.2`", major: 3, revision: 2)",
    "AnEarlierServerReleaseIsRefusedAfterOneDiscoveryRead(version: `"0.13.1`", major: 3, revision: 3)",
    "AnEarlierServerReleaseIsRefusedAfterOneDiscoveryRead(version: `"0.14.0-dev.2`", major: 4, revision: 0)",
    "AServerFromTheFirstSupportedReleaseOnIsSentAnOperation(version: `"0.14.0`", revision: 1)",
    "AServerFromTheFirstSupportedReleaseOnIsSentAnOperation(version: `"0.14.1`", revision: 2)",
    "AServerFromTheFirstSupportedReleaseOnIsSentAnOperation(version: `"0.99.0`", revision: 4294967295)",
    "OnlyTheOptedInRelationshipReadsAcceptRefusedGetters",
    "HostileTextFromSpatialAnalyzerStaysData",
    "TheWorkingFrameIsDeliveredWholeThroughBothTransports",
    "ACancelledMcpQueryInvalidatesTheSessionAndOnlyReattachmentContinues")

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

# The run's own directory: created only when nothing has its name yet, and held open
# without sharing delete access from creation until cleanup, so that nothing can rename,
# move, replace or delete it meanwhile. Cleanup deletes it only while its path still
# names the directory the handle holds.
Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

public static class BriosaRunDirectory
{
    private const uint ListDirectory = 0x0001, ReadAttributes = 0x0080;
    private const uint ShareRead = 0x1, ShareWrite = 0x2, ShareDelete = 0x4;
    private const uint OpenExisting = 3, BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000;
    private const uint ReparsePointAttribute = 0x400;

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        public uint Attributes, CreatedLow, CreatedHigh, AccessedLow, AccessedHigh, WrittenLow, WrittenHigh;
        public uint VolumeSerial, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateDirectoryW(string path, IntPtr attributes);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool RemoveDirectoryW(string path);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr attributes,
        uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation information);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, [Out] char[] path, uint length, uint flags);

    public static SafeFileHandle Create(string path)
    {
        if (!CreateDirectoryW(path, IntPtr.Zero))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "The directory could not be created as a new directory.");
        }

        var handle = CreateFileW(path, ListDirectory | ReadAttributes, ShareRead | ShareWrite, IntPtr.Zero, OpenExisting,
            BackupSemantics | OpenReparsePoint, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            RemoveDirectoryW(path);
            throw new Win32Exception(error, "The new directory could not be held open.");
        }

        return handle;
    }

    // Whether the path still names the directory the handle holds, and not a link to it.
    public static bool Names(SafeFileHandle handle, string path)
    {
        FileInformation held, named;
        if (handle.IsInvalid || handle.IsClosed || !GetFileInformationByHandle(handle, out held))
        {
            return false;
        }

        using (var other = CreateFileW(path, ReadAttributes, ShareRead | ShareWrite | ShareDelete, IntPtr.Zero,
            OpenExisting, BackupSemantics | OpenReparsePoint, IntPtr.Zero))
        {
            if (other.IsInvalid || !GetFileInformationByHandle(other, out named))
            {
                return false;
            }
        }

        return held.VolumeSerial == named.VolumeSerial && held.IndexHigh == named.IndexHigh &&
            held.IndexLow == named.IndexLow && (named.Attributes & ReparsePointAttribute) == 0;
    }

    // The held directory's path as Windows reports it in final form (long names for short
    // ones, links followed), without the \\?\ prefix: the form in which the .NET host
    // measures its own executable's path.
    public static string FinalPath(SafeFileHandle handle)
    {
        var buffer = new char[32768];
        var length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0);
        if (length == 0 || length >= buffer.Length)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "The directory's final path could not be read.");
        }

        var path = new string(buffer, 0, (int)length);
        return path.StartsWith(@"\\?\UNC\", StringComparison.Ordinal) ? @"\\" + path.Substring(8)
            : path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path.Substring(4) : path;
    }
}
'@

function Remove-RunDirectory {
    param(
        [Parameter(Mandatory)][Microsoft.Win32.SafeHandles.SafeFileHandle]$Handle,
        [Parameter(Mandatory)][string]$Path
    )

    # Deletes a directory this run created and holds, only while its path still names it;
    # otherwise leaves whatever is there and returns false. The handle is released either
    # way. The directory itself is removed only once empty, so removing it cannot remove
    # anything else.
    try {
        if (-not [BriosaRunDirectory]::Names($Handle, $Path)) {
            return $false
        }
        foreach ($item in @(Get-ChildItem -LiteralPath $Path -Force)) {
            Remove-Item -LiteralPath $item.FullName -Recurse -Force
        }
    }
    finally {
        $Handle.Dispose()
    }
    [IO.Directory]::Delete($Path, $false)
    $true
}

# The server process helpers below mirror Test-ClientScenarios.ps1.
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

        # Check ownership before the harness connects to this port.
        $listeners = @(Get-NetTCPConnection -LocalAddress 127.0.0.1 -LocalPort $Port -State Listen -ErrorAction SilentlyContinue)
        if ($listeners.Count -gt 0) {
            if ($listeners.Count -ne 1 -or $listeners[0].OwningProcess -ne $Process.Id) {
                throw "The CLI scenario port does not belong to its packaged server."
            }

            return $true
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

function Start-ScenarioServer {
    param(
        [Parameter(Mandatory)][string]$ServerExecutable,
        [Parameter(Mandatory)][string]$WorkingDirectory,
        [Parameter(Mandatory)][string]$WorkerScenario,
        [Parameter(Mandatory)][int]$Port,
        [Parameter(Mandatory)][string]$StandardOutput,
        [Parameter(Mandatory)][string]$StandardError,
        [Parameter(Mandatory)][string]$SpatialAnalyzerExecutable,
        [Parameter(Mandatory)][string]$WorkerProofPath,
        [Parameter(Mandatory)][string]$SettingsRoot,
        [Parameter(Mandatory)][string]$LogDirectory,
        [string]$WorkerStatePath,
        [string]$WorkerExitSignalPath,
        [switch]$OmitConnectedAttestation,
        [switch]$AuditLifecycleReads,
        [switch]$AllowInteractiveUi
    )

    $useAttestation = $WorkerScenario -cnotin @("runtime-verified-match", "runtime-verified-mismatch")
    $useConnectedAttestation = -not $OmitConnectedAttestation -and $WorkerScenario -cne "runtime-verified-match"
    $environmentValues = [ordered]@{


        "BRIOSA_TEST_WORKER_SCENARIO" = $WorkerScenario
        "BRIOSA_TEST_WORKER_PROOF_PATH" = $WorkerProofPath
        "BRIOSA_TEST_WORKER_STATE_PATH" = $(if ($WorkerStatePath) { $WorkerStatePath })
        "BRIOSA_TEST_WORKER_EXIT_SIGNAL_PATH" = $(if ($WorkerExitSignalPath) { $WorkerExitSignalPath })
        "Briosa__Worker__ExecutionWatchdogTimeout" = $(if ($WorkerScenario -ceq "hang-first-execute") { "00:00:05" })
        # A server whose own configuration admits operator UI: the CLI's read-only
        # restriction must still deny a request that opens it (caller-restriction scenario).
        "Briosa__Security__Operations__Flags__interactive_ui" = $(if ($AllowInteractiveUi) { "allow" } else { $null })
        "Briosa__SpatialAnalyzer__Identity__ActivatedSdk__OperatorAttestation__Version" = $(if ($useAttestation) { $targetVersion })
        "Briosa__SpatialAnalyzer__Identity__ActivatedSdk__OperatorAttestation__Reference" = $(if ($useAttestation) { "portable-fake-worker" })
        "Briosa__SpatialAnalyzer__Identity__ConnectedSpatialAnalyzer__OperatorAttestation__Version" = $(if ($useConnectedAttestation) { $targetVersion })
        "Briosa__SpatialAnalyzer__Identity__ConnectedSpatialAnalyzer__OperatorAttestation__Reference" = $(if ($useConnectedAttestation) { "portable-fake-worker" })
        "Briosa__Logging__File__Directory" = $LogDirectory
        "Logging__LogLevel__Briosa.Server.Services.UnaryCallAuditInterceptor" = $(if ($AuditLifecycleReads) { "Debug" })
    }
    $processArguments = @{
        FilePath = $ServerExecutable
        ArgumentList = @("--Briosa:Endpoint:Port=$Port", "--Briosa:Desktop:Mode=Disabled")
        WorkingDirectory = $WorkingDirectory
        WindowStyle = "Hidden"
        RedirectStandardOutput = $StandardOutput
        RedirectStandardError = $StandardError
        PassThru = $true
    }
    return Start-HarnessServer $processArguments $environmentValues $smokeWorkerExe $SpatialAnalyzerExecutable $SettingsRoot
}

# --- Run-owned profiles -------------------------------------------------------------

function Set-CliEnvironment {
    param(
        [Parameter(Mandatory)][Diagnostics.ProcessStartInfo]$StartInfo,
        [Parameter(Mandatory)][string]$CliProfile,
        # Only for the harness's own check that the probe refuses an unredirected child.
        [switch]$WithoutRedirect
    )

    # Windows expands the Local AppData known folder from USERPROFILE in the process's own
    # environment (LOCALAPPDATA alone does not move it), so a child started with this
    # environment resolves GetFolderPath(LocalApplicationData) inside the profile.
    if (-not $WithoutRedirect) {
        $StartInfo.Environment["USERPROFILE"] = $CliProfile
    }
    $StartInfo.Environment["LOCALAPPDATA"] = Join-Path $CliProfile "AppData\Local"
    # The package's own runtime runs the CLI, whatever .NET this machine has.
    foreach ($variable in @("DOTNET_ROOT", "DOTNET_ROOT_X64", "DOTNET_ROOT(x86)")) {
        [void]$StartInfo.Environment.Remove($variable)
    }
}

function Get-ProfileResults {
    param([Parameter(Mandatory)][string]$CliProfile)

    [IO.Path]::GetFullPath((Join-Path $CliProfile "AppData\Local\Briosa\cli\$targetVersion\results"))
}

function Assert-CliProfile {
    param([Parameter(Mandatory)][string]$CliProfile, [switch]$WithoutRedirect)

    # Before any call that can write a result file: a new .NET process started with the
    # CLI's environment must resolve LocalApplicationData inside this run's profile. If it
    # does not (for example, when an administrator pinned Local AppData to a fixed path),
    # the CLI could write to the real per-user results directory, so the run stops here.
    $startInfo = [Diagnostics.ProcessStartInfo]::new((Get-Process -Id $PID).Path)
    foreach ($argument in @("-NoProfile", "-NonInteractive", "-Command",
            "[Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)")) {
        $startInfo.ArgumentList.Add($argument)
    }
    $startInfo.UseShellExecute = $false
    $startInfo.RedirectStandardOutput = $true
    $startInfo.RedirectStandardError = $true
    Set-CliEnvironment $startInfo $CliProfile -WithoutRedirect:$WithoutRedirect
    $probe = [Diagnostics.Process]::Start($startInfo)
    try {
        $output = $probe.StandardOutput.ReadToEndAsync()
        $errors = $probe.StandardError.ReadToEndAsync()
        if (-not $probe.WaitForExit($commandTimeoutSeconds * 1000)) {
            throw "The LocalApplicationData probe did not finish within $commandTimeoutSeconds seconds."
        }
        $probe.WaitForExit()
        $resolved = (Wait-Stream $output "The probe's standard output").Trim()
        $null = Wait-Stream $errors "The probe's standard error"
    }
    finally {
        Stop-ChildProcess $probe
    }
    $expected = [IO.Path]::GetFullPath((Join-Path $CliProfile "AppData\Local")).TrimEnd('\')
    if ($resolved.Length -eq 0 -or -not [string]::Equals([IO.Path]::GetFullPath($resolved).TrimEnd('\'), $expected,
            [StringComparison]::OrdinalIgnoreCase)) {
        throw ("A process started with the CLI's environment does not resolve LocalApplicationData inside the run's " +
            "profile, so the CLI could write to the real per-user results directory. Refusing to run the scenarios.")
    }
}

function New-CliProfile {
    param([Parameter(Mandatory)][string]$Name, [switch]$UnusableSpillDirectory)

    $cliProfile = Join-Path $profilesRoot $Name
    $local = Join-Path $cliProfile "AppData\Local"
    [IO.Directory]::CreateDirectory($local) | Out-Null
    if ($UnusableSpillDirectory) {
        # A file where the CLI's Briosa directory belongs. The CLI refuses a managed
        # directory that is not a directory, so no result file can be created below it.
        [IO.File]::WriteAllBytes((Join-Path $local "Briosa"), [byte[]]@())
    }
    Assert-CliProfile $cliProfile
    $cliProfile
}

function Get-RealResultsState {
    param(
        # Only the harness's own check passes another directory.
        [string]$Path = (Join-Path ([Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)) `
                "Briosa\cli\$targetVersion\results")
    )

    # The real per-user results directory, which no scenario may touch: whether it exists,
    # its owner and access rules, and each entry, file or directory. Only compared, never
    # printed.
    if (Test-Path -LiteralPath $Path -PathType Leaf) {
        $file = [IO.FileInfo]::new($Path)
        return "file|$($file.Length)|$($file.LastWriteTimeUtc.Ticks)"
    }
    if (-not (Test-Path -LiteralPath $Path)) {
        return "absent"
    }
    $directory = [IO.DirectoryInfo]::new($Path)
    $sections = [Security.AccessControl.AccessControlSections]::Owner -bor [Security.AccessControl.AccessControlSections]::Access
    $descriptor = [IO.FileSystemAclExtensions]::GetAccessControl($directory, $sections).GetSecurityDescriptorSddlForm($sections)
    $entries = [Collections.Generic.List[string]]::new()
    foreach ($entry in $directory.EnumerateFileSystemInfos()) {
        $entries.Add($(if ($entry -is [IO.DirectoryInfo]) {
                    "directory|$($entry.Name)|$($entry.LastWriteTimeUtc.Ticks)"
                }
                else {
                    "file|$($entry.Name)|$($entry.Length)|$($entry.LastWriteTimeUtc.Ticks)"
                }))
    }
    $entries.Sort([StringComparer]::Ordinal)
    "present`n$descriptor`n$($entries -join "`n")"
}

function Assert-RealResultsUnchanged {
    param([Parameter(Mandatory)][string]$Before, [Parameter(Mandatory)][string]$After)

    # Every CLI and MCP process of this run has a profile of its own, so a change here came
    # from another process. The run fails rather than guess whether one of its own writes
    # went astray.
    if ($After -cne $Before) {
        throw ("Another process changed the real per-user results directory during the run. Every CLI and MCP " +
            "process of this run writes to a profile of its own, which the probe confirmed, so the change came " +
            "from elsewhere, for example another Briosa CLI or MCP server under this account. Run the scenarios " +
            "again when nothing else is using that directory.")
    }
}

# --- Child processes ----------------------------------------------------------------

function Stop-ChildProcess {
    param([Diagnostics.Process]$Process)

    # Ends a child this script started, whatever state it is in, and releases it.
    if ($null -eq $Process) {
        return
    }
    try {
        if (-not $Process.HasExited) {
            $Process.Kill($true)
        }
    }
    catch {
        if (-not $Process.HasExited) { throw }
    }
    try {
        [void]$Process.WaitForExit(10000)
    }
    finally {
        $Process.Dispose()
    }
}

function Wait-Stream {
    param([Parameter(Mandatory)][Threading.Tasks.Task]$Read, [Parameter(Mandatory)][string]$What)

    # A redirected stream ends when the process exits, unless something else holds it.
    if (-not $Read.Wait($drainTimeoutSeconds * 1000)) {
        throw "$What did not end within $drainTimeoutSeconds seconds."
    }
    $Read.Result
}

function New-CliProcessStartInfo {
    param(
        [Parameter(Mandatory)][string[]]$Arguments,
        [Parameter(Mandatory)][string]$CliProfile,
        [string]$Executable = $cliExecutable
    )

    $startInfo = [Diagnostics.ProcessStartInfo]::new($Executable)
    foreach ($argument in $Arguments) { $startInfo.ArgumentList.Add($argument) }
    $startInfo.WorkingDirectory = $cliWorkingDirectory
    $startInfo.UseShellExecute = $false
    $startInfo.RedirectStandardInput = $true
    $startInfo.RedirectStandardOutput = $true
    $startInfo.RedirectStandardError = $true
    $startInfo.StandardInputEncoding = [Text.UTF8Encoding]::new($false)
    $startInfo.StandardOutputEncoding = [Text.UTF8Encoding]::new($false)
    $startInfo.StandardErrorEncoding = [Text.UTF8Encoding]::new($false)
    Set-CliEnvironment $startInfo $CliProfile
    $startInfo
}

# --- The command line ---------------------------------------------------------------

function Invoke-Cli {
    param(
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][string[]]$Arguments,
        [string]$CliProfile = $defaultProfile,
        [string]$Executable = $cliExecutable
    )

    $process = [Diagnostics.Process]::Start((New-CliProcessStartInfo -Arguments $Arguments -CliProfile $CliProfile -Executable $Executable))
    try {
        $process.StandardInput.Close()
        $output = $process.StandardOutput.ReadToEndAsync()
        $errors = $process.StandardError.ReadToEndAsync()
        $stopwatch = [Diagnostics.Stopwatch]::StartNew()
        if (-not $process.WaitForExit($commandTimeoutSeconds * 1000)) {
            throw "CLI scenario '$Name' did not finish within $commandTimeoutSeconds seconds."
        }
        $process.WaitForExit()
        $run = [pscustomobject]@{
            Name = $Name
            ExitCode = $process.ExitCode
            Output = Wait-Stream $output "Standard output of CLI scenario '$Name'"
            Error = Wait-Stream $errors "Standard error of CLI scenario '$Name'"
            Milliseconds = $stopwatch.ElapsedMilliseconds
        }
    }
    finally {
        Stop-ChildProcess $process
    }
    [IO.File]::WriteAllText((Join-Path $logRoot "cli-$Name.stdout.txt"), $run.Output)
    [IO.File]::WriteAllText((Join-Path $logRoot "cli-$Name.stderr.txt"), $run.Error)
    $run
}

function Assert-Server {
    param([Parameter(Mandatory)]$Envelope, [Parameter(Mandatory)][string]$Name, [switch]$TextWithheld)

    # The packaged server this run started, verified in full, at this run's endpoint. With
    # keep_result_local, the server's own text claims are withheld from the result.
    $server = $Envelope.server
    Assert-Condition -Condition ($null -ne $server) -Message "Scenario '$Name' did not report the packaged server, verified, at this run's endpoint."
    $claims = if ($TextWithheld) {
        $null -eq $server.briosa_version -and $null -eq $server.source_revision -and $null -eq $server.protocol_package -and
            $null -eq $server.spatial_analyzer_target -and $null -eq $server.interop_fingerprint
    }
    else {
        $server.briosa_version -ceq $package.Version -and $server.source_revision -ceq $package.SourceRevision -and
            $server.protocol_package -ceq "briosa" -and $server.spatial_analyzer_target -ceq $targetVersion -and
            $server.interop_fingerprint -ceq $package.InteropFingerprint
    }
    Assert-Condition `
        -Condition ($null -ne $server -and $claims -and $server.verified -eq $true -and @($server.verification_problems).Count -eq 0 -and
            $server.execution_supported -eq $true -and $server.expected_spatial_analyzer_target -ceq $targetVersion -and
            $server.compatibility.major -eq $package.Major -and $server.compatibility.revision -eq $package.Revision -and
            $Envelope.endpoint -ceq $endpoint) `
        -Message "Scenario '$Name' did not report the packaged server, verified, at this run's endpoint."
}

function Read-Envelope {
    param(
        [Parameter(Mandatory)]$Run,
        [Parameter(Mandatory)][string]$Command,
        [Parameter(Mandatory)][string]$Outcome,
        [Parameter(Mandatory)][int]$ExitCode,
        [Parameter(Mandatory)][string]$Method,
        [Parameter(Mandatory)][string]$Status,
        [string]$StandardErrorCode,
        # No server answered: the envelope has no server, only this run's endpoint.
        [switch]$Unreachable
    )

    # Standard output carries exactly one JSON envelope line and nothing else; standard
    # error is empty on success and otherwise exactly one value-free line.
    $name = $Run.Name
    Assert-Condition -Condition ($Run.ExitCode -eq $ExitCode) -Message "CLI scenario '$name' exited with $($Run.ExitCode), not $ExitCode."
    Assert-Condition `
        -Condition ($Run.Output.Length -gt 1 -and $Run.Output[0] -eq '{' -and $Run.Output.EndsWith("}`n", [StringComparison]::Ordinal) -and
            $Run.Output.IndexOf("`n") -eq $Run.Output.Length - 1 -and $Run.Output.IndexOf("`r") -lt 0) `
        -Message "CLI scenario '$name' did not write exactly one JSON line to standard output."
    Assert-StrictJson $Run.Output "The standard output of CLI scenario '$name'"
    $envelope = $Run.Output | ConvertFrom-Json
    Assert-Condition `
        -Condition ((@($envelope.PSObject.Properties.Name) -join ',') -ceq ($envelopeMembers -join ',')) `
        -Message "CLI scenario '$name' wrote an envelope whose members differ."
    Assert-Condition `
        -Condition ($envelope.envelope_version -eq 1 -and $envelope.command -ceq $Command -and $envelope.outcome -ceq $Outcome -and
            $envelope.exit_code -eq $ExitCode) `
        -Message "CLI scenario '$name' reported '$($envelope.command)' with outcome '$($envelope.outcome)' and exit code $($envelope.exit_code)."
    if ($Unreachable) {
        Assert-Condition -Condition ($null -eq $envelope.server -and $envelope.endpoint -ceq $endpoint) `
            -Message "CLI scenario '$name' reported a server although none was reachable."
    }
    else {
        Assert-Server $envelope "CLI $name"
    }
    Assert-Condition `
        -Condition ($null -ne $envelope.transport -and $envelope.transport.method -ceq $Method -and $envelope.transport.status -ceq $Status) `
        -Message "CLI scenario '$name' did not end on $Method with status $Status."
    $expectedError = if ($ExitCode -eq 0) {
        ""
    }
    elseif ($null -ne $envelope.failure) {
        $printedCode = if ($StandardErrorCode) { $StandardErrorCode } else { $envelope.failure.diagnostic_code }
        "briosa-cli: $Outcome ($printedCode)"
    }
    else {
        "briosa-cli: $Outcome"
    }
    Assert-Condition `
        -Condition ($Run.Error -ceq $expectedError -or ($expectedError.Length -gt 0 -and $Run.Error -ceq "$expectedError`r`n")) `
        -Message "CLI scenario '$name' did not write exactly its one value-free standard error line, or wrote one on success."
    Assert-Condition `
        -Condition (-not $Run.Error.Contains($requestMarker, [StringComparison]::Ordinal) -and
            -not $Run.Output.Contains($requestMarker, [StringComparison]::Ordinal)) `
        -Message "CLI scenario '$name' repeated a request value."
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
        -Message "Scenario '$Name' lacks the warning '$Code'."
}

function Assert-Frame {
    param($Result, [Parameter(Mandatory)][string]$Name)

    # The whole result, exactly: the fake worker's frame name, collection and frame object.
    $actual = if ($null -eq $Result) { "null" } else {
        $copy = $Result | ConvertTo-Json -Depth 20 | ConvertFrom-Json
        $copy.PSObject.Properties.Remove("execution")
        $copy | ConvertTo-Json -Depth 20 -Compress
    }
    $expected = $expectedFrameJson | ConvertFrom-Json | ConvertTo-Json -Depth 20 -Compress
    Assert-Condition -Condition ($actual -ceq $expected) -Message "Scenario '$Name' did not return the fake worker's working frame."
    # Each field from its own retrieved output row.
    $rows = @($Result.execution.output_retrievals | ForEach-Object { "$($_.field_name)=$($_.state)" }) -join ','
    Assert-Condition `
        -Condition ($rows -ceq "frame_name=OUTPUT_RETRIEVAL_STATE_RETRIEVED,collection_name=OUTPUT_RETRIEVAL_STATE_RETRIEVED,working_frame=OUTPUT_RETRIEVAL_STATE_RETRIEVED") `
        -Message "Scenario '$Name' did not retrieve each of the frame's three outputs."
}

function Write-RequestFile {
    param([Parameter(Mandatory)][string]$Name, [Parameter(Mandatory)][string]$Json)

    $path = Join-Path $scenarioRoot "$Name.request.json"
    [IO.File]::WriteAllText($path, $Json, [Text.UTF8Encoding]::new($false))
    $path
}

function Get-ResultFiles {
    param([Parameter(Mandatory)][string]$CliProfile)

    $results = Get-ProfileResults $CliProfile
    if (-not (Test-Path -LiteralPath $results)) {
        return @()
    }
    @(Get-ChildItem -LiteralPath $results -Force -Recurse -File | ForEach-Object { [IO.Path]::GetFullPath($_.FullName) })
}

function Assert-NewResultFile {
    param(
        [Parameter(Mandatory)]$File,
        [Parameter(Mandatory)][string]$CliProfile,
        [Parameter(Mandatory)][AllowEmptyCollection()][string[]]$Before,
        [Parameter(Mandatory)][string]$Operation,
        [Parameter(Mandatory)][string]$Name
    )

    # The file the envelope names is the one file this call added to the run's own
    # results directory, holding exactly the bytes the envelope describes.
    $results = Get-ProfileResults $CliProfile
    $path = [IO.Path]::GetFullPath([string]$File.path)
    $added = @(Get-ResultFiles $CliProfile | Where-Object { $_ -notin $Before })
    Assert-Condition `
        -Condition ([string]::Equals([IO.Path]::GetDirectoryName($path), $results, [StringComparison]::OrdinalIgnoreCase) -and
            $added.Count -eq 1 -and [string]::Equals($added[0], $path, [StringComparison]::OrdinalIgnoreCase) -and
            [IO.Path]::GetFileName($path) -cmatch ('^[0-9]{8}T[0-9]{9}Z-' + [regex]::Escape($Operation.Replace('.', '-')) + '-[0-9a-f]+\.json$')) `
        -Message "Scenario '$Name' named a result file that is not the one new file in the run's own results directory."
    $bytes = [IO.File]::ReadAllBytes($path)
    Assert-Condition `
        -Condition ($bytes.Length -eq $File.bytes -and
            [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)).ToLowerInvariant() -ceq $File.sha256) `
        -Message "Scenario '$Name' wrote a result file whose size or SHA-256 differs from the envelope."
    $bytes
}

function Assert-LargeResult {
    param([Parameter(Mandatory)][byte[]]$Bytes, [Parameter(Mandatory)][string]$Name)

    $result = [Text.Encoding]::UTF8.GetString($Bytes) | ConvertFrom-Json
    $directory = [string]$result.directory
    Assert-Condition `
        -Condition ($directory.Length -eq $largeResult.utf8_length -and
            [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($directory))).ToLowerInvariant() -ceq $largeResult.sha256) `
        -Message "Scenario '$Name' did not keep the large result the fake worker returned."
}

# --- The MCP server -----------------------------------------------------------------

function Start-McpProcess {
    param([Parameter(Mandatory)][Diagnostics.ProcessStartInfo]$StartInfo)

    $process = [Diagnostics.Process]::Start($StartInfo)
    [pscustomobject]@{
        Process = $process
        ProcessId = $process.Id
        StartTime = $process.StartTime
        Errors = $process.StandardError.ReadToEndAsync()
        Lines = [Collections.Generic.List[string]]::new()
        Sent = [Collections.Generic.HashSet[long]]::new()
        Answered = [Collections.Generic.List[long]]::new()
        Unanswered = [Collections.Generic.HashSet[long]]::new()
        PendingRead = $null
        Stopped = $false
        Result = $null
    }
}

function Start-Mcp {
    param([string]$CliProfile = $defaultProfile, [switch]$AllowSdkLifecycle, [switch]$AllowApplicationLifecycle)

    $arguments = @("mcp", "--endpoint", $endpoint)
    if ($AllowSdkLifecycle) {
        $arguments += @("--allow", "sdk-lifecycle")
    }
    if ($AllowApplicationLifecycle) {
        $arguments += @("--allow", "application-lifecycle")
    }

    Start-McpProcess (New-CliProcessStartInfo -Arguments $arguments -CliProfile $CliProfile)
}

function Assert-StrictJson {
    param([Parameter(Mandatory)][AllowEmptyString()][string]$Text, [Parameter(Mandatory)][string]$Subject)

    # Strict JSON, before ConvertFrom-Json reads it: no trailing comma, comment or content
    # after the value, which ConvertFrom-Json accepts, and no member named twice in any
    # object, which JsonDocument accepts and ConvertFrom-Json collapses.
    try {
        $document = [Text.Json.JsonDocument]::Parse($Text)
    }
    catch {
        throw "$Subject is not strict JSON."
    }
    try {
        $pending = [Collections.Generic.Stack[Text.Json.JsonElement]]::new()
        $pending.Push($document.RootElement)
        while ($pending.Count -gt 0) {
            $element = $pending.Pop()
            if ($element.ValueKind -eq [Text.Json.JsonValueKind]::Object) {
                $names = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
                foreach ($property in $element.EnumerateObject()) {
                    if (-not $names.Add($property.Name)) {
                        throw "$Subject names a member twice in one object."
                    }
                    $pending.Push($property.Value)
                }
            }
            elseif ($element.ValueKind -eq [Text.Json.JsonValueKind]::Array) {
                foreach ($item in $element.EnumerateArray()) {
                    $pending.Push($item)
                }
            }
        }
    }
    finally {
        $document.Dispose()
    }
}

function ConvertFrom-McpLine {
    param([Parameter(Mandatory)][AllowEmptyString()][string]$Line)

    # One whole JSON-RPC 2.0 response or notification, with no other member, and no
    # request value. The server sends no requests of its own.
    Assert-Condition -Condition ($Line.Length -gt 0 -and $Line[0] -eq '{') -Message "The MCP server wrote a line that is not a JSON object."
    Assert-Condition -Condition (-not $Line.Contains($requestMarker, [StringComparison]::Ordinal)) -Message "The MCP server repeated a request value."
    Assert-StrictJson $Line "The MCP server wrote a line that"
    $message = $Line | ConvertFrom-Json -AsHashtable
    $members = @($message.Keys | Sort-Object -CaseSensitive) -join ','
    Assert-Condition -Condition ($message["jsonrpc"] -is [string] -and $message["jsonrpc"] -ceq "2.0") -Message "The MCP server wrote a line that is not JSON-RPC 2.0."
    if ($message.ContainsKey("method")) {
        Assert-Condition -Condition (-not $message.ContainsKey("id")) -Message "The MCP server sent a request; none is expected."
        Assert-Condition `
            -Condition ($message["method"] -is [string] -and $members -cin @("jsonrpc,method", "jsonrpc,method,params") -and
                (-not $message.ContainsKey("params") -or $message["params"] -is [Collections.IDictionary])) `
            -Message "The MCP server wrote a notification of the wrong shape."
    }
    elseif ($members -ceq "id,jsonrpc,result") {
        Assert-Condition -Condition ($message["id"] -is [long] -and $message["result"] -is [Collections.IDictionary]) `
            -Message "The MCP server wrote a response of the wrong shape."
    }
    elseif ($members -ceq "error,id,jsonrpc") {
        $errorMember = $message["error"]
        Assert-Condition `
            -Condition ($message["id"] -is [long] -and $errorMember -is [Collections.IDictionary] -and
                (@($errorMember.Keys | Sort-Object -CaseSensitive) -join ',') -ceq "code,message" -and
                $errorMember["code"] -is [long] -and $errorMember["message"] -is [string]) `
            -Message "The MCP server wrote an error response of the wrong shape."
    }
    else {
        throw "The MCP server wrote a line that is neither a JSON-RPC response nor a notification."
    }
    $message
}

function Read-McpMessage {
    param([Parameter(Mandatory)]$Mcp, [Parameter(Mandatory)][DateTime]$Deadline, [Parameter(Mandatory)][string]$Waiting)

    # One read at a time, kept across calls, and never waited for or accepted past the
    # deadline, even when a line is already waiting.
    if ([DateTime]::UtcNow -ge $Deadline) {
        throw "The MCP server did not $Waiting within its deadline."
    }
    if ($null -eq $Mcp.PendingRead) {
        $Mcp.PendingRead = $Mcp.Process.StandardOutput.ReadLineAsync()
    }
    $remaining = [int][Math]::Max(0, ($Deadline - [DateTime]::UtcNow).TotalMilliseconds)
    if (-not $Mcp.PendingRead.Wait($remaining)) {
        throw "The MCP server did not $Waiting within its deadline."
    }
    $line = $Mcp.PendingRead.Result
    $Mcp.PendingRead = $null
    if ($null -eq $line) {
        return $null
    }
    $Mcp.Lines.Add($line)
    $message = ConvertFrom-McpLine $line
    if ($message.ContainsKey("id")) {
        $id = [long]$message["id"]
        Assert-Condition -Condition ($Mcp.Sent.Contains($id) -and -not $Mcp.Answered.Contains($id)) `
            -Message "The MCP server answered a request it was not sent, or answered one twice."
        $Mcp.Answered.Add($id)
    }
    $message
}

function Send-McpMessage {
    param([Parameter(Mandatory)]$Mcp, [Parameter(Mandatory)]$Message, [Parameter(Mandatory)][DateTime]$Deadline)

    # The write counts against the same deadline: a server that does not read its
    # standard input cannot hold the harness.
    if ($Message.Contains("id")) {
        Assert-Condition -Condition ($Mcp.Sent.Add([long]$Message["id"])) -Message "A request ID was used twice."
    }
    $what = if ($Message.Contains("id")) { "request $($Message["id"]) ($($Message["method"]))" } else { "the notification $($Message["method"])" }
    $writer = $Mcp.Process.StandardInput
    foreach ($operation in @({ $writer.WriteAsync(($Message | ConvertTo-Json -Depth 20 -Compress) + "`n") }, { $writer.FlushAsync() })) {
        $remaining = [int][Math]::Max(0, ($Deadline - [DateTime]::UtcNow).TotalMilliseconds)
        if (-not (& $operation).Wait($remaining)) {
            throw "The MCP server did not accept $what within its deadline."
        }
    }
}

function Invoke-Mcp {
    param(
        [Parameter(Mandatory)]$Mcp,
        [Parameter(Mandatory)][long]$Id,
        [Parameter(Mandatory)][string]$Method,
        [Parameter(Mandatory)]$Params,
        [int]$TimeoutSeconds = $mcpRequestTimeoutSeconds
    )

    # One deadline for the whole request, its write included, whatever else the server
    # writes meanwhile.
    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    Send-McpMessage $Mcp ([ordered]@{ jsonrpc = "2.0"; id = $Id; method = $Method; params = $Params }) $deadline
    while ($true) {
        $message = Read-McpMessage $Mcp $deadline "answer request $Id ($Method)"
        if ($null -eq $message) {
            throw "The MCP server closed standard output before it answered request $Id ($Method)."
        }
        if ($message.ContainsKey("method")) {
            continue
        }
        Assert-Condition -Condition ([long]$message["id"] -eq $Id) -Message "The MCP server answered another request while request $Id was outstanding."
        Assert-Condition -Condition ($message.ContainsKey("result")) -Message "The MCP server answered request $Id ($Method) with an error."
        # As objects, the way the scenarios read results.
        return ($message["result"] | ConvertTo-Json -Depth 30 -Compress | ConvertFrom-Json)
    }
}

function Send-McpNotification {
    param([Parameter(Mandatory)]$Mcp, [Parameter(Mandatory)][string]$Method)

    Send-McpMessage $Mcp ([ordered]@{ jsonrpc = "2.0"; method = $Method }) ([DateTime]::UtcNow.AddSeconds($mcpRequestTimeoutSeconds))
}

function Invoke-McpTool {
    param(
        [Parameter(Mandatory)]$Mcp,
        [Parameter(Mandatory)][long]$Id,
        [Parameter(Mandatory)][string]$Tool,
        [Parameter(Mandatory)]$Arguments,
        [Parameter(Mandatory)][string]$Outcome,
        [Parameter(Mandatory)][bool]$IsError,
        [Parameter(Mandatory)][bool]$DoNotRetry,
        [string]$Method,
        [string]$Status,
        [switch]$NothingSent,
        [switch]$TextWithheld,
        [switch]$Unreachable
    )

    $result = Invoke-Mcp $Mcp $Id "tools/call" ([ordered]@{ name = $Tool; arguments = $Arguments })
    $structured = $result.structuredContent
    $name = "MCP $Id $Tool"
    Assert-Condition `
        -Condition ((@($structured.PSObject.Properties.Name) -join ',') -ceq ($mcpEnvelopeMembers -join ',') -and
            (@($structured.mcp.PSObject.Properties.Name) -join ',') -ceq ($mcpMembers -join ',')) `
        -Message "Scenario '$name' returned a result whose members differ."
    Assert-Condition `
        -Condition ($result.isError -eq $IsError -and $structured.outcome -ceq $Outcome -and $structured.mcp.tool -ceq $Tool -and
            $structured.mcp.is_error -eq $IsError -and $structured.mcp.do_not_retry -eq $DoNotRetry -and
            $structured.envelope_version -eq 1) `
        -Message "Scenario '$name' reported outcome '$($structured.outcome)' with isError $($result.isError)."
    $texts = @($result.content | Where-Object type -ceq "text" | ForEach-Object text)
    Assert-Condition `
        -Condition (@($result.content).Count -eq 2 -and $texts.Count -eq 2 -and $texts[0] -ceq $structured.mcp.notice -and
            ($texts[1] | ConvertFrom-Json | ConvertTo-Json -Depth 30 -Compress) -ceq ($structured | ConvertTo-Json -Depth 30 -Compress)) `
        -Message "Scenario '$name' did not carry exactly its notice and its envelope as text."
    if ($NothingSent) {
        Assert-Condition -Condition ($null -eq $structured.server -and $null -eq $structured.transport) `
            -Message "Scenario '$name' reported a server although nothing was sent."
    }
    elseif ($Unreachable) {
        Assert-Condition `
            -Condition ($null -eq $structured.server -and $structured.endpoint -ceq $endpoint -and
                $structured.transport.method -ceq $Method -and $structured.transport.status -ceq $Status -and
                $structured.mcp.session.state -ceq "unattached" -and $null -eq $structured.mcp.session.attachment_id) `
            -Message "Scenario '$name' did not report an unreachable server on an unattached session."
    }
    else {
        Assert-Server $structured $name -TextWithheld:$TextWithheld
        Assert-Condition `
            -Condition ($structured.transport.method -ceq $Method -and $structured.transport.status -ceq $Status -and
                $structured.mcp.session.state -ceq "attached" -and $structured.mcp.session.endpoint -ceq $endpoint) `
            -Message "Scenario '$name' did not end on $Method with status $Status on an attached session."
    }
    $structured
}

function Stop-Mcp {
    param([Parameter(Mandatory)]$Mcp, [int]$TimeoutSeconds = $mcpShutdownTimeoutSeconds)

    # Closing standard input ends the server, which then exits 0. Whatever happens, the
    # process is ended and released before this returns, and its streams are drained
    # within their bound.
    if ($null -ne $Mcp.Result) {
        return $Mcp.Result
    }
    if ($Mcp.Stopped) {
        throw "The MCP server was already stopped after a failure."
    }
    $failure = $null
    $exitCode = $null
    $errors = ""
    try {
        try {
            $Mcp.Process.StandardInput.Close()
        }
        catch [IO.IOException], [InvalidOperationException] {
            # The server already closed its end, or a write that missed its deadline is
            # still pending; the server is ended below either way.
        }
        $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
        while ($null -ne (Read-McpMessage $Mcp $deadline "end its output after standard input closed")) { }
        $remaining = [int][Math]::Max(0, ($deadline - [DateTime]::UtcNow).TotalMilliseconds)
        if (-not $Mcp.Process.WaitForExit($remaining)) {
            throw "The MCP server did not exit within $TimeoutSeconds seconds after standard input closed."
        }
        $Mcp.Process.WaitForExit()
        $exitCode = $Mcp.Process.ExitCode
    }
    catch {
        $failure = $_
    }
    finally {
        try {
            if (-not $Mcp.Process.HasExited) {
                $Mcp.Process.Kill($true)
            }
        }
        catch {
            if (-not $Mcp.Process.HasExited) { throw }
        }
        [void]$Mcp.Process.WaitForExit(10000)
        if ($Mcp.Errors.Wait($drainTimeoutSeconds * 1000)) {
            $errors = $Mcp.Errors.Result
        }
        elseif ($null -eq $failure) {
            $failure = "The MCP server's standard error did not end within $drainTimeoutSeconds seconds."
        }
        $Mcp.Process.Dispose()
        $Mcp.Stopped = $true
        if ($null -ne $script:logRoot -and (Test-Path -LiteralPath $script:logRoot)) {
            [IO.File]::WriteAllLines((Join-Path $script:logRoot "mcp-$($Mcp.ProcessId).stdout.txt"), $Mcp.Lines)
            [IO.File]::WriteAllText((Join-Path $script:logRoot "mcp-$($Mcp.ProcessId).stderr.txt"), $errors)
        }
    }
    if ($null -ne $failure) {
        throw $failure
    }
    $Mcp.Result = [pscustomobject]@{ ExitCode = $exitCode; Error = $errors }
    $Mcp.Result
}

function Assert-McpSession {
    param([Parameter(Mandatory)]$Mcp, [Parameter(Mandatory)][AllowEmptyCollection()][string[]]$ExpectedErrorLines)

    # After the server exited: exit 0, every request answered exactly once except one
    # the scenario cancelled, and standard error exactly the expected value-free lines.
    $stopped = Stop-Mcp $Mcp
    Assert-Condition -Condition ($stopped.ExitCode -eq 0) -Message "The MCP server exited with $($stopped.ExitCode) after standard input closed."
    $expectedAnswers = @($Mcp.Sent | Where-Object { -not $Mcp.Unanswered.Contains($_) } | Sort-Object) -join ','
    Assert-Condition -Condition ((@($Mcp.Answered | Sort-Object) -join ',') -ceq $expectedAnswers) `
        -Message "The MCP server did not answer every request exactly once."
    # Every line, blank ones included, each ended by a line break.
    $text = $stopped.Error
    $lines = @(if ($text.Length -gt 0) { ($text -replace '\r?\n\z', '') -split '\r?\n' })
    Assert-Condition `
        -Condition (($text.Length -eq 0 -or $text.EndsWith("`n", [StringComparison]::Ordinal)) -and
            $lines.Count -eq $ExpectedErrorLines.Count -and ($lines -join "`n") -ceq ($ExpectedErrorLines -join "`n")) `
        -Message "The MCP server's standard error differs from its expected value-free lines."
    Assert-Condition -Condition (-not $stopped.Error.Contains($requestMarker, [StringComparison]::Ordinal)) `
        -Message "The MCP server wrote a request value to standard error."
}

# --- The harness's own checks -------------------------------------------------------

function Assert-Rejected {
    param([Parameter(Mandatory)][string]$Name, [Parameter(Mandatory)][scriptblock]$Action, [Parameter(Mandatory)][string]$Pattern)

    $failure = $null
    try { & $Action | Out-Null } catch { $failure = $_.Exception.Message }
    if ($null -eq $failure) { throw "Harness check '$Name' accepted what it must reject." }
    if ($failure -notlike $Pattern) { throw "Harness check '$Name' failed with '$failure' instead of '$Pattern'." }
}

function Test-ScenarioHarness {
    # Before anything runs against the package: the bounds end a child that talks without
    # answering or never ends, and the checks reject what a wrong result would look like.
    [IO.Directory]::CreateDirectory($harnessRoot) | Out-Null
    $children = [ordered]@{
        # Notifications without a pause, so a line is nearly always waiting.
        "chatty" = "while (`$true) { [Console]::Out.WriteLine('{`"jsonrpc`":`"2.0`",`"method`":`"notifications/message`",`"params`":{}}') }"
        "silent" = "Start-Sleep -Seconds 600"
        "wrong-id" = "`$null = [Console]::In.ReadLine(); [Console]::Out.WriteLine('{`"jsonrpc`":`"2.0`",`"id`":999,`"result`":{}}'); [Console]::Out.Flush(); Start-Sleep -Seconds 600"
        "bare" = "`$null = [Console]::In.ReadLine(); [Console]::Out.WriteLine('{`"jsonrpc`":`"2.0`"}'); [Console]::Out.Flush(); Start-Sleep -Seconds 600"
    }
    function Start-Child([string]$Name) {
        $script = Join-Path $harnessRoot "$Name.ps1"
        [IO.File]::WriteAllText($script, $children[$Name])
        $startInfo = New-CliProcessStartInfo -Arguments @("-NoProfile", "-NonInteractive", "-File", $script) `
            -CliProfile $harnessRoot -Executable (Get-Process -Id $PID).Path
        Start-McpProcess $startInfo
    }
    function Assert-Ended($Mcp, [string]$Name) {
        # The same process: its ID and its start time.
        $survivor = Get-Process -Id $Mcp.ProcessId -ErrorAction SilentlyContinue
        if ($null -ne $survivor -and [Math]::Abs(($survivor.StartTime - $Mcp.StartTime).TotalSeconds) -lt 1) {
            throw "Harness check '$Name' left its child running."
        }
    }

    $stopwatch = [Diagnostics.Stopwatch]::StartNew()
    $chatty = Start-Child "chatty"
    try {
        Assert-Rejected "a request answered only by notifications" { Invoke-Mcp $chatty 1 "ping" ([ordered]@{}) -TimeoutSeconds 2 } "*did not answer request 1*"
        Assert-Rejected "a child that never ends its output" { Stop-Mcp $chatty -TimeoutSeconds 2 } "*did not end its output*"
    }
    finally {
        if (-not $chatty.Stopped) { try { $null = Stop-Mcp $chatty -TimeoutSeconds 2 } catch { } }
    }
    Assert-Ended $chatty "chatty"
    $silent = Start-Child "silent"
    try {
        # A request too large for the pipe, to a child that never reads it.
        Assert-Rejected "a child that does not read its requests" { Invoke-Mcp $silent 1 "ping" ([ordered]@{ padding = "x" * 4MB }) -TimeoutSeconds 2 } "*did not accept request 1*"
        Assert-Rejected "a child that ignores closed standard input" { Stop-Mcp $silent -TimeoutSeconds 2 } "*did not end its output*"
    }
    finally {
        if (-not $silent.Stopped) { try { $null = Stop-Mcp $silent -TimeoutSeconds 2 } catch { } }
    }
    Assert-Ended $silent "silent"
    # A line that is already waiting is not accepted after the deadline.
    $waiting = [pscustomobject]@{ PendingRead = [Threading.Tasks.Task]::FromResult([string]'{"jsonrpc":"2.0","method":"notifications/message","params":{}}')
        Lines = [Collections.Generic.List[string]]::new() }
    Assert-Rejected "a waiting line after the deadline" { Read-McpMessage $waiting ([DateTime]::UtcNow.AddSeconds(-1)) "answer" } "*within its deadline*"
    $wrong = Start-Child "wrong-id"
    try {
        Assert-Rejected "a response to a request not sent" { Invoke-Mcp $wrong 1 "ping" ([ordered]@{}) -TimeoutSeconds 30 } "*answered a request it was not sent*"
    }
    finally {
        try { Stop-Mcp $wrong -TimeoutSeconds 2 | Out-Null } catch { }
    }
    Assert-Ended $wrong "wrong-id"
    $bare = Start-Child "bare"
    try {
        Assert-Rejected "a version-only line" { Invoke-Mcp $bare 1 "ping" ([ordered]@{}) -TimeoutSeconds 30 } "*neither a JSON-RPC response nor a notification*"
    }
    finally {
        try { Stop-Mcp $bare -TimeoutSeconds 2 | Out-Null } catch { }
    }
    Assert-Ended $bare "bare"
    if ($stopwatch.Elapsed.TotalSeconds -gt 60) {
        throw "The harness's bounded-wait checks took $([int]$stopwatch.Elapsed.TotalSeconds) seconds; a bound did not hold."
    }

    foreach ($line in @(
            '{"jsonrpc":"2.0"}',
            '{"jsonrpc":"2.0","id":1}',
            '{"jsonrpc":"2.0","id":1,"result":{},"error":{"code":1,"message":"x"}}',
            '{"jsonrpc":"2.0","id":1,"result":{},"extra":1}',
            '{"jsonrpc":"1.0","id":1,"result":{}}',
            '{"jsonrpc":"2.0","id":"1","result":{}}',
            '{"jsonrpc":"2.0","id":1,"result":[]}',
            '{"jsonrpc":"2.0","id":1,"error":{"code":1,"message":"x","data":{}}}',
            '{"jsonrpc":"2.0","id":5,"method":"ping"}',
            '{"jsonrpc":"2.0","method":7}',
            "$([char]0xFEFF){`"jsonrpc`":`"2.0`",`"id`":1,`"result`":{}}",
            '{"jsonrpc":"2.0","method":"notifications/message",}',
            '{"jsonrpc":"2.0","id":1,"result":{},}',
            '{"jsonrpc":"2.0","id":1,"result":{}} // comment',
            '{"jsonrpc":"2.0","id":1,"result":{}}{}',
            '{"jsonrpc":"2.0","id":1,"id":2,"result":{}}',
            '{"jsonrpc":"2.0","id":1,"result":{"a":1,"a":2}}',
            '[]')) {
        $current = $line
        Assert-Rejected "the line $current" { ConvertFrom-McpLine $current } "The MCP server *"
    }
    $null = ConvertFrom-McpLine '{"jsonrpc":"2.0","id":1,"result":{}}'
    $null = ConvertFrom-McpLine '{"jsonrpc":"2.0","method":"notifications/message","params":{}}'

    # A successful envelope without its server, at another endpoint, or from another
    # server; and standard error with an extra line.
    $script:endpoint = "http://127.0.0.1:1"
    $script:package = [pscustomobject]@{ Version = "0.0.0-harness"; SourceRevision = "0" * 40; InteropFingerprint = "sha256:x"; Major = 4; Revision = 0 }
    $good = [ordered]@{}
    foreach ($member in $envelopeMembers) { $good[$member] = $null }
    $good.envelope_version = 1; $good.command = "ops search"; $good.outcome = "succeeded"; $good.exit_code = 0
    $good.endpoint = $script:endpoint
    $good.server = [ordered]@{ briosa_version = $script:package.Version; source_revision = $script:package.SourceRevision; protocol_package = "briosa"
        spatial_analyzer_target = $targetVersion; interop_fingerprint = "sha256:x"; compatibility = [ordered]@{ major = 4; revision = 0 }
        expected_spatial_analyzer_target = $targetVersion; expected_compatibility_major = 4
        verified = $true; verification_problems = @(); execution_supported = $true }
    $good.transport = [ordered]@{ method = $discoveryMethod; status = "OK" }
    $good.warnings = @(); $good.guidance = @()
    function New-Run($Envelope, [int]$Exit = 0, [string]$StandardError = "") {
        [pscustomobject]@{ Name = "harness"; ExitCode = $Exit; Output = ($Envelope | ConvertTo-Json -Depth 10 -Compress) + "`n"; Error = $StandardError }
    }
    $null = Read-Envelope (New-Run $good) "ops search" "succeeded" 0 $discoveryMethod "OK"
    # Standard output that ConvertFrom-Json alone would read.
    $goodOutput = (New-Run $good).Output
    foreach ($case in @(
            @{ Name = "a trailing comma"; Output = $goodOutput.Substring(0, $goodOutput.Length - 2) + ",}`n"; Pattern = "*is not strict JSON*" },
            @{ Name = "a member named twice"; Output = '{"outcome":"failed",' + $goodOutput.Substring(1); Pattern = "*names a member twice*" })) {
        $current = [pscustomobject]@{ Name = "harness"; ExitCode = 0; Output = $case.Output; Error = "" }
        Assert-Rejected "standard output with $($case.Name)" { Read-Envelope $current "ops search" "succeeded" 0 $discoveryMethod "OK" } $case.Pattern
    }
    foreach ($case in @(
            @{ Name = "no server"; Change = { param($e) $e.server = $null } },
            @{ Name = "another endpoint"; Change = { param($e) $e.endpoint = "http://127.0.0.1:2" } },
            @{ Name = "another source revision"; Change = { param($e) $e.server.source_revision = "1" * 40 } },
            @{ Name = "an unverified server"; Change = { param($e) $e.server.verified = $false } })) {
        $changed = $good | ConvertTo-Json -Depth 10 | ConvertFrom-Json -AsHashtable
        & $case.Change $changed
        $current = $changed
        Assert-Rejected "an envelope with $($case.Name)" { Read-Envelope (New-Run $current) "ops search" "succeeded" 0 $discoveryMethod "OK" } "*packaged server*"
    }
    $failed = $good | ConvertTo-Json -Depth 10 | ConvertFrom-Json -AsHashtable
    $failed.outcome = "rejected_locally"; $failed.exit_code = 3
    $failed.failure = [ordered]@{ source = "cli"; kind = $null; diagnostic_code = "operation-unknown"; policy_denial = $null; request_validation = $null; input = $null }
    $null = Read-Envelope (New-Run $failed 3 "briosa-cli: rejected_locally (operation-unknown)`r`n") "ops search" "rejected_locally" 3 $discoveryMethod "OK"
    Assert-Rejected "standard error with an extra line" {
        Read-Envelope (New-Run $failed 3 "briosa-cli: rejected_locally (operation-unknown)`r`nbriosa-cli: anything`r`n") "ops search" "rejected_locally" 3 $discoveryMethod "OK"
    } "*standard error line*"
    $fake = [pscustomobject]@{ Result = [pscustomobject]@{ ExitCode = 0; Error = "briosa-cli mcp: attached`r`nbriosa-cli mcp: anything`r`n" }
        Sent = [Collections.Generic.HashSet[long]]::new(); Answered = [Collections.Generic.List[long]]::new(); Unanswered = [Collections.Generic.HashSet[long]]::new() }
    Assert-Rejected "MCP standard error with an extra prefixed line" { Assert-McpSession $fake @("briosa-cli mcp: attached") } "*expected value-free lines*"
    foreach ($text in @("`r`nbriosa-cli mcp: attached`r`n", "briosa-cli mcp: attached`r`n`r`n", "briosa-cli mcp: attached", "`r`n")) {
        $fake.Result = [pscustomobject]@{ ExitCode = 0; Error = $text }
        Assert-Rejected "MCP standard error with a blank or unended line" { Assert-McpSession $fake @("briosa-cli mcp: attached") } "*expected value-free lines*"
    }
    $fake.Result = [pscustomobject]@{ ExitCode = 0; Error = "`r`n" }
    Assert-Rejected "MCP standard error with only a blank line" { Assert-McpSession $fake @() } "*expected value-free lines*"
    $fake.Result = [pscustomobject]@{ ExitCode = 0; Error = "briosa-cli mcp: attached`r`n" }
    Assert-McpSession $fake @("briosa-cli mcp: attached")
    $fake.Result = [pscustomobject]@{ ExitCode = 0; Error = "" }
    Assert-McpSession $fake @()
    Assert-Rejected "a working frame result of null" { Assert-Frame $null "harness" } "*working frame*"
    # A result file is accepted only as the one file this call added to the profile's
    # results directory: an earlier file of the same operation, named by the envelope, is
    # refused, as is a file elsewhere.
    $ownProfile = Join-Path $harnessRoot "own-profile"
    $ownResults = Get-ProfileResults $ownProfile
    [IO.Directory]::CreateDirectory($ownResults) | Out-Null
    $earlier = Join-Path $ownResults "20260101T000000000Z-$($spillOperation.Replace('.', '-'))-0123abcd.json"
    [IO.File]::WriteAllText($earlier, "{}")
    $before = @(Get-ResultFiles $ownProfile)
    $added = Join-Path $ownResults "20260101T000000001Z-$($spillOperation.Replace('.', '-'))-4567cdef.json"
    [IO.File]::WriteAllText($added, "{}")
    function New-FileEntry([string]$Path) {
        $bytes = [IO.File]::ReadAllBytes($Path)
        [pscustomobject]@{ path = $Path; bytes = $bytes.Length; sha256 = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)).ToLowerInvariant() }
    }
    $null = Assert-NewResultFile (New-FileEntry $added) $ownProfile $before $spillOperation "harness"
    Assert-Rejected "an earlier result file named again" { Assert-NewResultFile (New-FileEntry $earlier) $ownProfile $before $spillOperation "harness" } "*not the one new file*"
    $elsewhere = Join-Path $harnessRoot "20260101T000000002Z-$($spillOperation.Replace('.', '-'))-89abcdef.json"
    [IO.File]::WriteAllText($elsewhere, "{}")
    Assert-Rejected "a result file outside the profile" { Assert-NewResultFile (New-FileEntry $elsewhere) $ownProfile $before $spillOperation "harness" } "*not the one new file*"
    # The profile probe passes a redirected child and refuses one that would resolve the
    # real per-user folder.
    $probeProfile = Join-Path $harnessRoot "probe-profile"
    [IO.Directory]::CreateDirectory((Join-Path $probeProfile "AppData\Local")) | Out-Null
    Assert-CliProfile $probeProfile
    Assert-Rejected "a child without the profile redirection" { Assert-CliProfile $probeProfile -WithoutRedirect } "*Refusing to run the scenarios*"
    # A change to the real per-user results directory is reported as another process's.
    Assert-RealResultsUnchanged -Before "absent" -After "absent"
    Assert-RealResultsUnchanged -Before "present`nO:BA`na" -After "present`nO:BA`na"
    Assert-Rejected "the real results directory created during the run" { Assert-RealResultsUnchanged -Before "absent" -After "present`nO:BA`n" } "Another process changed the real per-user results directory during the run.*"
    Assert-Rejected "an entry added to the real results directory" { Assert-RealResultsUnchanged -Before "present`nO:BA`na" -After "present`nO:BA`na`nb" } "Another process changed the real per-user results directory during the run.*"
    Assert-Rejected "the real results directory's permissions changed" { Assert-RealResultsUnchanged -Before "present`nO:BA`na" -After "present`nO:SY`na" } "Another process changed the real per-user results directory during the run.*"
    # The snapshot of an existing results directory, with files and a subdirectory, here in
    # the run's own directory.
    $snapshotted = Join-Path $harnessRoot "existing-results"
    [IO.Directory]::CreateDirectory((Join-Path $snapshotted "subdirectory")) | Out-Null
    [IO.File]::WriteAllText((Join-Path $snapshotted "20260101T000000000Z-a-0123abcd.json"), "{}")
    [IO.File]::WriteAllText((Join-Path $snapshotted "subdirectory\inner.json"), "{}")
    $first = Get-RealResultsState -Path $snapshotted
    Assert-Condition -Condition ($first.StartsWith("present`nO:", [StringComparison]::Ordinal) -and $first.Contains("directory|subdirectory|", [StringComparison]::Ordinal) -and
        $first.Contains("file|20260101T000000000Z-a-0123abcd.json|2|", [StringComparison]::Ordinal) -and $first -ceq (Get-RealResultsState -Path $snapshotted)) `
        -Message "Harness check 'the snapshot of an existing results directory' did not describe it, or not the same way twice."
    [IO.File]::WriteAllText((Join-Path $snapshotted "20260101T000000001Z-a-4567cdef.json"), "{}")
    Assert-Rejected "a file added to an existing results directory" { Assert-RealResultsUnchanged -Before $first -After (Get-RealResultsState -Path $snapshotted) } "Another process changed*"
    Assert-Condition -Condition ((Get-RealResultsState -Path (Join-Path $harnessRoot "no-results")) -ceq "absent") `
        -Message "Harness check 'the snapshot of a missing results directory' did not report it absent."
    # A directory this run creates is new, held, and deleted only while its path names it.
    $held = Join-Path $harnessRoot "held"
    $handle = [BriosaRunDirectory]::Create($held)
    try {
        Assert-Rejected "creating a directory that already exists" { [BriosaRunDirectory]::Create($held) } "*could not be created as a new directory*"
        Assert-Rejected "moving a held directory" { [IO.Directory]::Move($held, "$held-moved") } "*"
        Assert-Condition -Condition (Test-Path -LiteralPath $held -PathType Container) -Message "Harness check 'moving a held directory' moved it."
        $other = Join-Path $harnessRoot "someone-elses"
        [IO.Directory]::CreateDirectory($other) | Out-Null
        [IO.File]::WriteAllText((Join-Path $other "kept.txt"), "x")
        $removed = Remove-RunDirectory -Handle $handle -Path $other
        Assert-Condition -Condition ($removed -eq $false -and (Test-Path -LiteralPath (Join-Path $other "kept.txt"))) `
            -Message "Harness check 'a directory this run did not create' deleted it."
    }
    finally {
        $handle.Dispose()
    }
    $handle = [BriosaRunDirectory]::Create("$held-2")
    [IO.File]::WriteAllText((Join-Path "$held-2" "own.txt"), "x")
    Assert-Condition -Condition ((Remove-RunDirectory -Handle $handle -Path "$held-2") -eq $true -and -not (Test-Path -LiteralPath "$held-2")) `
        -Message "Harness check 'a directory this run created and holds' was not deleted."
    # The packaged test results are saved into a new directory and never over a file.
    $savedFrom = Join-Path $harnessRoot "test-results"
    [IO.Directory]::CreateDirectory((Join-Path $savedFrom "attachments")) | Out-Null
    [IO.File]::WriteAllText((Join-Path $savedFrom "packaged-cli.trx"), "new")
    [IO.File]::WriteAllText((Join-Path $savedFrom "attachments\a.txt"), "a")
    $savedTo = Join-Path $harnessRoot "diagnostics\packaged-cli-tests"
    Save-PackagedTestResults -Results $savedFrom -Destination $savedTo
    Assert-Condition -Condition ([IO.File]::ReadAllText((Join-Path $savedTo "packaged-cli.trx")) -ceq "new" -and
        [IO.File]::ReadAllText((Join-Path $savedTo "attachments\a.txt")) -ceq "a") `
        -Message "Harness check 'saving the packaged test results' did not copy them."
    [IO.File]::WriteAllText((Join-Path $savedTo "packaged-cli.trx"), "earlier")
    Assert-Rejected "saving over existing test results" { Save-PackagedTestResults -Results $savedFrom -Destination $savedTo } "*could not be created as a new directory*"
    Assert-Condition -Condition ([IO.File]::ReadAllText((Join-Path $savedTo "packaged-cli.trx")) -ceq "earlier") `
        -Message "Harness check 'saving over existing test results' overwrote them."
    Write-Host "Passed harness checks: bounded MCP requests and shutdown, strict JSON-RPC shapes and CLI output, envelope server identity, exact standard error, frame result, result-file ownership, profile probe, real results directory, run directory ownership, saved test results ($($stopwatch.ElapsedMilliseconds) ms)"
}

# --- Scenarios against the packaged server ------------------------------------------

function Invoke-UnreachableScenarios {
    # No Briosa server at all: the CLI reports it, and the MCP server still starts,
    # initializes and lists its tools (docs/operations/briosa-mcp.md, what works).
    $run = Invoke-Cli "status-unreachable" @("status", "--endpoint", $endpoint)
    $status = Read-Envelope $run "status" "server_unreachable" 4 "/briosa.DiscoveryService/GetServerInfo" "UNAVAILABLE" -Unreachable
    Assert-Condition -Condition ($status.failure.diagnostic_code -ceq "transport-unavailable" -and $null -eq $status.data) `
        -Message "status without a server did not report it unreachable."
    $mcp = Start-Mcp
    try {
        $initialize = Invoke-Mcp $mcp 1 "initialize" ([ordered]@{ protocolVersion = "2025-11-25"; capabilities = [ordered]@{}; clientInfo = [ordered]@{ name = "briosa-cli-scenarios"; version = "1.0.0" } })
        Assert-Condition -Condition ($initialize.protocolVersion -ceq "2025-11-25") -Message "The MCP server did not initialize without a Briosa server."
        Send-McpNotification $mcp "notifications/initialized"
        $tools = Invoke-Mcp $mcp 2 "tools/list" ([ordered]@{})
        Assert-Condition -Condition ((@($tools.tools | ForEach-Object name) -join ',') -ceq ($mcpTools -join ',')) `
            -Message "The MCP server did not list its tools without a Briosa server."
        $unreachable = Invoke-McpTool $mcp 3 "briosa_status" ([ordered]@{}) "server_unreachable" $true $false `
            "/briosa.DiscoveryService/GetServerInfo" "UNAVAILABLE" -Unreachable
        Assert-Condition -Condition ($unreachable.mcp.notice.StartsWith("Nothing was sent: the Briosa server could not be reached", [StringComparison]::Ordinal)) `
            -Message "briosa_status without a server did not say that nothing was sent."
    }
    finally {
        $null = Stop-Mcp $mcp
    }
    Assert-McpSession $mcp @("briosa-cli mcp: briosa_status: server_unreachable (transport-unavailable)")
    Write-Host "Passed CLI and MCP scenarios without a Briosa server: status unreachable; MCP initialize, tools/list"
}

function Invoke-LongPathScenario {
    # The packaged CLI from a folder that puts Briosa.Cli.deps.json at 260 characters. From
    # 260 to 265, the .NET host of an executable without long-path awareness writes two
    # lines of its own to standard error, naming the folder, before the CLI runs (#519).
    # Windows honours that awareness only where long paths are enabled.
    $fileSystem = Get-ItemProperty -LiteralPath "HKLM:\SYSTEM\CurrentControlSet\Control\FileSystem" -ErrorAction SilentlyContinue
    if ($null -eq $fileSystem -or $fileSystem.PSObject.Properties.Name -cnotcontains "LongPathsEnabled" -or
        $fileSystem.LongPathsEnabled -ne 1) {
        Write-Host ("Skipped the CLI check from a 260-character package path: Windows long paths are not enabled " +
            "on this machine (LongPathsEnabled is not 1), so Windows ignores the executables' long-path awareness.")
        $skippedScenarios.Add("the CLI check from a 260-character package path, because Windows long paths are not enabled")
        return
    }
    # The host measures its path in the final form Windows reports, so the folder is sized
    # from the run directory's final path.
    $depsName = "Briosa.Cli.deps.json"
    $deepRoot = Join-Path ([BriosaRunDirectory]::FinalPath($temporaryRootHandle)) "long-path"
    $folderLength = 260 - $depsName.Length - 1
    if ($folderLength - $deepRoot.Length -lt 2) {
        throw "The run directory's path is too long to hold a folder that puts $depsName at 260 characters."
    }
    $folder = $deepRoot
    while ($folderLength - $folder.Length -gt 101) {
        $folder = Join-Path $folder ("p" * 50)
    }
    $folder = Join-Path $folder ("p" * ($folderLength - $folder.Length - 1))
    Assert-Condition -Condition ((Join-Path $folder $depsName).Length -eq 260) `
        -Message "The long-path package folder does not put $depsName at 260 characters."
    try {
        # The package root's files: the CLI and everything its deps.json names.
        [IO.Directory]::CreateDirectory($folder) | Out-Null
        foreach ($file in @(Get-ChildItem -LiteralPath $packageRoot -File)) {
            [IO.File]::Copy($file.FullName, (Join-Path $folder $file.Name))
        }
        $executable = Join-Path $folder "Briosa.Cli.exe"
        $run = Invoke-Cli "status-long-path" @("status", "--endpoint", $endpoint) -Executable $executable
        $status = Read-Envelope $run "status" "server_unreachable" 4 "/briosa.DiscoveryService/GetServerInfo" "UNAVAILABLE" -Unreachable
        Assert-Condition -Condition ($null -ne $status.failure -and
            (Test-HarnessReportText $status.failure.diagnostic_code "transport-unavailable") -and $null -eq $status.data) `
            -Message "CLI scenario 'status-long-path' did not report the server unreachable with transport-unavailable."
        $run = Invoke-Cli "version-long-path" @("version") -Executable $executable
        $version = $run.Output | ConvertFrom-Json
        Assert-Condition -Condition ($run.ExitCode -eq 0 -and $run.Error.Length -eq 0 -and $version.command -ceq "version" -and
            $version.outcome -ceq "succeeded") `
            -Message "CLI scenario 'version-long-path' did not succeed with empty standard error."
    }
    finally {
        if (Test-Path -LiteralPath $deepRoot) {
            [IO.Directory]::Delete($deepRoot, $true)
        }
    }
    Write-Host "Passed the packaged CLI from a folder that puts $depsName at 260 characters: status wrote only its own standard error line, version none"
}

$sdkLifecycleService = "/briosa.SpatialAnalyzerSdkLifecycle"
$applicationLifecycleService = "/briosa.SpatialAnalyzerLifecycle"
$applicationLifecycleRead = "$applicationLifecycleService/GetSpatialAnalyzerState"

function Read-CliLifecycle {
    param([Parameter(Mandatory)][string]$Name)

    $run = Invoke-Cli $Name @("lifecycle", "status", "--endpoint", $endpoint)
    $state = Read-Envelope $run "lifecycle status" "succeeded" 0 $applicationLifecycleRead "OK"
    Assert-Condition ($null -eq $state.execution -and $null -eq $state.data.request -and
        $state.data.lifecycle_version -eq 1) "The lifecycle read did not return its state snapshots."
    return $state
}

function Invoke-CliLifecycleChange {
    param(
        [Parameter(Mandatory)][string]$Action,
        [Parameter(Mandatory)][string]$Rpc,
        [int]$Generation,
        [string]$Outcome = "succeeded",
        [int]$ExitCode = 0,
        [string]$Status = "OK",
        [string]$Diagnostic
    )

    $cliArgs = @("lifecycle", $Action, "--allow", "sdk-lifecycle", "--endpoint", $endpoint)
    if ($PSBoundParameters.ContainsKey("Generation")) {
        $cliArgs += @("--expected-sdk-generation", [string]$Generation)
    }

    $run = Invoke-Cli $Action $cliArgs
    $sent = $Outcome -ne "rejected_locally"
    $method = if ($sent) { "$sdkLifecycleService/$Rpc" } else { "$sdkLifecycleService/GetSpatialAnalyzerSdkState" }
    $change = Read-Envelope $run "lifecycle $Action" $Outcome $ExitCode $method $Status
    Assert-Condition ($null -eq $change.execution -and ($null -eq $change.failure -or $null -eq $change.failure.kind) -and
        $change.data.request.rpc -ceq $Rpc -and [object]::Equals($change.data.request.request_sent, $sent) -and
        ($change.data.allowed -join ',') -ceq "sdk-lifecycle") "The SDK lifecycle request facts differ for $Rpc."
    if ($Diagnostic) {
        Assert-Condition ($change.failure.diagnostic_code -ceq $Diagnostic) "The SDK lifecycle diagnostic differs for $Rpc."
    }

    return $change
}

function Start-CliSdk {
    $before = Read-CliLifecycle "sdk-before-start"
    Assert-Condition ($before.data.sdk_state.sdk_state -ceq "SPATIAL_ANALYZER_SDK_STATE_STOPPED" -and
        $before.data.spatial_analyzer_state.application_state -ceq "SPATIAL_ANALYZER_APPLICATION_STATE_RUNNING") -Message "The fake station did not start with an observed application and a stopped SDK."
    $started = Invoke-CliLifecycleChange "start-spatial-analyzer-sdk" "StartSpatialAnalyzerSdk"
    Assert-HarnessFakeWorker $workerProofPath $smokeWorkerExe
    return $started
}

function Stop-CliSdk {
    param([Parameter(Mandatory)][int]$Generation)

    $stopped = Invoke-CliLifecycleChange "stop-spatial-analyzer-sdk" "StopSpatialAnalyzerSdk" -Generation $Generation
    Assert-Condition ($stopped.data.sdk_state.sdk_state -ceq "SPATIAL_ANALYZER_SDK_STATE_STOPPED") "The SDK did not stop."
}

function Assert-FakeLifecycleArrivals([int]$ApplicationReads, [int]$SdkRuns, [int]$ApplicationRuns, [string]$Phase, [switch]$ConnectFailure) {
    $audit = Join-Path $scenarioRoot 'server.stdout.log'
    $arrival = '\bLifecycleAuditLogger\[1303\] LifecycleRpcStarted .*\bRpc=(StartSpatialAnalyzerSdk|ConnectToSpatialAnalyzer|StopSpatialAnalyzerSdk|RecoverSpatialAnalyzerSdk|ReconnectToSpatialAnalyzer|LaunchSpatialAnalyzer|CloseOwnedSpatialAnalyzer)(?: |$)'
    $read = '\bUnaryCallAuditInterceptor\[1601\] UnaryCallCompleted .*\bRpc=GetSpatialAnalyzerState(?: |$)'
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        $lines = Get-Content -LiteralPath $audit
        $observed = @($lines -cmatch $read).Count
        if ($observed -lt $ApplicationReads) { Start-Sleep -Milliseconds 100 }
    } until ($observed -ge $ApplicationReads -or $timer.Elapsed.TotalSeconds -ge 5)
    # The final read follows every change in this phase. Its audit line is a
    # fence for the queued lifecycle arrivals, including unjournaled requests.
    Assert-Condition ($observed -eq $ApplicationReads) "The packaged lifecycle read count differed after $Phase."
    $counts = @{}
    foreach ($line in $lines) {
        if ($line -cmatch $arrival) { $counts[$Matches[1]]++ }
    }
    foreach ($rpc in @('StartSpatialAnalyzerSdk', 'ConnectToSpatialAnalyzer', 'StopSpatialAnalyzerSdk',
            'LaunchSpatialAnalyzer', 'CloseOwnedSpatialAnalyzer', 'RecoverSpatialAnalyzerSdk', 'ReconnectToSpatialAnalyzer')) {
        $expected = switch -CaseSensitive ($rpc) {
            'LaunchSpatialAnalyzer' { $ApplicationRuns }
            'CloseOwnedSpatialAnalyzer' { if ($ConnectFailure) { 0 } else { $ApplicationRuns } }
            'StopSpatialAnalyzerSdk' { if ($ConnectFailure) { 0 } else { $SdkRuns } }
            'RecoverSpatialAnalyzerSdk' { 0 }
            'ReconnectToSpatialAnalyzer' { 0 }
            default { $SdkRuns }
        }
        Assert-Condition ([int]$counts[$rpc] -eq $expected) "Expected $expected $rpc arrivals after $Phase. Observed $([int]$counts[$rpc])."
    }
}

function Assert-FakeLifecycleTimings($Rows, $Replies) {
    $info = '/briosa.DiscoveryService/GetServerInfo'
    $capabilities = '/briosa.DiscoveryService/ListCapabilities'
    $sdkRead = '/briosa.SpatialAnalyzerSdkLifecycle/GetSpatialAnalyzerSdkState'
    $appRead = '/briosa.SpatialAnalyzerLifecycle/GetSpatialAnalyzerState'
    foreach ($row in $Rows) {
        if ($row.command -cin @('lifecycle status', 'briosa_lifecycle_status')) {
            $expected = @($info, $capabilities, $sdkRead, $appRead)
        }
        elseif ($row.Contains('request') -and $null -ne $row.request) {
            $expected = @($info, $capabilities)
            if ($row.request.rpc -ceq 'ConnectToSpatialAnalyzer') { $expected += $appRead }
            if ($row.request.rpc -cnotin @('LaunchSpatialAnalyzer', 'CloseOwnedSpatialAnalyzer')) { $expected += $sdkRead }
            $expected += @($row.transport.method, $info, $sdkRead)
        }
        else { continue }

        $timings = $row.grpc_requests
        $wireTimings = $Replies[[int]$row.step].envelope.data.grpc_requests
        Assert-Condition ($timings -is [object[]] -and ($timings.method -join ',') -ceq ($expected -join ',') -and
            $wireTimings -is [object[]] -and $wireTimings.Length -eq $expected.Count) 'Lifecycle gRPC dispatch order differed.'
        for ($index = 0; $index -lt $expected.Count; $index++) {
            $timing = $timings[$index]
            $source = $wireTimings[$index]
            $expectedStatus = if ($timing.method -ceq $row.transport.method) { $row.transport.status } else { 'OK' }
            Assert-Condition ($timing.Count -eq 3 -and $source.Count -eq 3 -and $timing.method -ceq $source.method -and
                $timing.status -ceq $expectedStatus -and $timing.status -ceq $source.status -and
                $timing.elapsed_milliseconds -eq $source.elapsed_milliseconds -and
                ([double]::IsFinite($timing.elapsed_milliseconds)) -and $timing.elapsed_milliseconds -ge 0) 'Lifecycle timing projection differed from the reply.'
        }
    }
}

function Assert-FakeLifecycleTimingHandoffs($Scenario, $Rows, $Replies, $FreshObservation) {
    # Replay actual packaged replies in memory. Only Connect's reply changes.
    # A fresh grant-free read follows both phases, so it can corroborate either.
    $mutations = [ordered]@{
        'missing array' = { param($Envelope) $Envelope.data.Remove('grpc_requests') }
        'extra member' = { param($Envelope, $Change) $Change.extra = 'fixture' }
        'unexpected method' = { param($Envelope, $Change) $Change.method = '/briosa.SpatialAnalyzerSdkLifecycle/StopSpatialAnalyzerSdk' }
        'unknown auxiliary method' = { param($Envelope) $Envelope.data.grpc_requests[0].method = 'private/raw-job-text' }
        'unknown auxiliary status' = { param($Envelope)
            $Envelope.data.server_info_read = 'before_request'
            $Envelope.data.grpc_requests[-1].status = 'private/raw-job-text'
            $Envelope.warnings = @(@{ code = 'lifecycle-refresh-failed' })
        }
        'failed prerequisite' = { param($Envelope) $Envelope.data.grpc_requests[2].status = 'UNAVAILABLE' }
        'failed refresh reported complete' = { param($Envelope) $Envelope.data.grpc_requests[-1].status = 'UNAVAILABLE' }
        'refresh failure warning reported complete' = { param($Envelope) $Envelope.warnings = @(@{ code = 'lifecycle-refresh-failed' }) }
        'change alone' = { param($Envelope, $Change) $Envelope.data.grpc_requests = @($Change) }
        'reversed timing order' = { param($Envelope) [array]::Reverse($Envelope.data.grpc_requests) }
        'duplicate changing method' = { param($Envelope, $Change) $Envelope.data.grpc_requests += $Change }
        'negative duration' = { param($Envelope, $Change) $Change.elapsed_milliseconds = -1 }
        'non-numeric duration' = { param($Envelope, $Change) $Change.elapsed_milliseconds = '1.25' }
        'change reported as unsent' = { param($Envelope) $Envelope.data.request.request_sent = $false }
        'stale MCP handoff' = { param($Envelope) $Envelope.data.Remove('grpc_requests') }
    }
    foreach ($surface in @('CLI', 'MCP')) {
        $phase = @($Rows | Where-Object { $_.surface -ceq $surface -and $Replies.ContainsKey([int]$_.step) } | Select-Object -First 4)
        foreach ($mutation in $mutations.GetEnumerator()) {
            $staleHandoff = $mutation.Key -ceq 'stale MCP handoff'
            if ($staleHandoff -and $surface -ceq 'CLI') { continue }
            $handoff = if ($staleHandoff) { $Replies[5] } else { $FreshObservation }
            $evidence = New-CliLifecycleEvidence
            $replay = @{} + $Scenario
            $replay.Evidence = $evidence
            $replay.RunState = @{}
            $replay.AfterStart = {}
            $replay.EndMcp = {}
            $replay.Transport = {
                param($ReplaySurface, $Spec, $Arguments, $Id)
                if ($Id -eq 5 -and $ReplaySurface -ceq 'CLI' -and $Spec.command -ceq 'lifecycle status') { return $handoff }
                if ($Id -gt 4 -or $ReplaySurface -cne $surface) { throw 'The timing replay dispatched beyond the expected phase.' }
                $row = $phase[$Id - 1]
                $command = if ($surface -ceq 'MCP') { $Spec.tool } else { $Spec.command }
                if ($command -cne $row.command) { throw 'The timing replay dispatched an unexpected command.' }
                $reply = $Replies[[int]$row.step]
                if ($Id -ne 4) { return $reply }
                $corrupt = ConvertFrom-CliSmokeJson ($reply | ConvertTo-Json -Depth 16 -Compress)
                $change = $corrupt.envelope.data.grpc_requests | Where-Object { $_.method -ceq $Spec.method }
                & $mutation.Value $corrupt.envelope $change
                return $corrupt
            }
            $failure = $null
            try { Invoke-CliLifecycleScenario @replay -Surface $surface }
            catch { $failure = $_ }
            $expectedMessage = " The CLI reported outcome '$($phase[3].outcome)' for '$($phase[3].command)'. Do not send it again."
            Assert-Condition ($null -ne $failure -and $evidence.failed_check -ceq 'response' -and $evidence.failed_step -eq 4 -and
                $evidence.calls.Count -eq 5 -and $null -eq $evidence.calls[3].grpc_requests -and
                $evidence.handoff.passed -eq (-not $staleHandoff) -and $evidence.handoff.step -eq 5 -and $evidence.handoff.changes_sent -eq 0 -and
                $evidence.calls[4].command -ceq 'lifecycle status' -and
                $evidence.calls[4].grpc_requests.Count -eq 4 -and
                (Test-CliSmokeEqual (Get-CliLifecycleHandoffText $replay.RunState) $expectedMessage)) "Timing replay accepted $($mutation.Key) on $surface."
        }
    }
}

function Invoke-LicensedLifecycleFakeScenario([string]$Run, [switch]$ConnectFailure) {
    . (Join-Path $PSScriptRoot 'Invoke-CliSmoke.ps1')
    . (Join-Path $PSScriptRoot 'Invoke-CliLifecycle.ps1')
    Assert-Condition ((Get-CliLifecycleDiagnostic 'worker-execution-watchdog-timeout') -ceq 'worker-execution-watchdog-timeout' -and
        $null -eq (Get-CliLifecycleDiagnostic 'worker-watchdog-timeout') -and
        $null -eq (Get-CliLifecycleDiagnostic 'unknown-server-code')) "Lifecycle evidence must preserve only reviewed diagnostics."
    $wire = @{
        run = $Run; endpoint = $endpoint; exe = $cliExecutable
        local_app_data = Join-Path $defaultProfile 'AppData\Local'
        mcp = $null; mcp_exit_code = $null
    }
    $evidence = New-CliLifecycleEvidence
    $replies = @{}
    $scenario = @{
        Run = $Run; Endpoint = $endpoint; Package = (Read-CliLifecyclePackage $packageRoot).identity; Evidence = $evidence
        RunState = @{}
        Transport = {
            param($Surface, $Spec, $Arguments, $Id)
            $reply = Invoke-CliLifecycleWire $wire $Surface $Spec $Arguments $Id
            $replies[[int]$Id] = $reply
            $reply
        }
        AfterStart = { Assert-HarnessFakeWorker $workerProofPath $smokeWorkerExe }
        EndMcp = { if ($wire.mcp) { Stop-CliLifecycleMcp $wire } }
    }
    $scenarioFailure = $null
    try {
        Invoke-CliLifecycleScenario @scenario -Surface CLI
        if ($Run -ceq 'A') {
            Assert-FakeLifecycleArrivals 4 1 0 'CLI'
            Invoke-CliLifecycleScenario @scenario -Surface CLI -ObserveOnly
            Start-CliLifecycleMcp $wire $evidence {}
            Invoke-CliLifecycleScenario @scenario -Surface MCP
            Assert-FakeLifecycleArrivals 9 2 0 'MCP'
        }
    }
    catch { $scenarioFailure = $_ }
    finally {
        if ($wire.mcp) {
            try { Stop-CliLifecycleMcp $wire }
            catch { if (-not $scenarioFailure) { $scenarioFailure = $_ } }
        }
    }
    if ($ConnectFailure) {
        Assert-Condition ($null -ne $scenarioFailure -and $evidence.failed_check -ceq 'command_outcome' -and
            $evidence.calls[3].outcome -ceq 'lifecycle_failed' -and $evidence.calls[3].diagnostic_code -ceq 'sdk-connection-not-ready' -and
            $evidence.secondary_cleanup_diagnostic_codes.Count -eq 0 -and $evidence.handoff.passed -and
            $evidence.handoff.step -eq 5 -and $evidence.handoff.changes_sent -eq 0 -and
            $scenario.RunState.station_observation.sdk_state -ceq 'RUNNING' -and $scenario.RunState.station_observation.sdk_match -ceq 'yes' -and
            $scenario.RunState.station_observation.application_state -ceq 'RUNNING' -and $scenario.RunState.station_observation.application_match -ceq 'yes') 'Expected a failed Connect and a read-only handoff with both generations still running.'
        $expectedCommands = 'lifecycle status,lifecycle launch-spatial-analyzer,lifecycle start-spatial-analyzer-sdk,lifecycle connect-to-spatial-analyzer,lifecycle status'
        Assert-FakeLifecycleArrivals 3 1 1 'handoff' -ConnectFailure
    }
    else {
        if ($scenarioFailure) {
            # The fixture keeps its projected rows only in memory.
            Write-Host ($evidence.calls | ConvertTo-Json -Depth 10 -Compress)
            throw $scenarioFailure
        }
        $expectedCommands = if ($Run -ceq 'A') {
            'lifecycle status,ops describe,lifecycle start-spatial-analyzer-sdk,lifecycle connect-to-spatial-analyzer,lifecycle status,call,lifecycle stop-spatial-analyzer-sdk,lifecycle status,lifecycle status,mcp,initialize,notifications/initialized,briosa_lifecycle_status,briosa_describe_operation,briosa_start_spatial_analyzer_sdk,briosa_connect_to_spatial_analyzer,briosa_lifecycle_status,briosa_query,briosa_stop_spatial_analyzer_sdk,briosa_lifecycle_status'
        } else {
            Assert-FakeLifecycleArrivals 4 1 1 'CLI'
            'lifecycle status,lifecycle launch-spatial-analyzer,lifecycle start-spatial-analyzer-sdk,lifecycle connect-to-spatial-analyzer,lifecycle stop-spatial-analyzer-sdk,lifecycle status,lifecycle close-owned-spatial-analyzer,lifecycle status'
        }
    }
    Assert-Condition (($evidence.calls.command -join ',') -ceq $expectedCommands -and
        @($evidence.calls | Where-Object { $null -eq $_.duration_ms }).Count -eq 0) 'The lifecycle sequence or whole-command timings differed.'
    Assert-FakeLifecycleTimings $evidence.calls $replies
    if ($Run -ceq 'A') {
        $freshObservation = Invoke-CliLifecycleWire $wire 'CLI' @{ command = 'lifecycle status' } @{} 0
        Assert-FakeLifecycleTimingHandoffs $scenario $evidence.calls $replies $freshObservation
    }
    if ($Run -ceq 'B' -and -not $ConnectFailure) {
        Assert-ApplicationArrivals 1
    }
}

function Invoke-SdkLifecycleCli {
    param([ValidateSet("ready", "exit", "watchdog", "reconnect", "runtime-match", "runtime-mismatch")]
        [string]$Case = "ready")

    $started = Start-CliSdk
    $generation = $started.data.sdk_state.sdk_generation
    if ($Case -cin @("runtime-match", "runtime-mismatch")) {
        Assert-Condition ($started.data.server_info.connected_spatial_analyzer_identity.source -ceq
            "RUNTIME_IDENTITY_EVIDENCE_SOURCE_UNAVAILABLE") "Connected SpatialAnalyzer evidence was present before the probe."
    }

    if ($Case -ceq "reconnect") {
        $connect = Invoke-CliLifecycleChange "connect-to-spatial-analyzer" "ConnectToSpatialAnalyzer" -Generation $generation -Outcome "lifecycle_failed" -ExitCode 14 -Status "UNAVAILABLE" -Diagnostic "sdk-connection-not-ready"
        $reconnect = Invoke-CliLifecycleChange "reconnect-to-spatial-analyzer" "ReconnectToSpatialAnalyzer" -Generation $generation -Outcome "lifecycle_failed" -ExitCode 14 -Status "UNAVAILABLE" -Diagnostic "sdk-connection-not-ready"
        Assert-Condition ($connect.data.sdk_state.sdk_generation -eq $generation -and
            $reconnect.data.sdk_state.sdk_generation -eq $generation -and
            $reconnect.data.request.failure_kind -ceq "SPATIAL_ANALYZER_SDK_LIFECYCLE_FAILURE_KIND_SDK_CONNECTION_FAILED") -Message "Reconnect did not report the typed failure on the same live generation."
        Stop-CliSdk $generation

        # The console sink queues records in order. Wait for the subsequent Stop
        # arrival before counting the Reconnect events in this isolated server.
        $audit = Join-Path $scenarioRoot "server.stdout.log"
        $arrivalPattern = '\bLifecycleAuditLogger\[1303\] LifecycleRpcStarted .*\bRpc=(ReconnectToSpatialAnalyzer|StopSpatialAnalyzerSdk)(?: |$)'
        $clock = [Diagnostics.Stopwatch]::StartNew()
        do {
            $arrivals = @(Select-String -LiteralPath $audit -CaseSensitive -Pattern $arrivalPattern)
            $stopSeen = @($arrivals | Where-Object { $_.Matches[0].Groups[1].Value -ceq "StopSpatialAnalyzerSdk" }).Count -eq 1
            if (-not $stopSeen) { Start-Sleep -Milliseconds 100 }
        } until ($stopSeen -or $clock.Elapsed.TotalSeconds -ge 5)
        Assert-Condition $stopSeen "The packaged server did not record the Stop after Reconnect."
        $reconnectCount = @($arrivals | Where-Object { $_.Matches[0].Groups[1].Value -ceq "ReconnectToSpatialAnalyzer" }).Count
        Assert-Condition ($reconnectCount -eq 1) "Expected one $sdkLifecycleService/ReconnectToSpatialAnalyzer arrival, found $reconnectCount."
        return
    }

    if ($Case -ceq "runtime-mismatch") {
        $connect = Invoke-CliLifecycleChange "connect-to-spatial-analyzer" "ConnectToSpatialAnalyzer" -Generation $generation -Outcome "lifecycle_failed" -ExitCode 14 -Status "FAILED_PRECONDITION" -Diagnostic "runtime-identity-not-ready"
        Assert-Condition ($connect.data.request.acceptance -ceq "accepted" -and
            $connect.data.server_info.connected_spatial_analyzer_identity.source -ceq "RUNTIME_IDENTITY_EVIDENCE_SOURCE_RUNTIME_VERIFICATION" -and
            $connect.data.server_info.connected_spatial_analyzer_identity.match_state -ceq "RUNTIME_IDENTITY_MATCH_STATE_MISMATCH" -and
            [object]::Equals($connect.data.server_info.ready_for_mp, $false)) "The runtime mismatch did not hold back readiness."
        Stop-CliSdk $generation
        return
    }

    $connected = Invoke-CliLifecycleChange "connect-to-spatial-analyzer" "ConnectToSpatialAnalyzer" -Generation $generation
    Assert-Condition ([object]::Equals($connected.data.sdk_state.ready_for_mp, $true)) "Connect did not reach readiness."
    if ($Case -ceq "runtime-match") {
        Invoke-RuntimeIdentityStatus $targetVersion $true "RUNTIME_IDENTITY_MATCH_STATE_EXACT_MATCH"
    }

    if ($Case -ceq "exit") {
        [IO.File]::WriteAllText($workerExitSignalPath, "exit")
        $deadline = [DateTimeOffset]::UtcNow.AddSeconds(30)
        do {
            $state = Read-CliLifecycle "after-worker-exit"
            if ($state.data.sdk_state.sdk_state -ceq "SPATIAL_ANALYZER_SDK_STATE_FAULTED") {
                break
            }

            Start-Sleep -Milliseconds 250
        } while ([DateTimeOffset]::UtcNow -lt $deadline)
        Assert-Condition ($null -ne $state.data.sdk_state.PSObject.Properties["last_incident"] -and
            $state.data.sdk_state.last_incident.termination_kind -ceq
            "SPATIAL_ANALYZER_SDK_TERMINATION_KIND_WORKER_PROCESS_EXITED") "The fake worker exit was not observed."
        [IO.File]::Delete($workerExitSignalPath)
        $replacement = Invoke-CliLifecycleChange "recover-spatial-analyzer-sdk" "RecoverSpatialAnalyzerSdk" -Generation $generation
        Assert-Condition ($replacement.data.sdk_state.sdk_generation -gt $generation) "Recover did not replace the generation."
        Stop-CliSdk $replacement.data.sdk_state.sdk_generation
        return
    }

    $call = Invoke-Cli "call-after-lifecycle-connect" @("call", $readOperation, "--json", "{}", "--endpoint", $endpoint)
    if ($Case -ceq "watchdog") {
        $fault = Read-Envelope $call "call" "started_outcome_unknown" 11 $readMethod "UNAVAILABLE"
        Assert-Condition ($fault.failure.diagnostic_code -ceq "worker-execution-watchdog-timeout") "The watchdog diagnostic was lost."
        Assert-Condition ($fault.failure.kind -ceq "OPERATION_FAILURE_KIND_WORKER_WATCHDOG_TIMEOUT") "The watchdog did not terminate dispatch."
        $recover = Invoke-CliLifecycleChange "recover-spatial-analyzer-sdk" "RecoverSpatialAnalyzerSdk" -Generation $generation -Outcome "rejected_locally" -ExitCode 3 -Diagnostic "lifecycle-operator-action-required"
        Assert-Condition ($recover.data.sdk_state.last_incident.termination_kind -ceq
            "SPATIAL_ANALYZER_SDK_TERMINATION_KIND_WATCHDOG_TERMINATED") "Recover did not observe the watchdog incident."
        return
    }

    $result = Read-Envelope $call "call" "succeeded" 0 $readMethod "OK"
    Assert-Frame $result.data.result "CLI after SDK lifecycle Connect"
    if ($Case -ceq "ready") {
        $stale = Invoke-CliLifecycleChange "stop-spatial-analyzer-sdk" "StopSpatialAnalyzerSdk" -Generation ($generation + 1) -Outcome "lifecycle_refused" -ExitCode 13 -Status "ABORTED" -Diagnostic "sdk-generation-stale"
        Assert-Condition ($stale.data.request.acceptance -ceq "not_accepted" -and
            $stale.data.sdk_state.sdk_generation -eq $generation) "The stale Stop did not preserve its refusal evidence."
    }

    Stop-CliSdk $generation
}

function Invoke-SdkLifecycleMcp {
    $mcp = Start-Mcp -AllowSdkLifecycle
    try {
        $initialize = Invoke-Mcp $mcp 1 "initialize" ([ordered]@{
            protocolVersion = "2025-11-25"
            capabilities = [ordered]@{}
            clientInfo = [ordered]@{ name = "briosa-cli-scenarios"; version = "1.0.0" }
        })
        Assert-Condition ($initialize.instructions.Contains("The sdk-lifecycle grant enables", [StringComparison]::Ordinal)) "The granted MCP session did not describe its permissions."
        Send-McpNotification $mcp "notifications/initialized"
        $tools = Invoke-Mcp $mcp 2 "tools/list" ([ordered]@{})
        $expectedTools = $mcpTools + $sdkLifecycleTools
        Assert-Condition (($tools.tools.name -join ',') -ceq ($expectedTools -join ',')) "The SDK tools differ from the granted surface."
        $before = Invoke-McpTool $mcp 3 "briosa_lifecycle_status" ([ordered]@{}) "succeeded" $false $false $applicationLifecycleRead "OK"
        Assert-Condition ($before.data.sdk_state.sdk_state -ceq "SPATIAL_ANALYZER_SDK_STATE_STOPPED") "The SDK was not stopped."
        $start = Invoke-McpTool $mcp 4 "briosa_start_spatial_analyzer_sdk" ([ordered]@{}) "succeeded" $false $false "$sdkLifecycleService/StartSpatialAnalyzerSdk" "OK"
        Assert-HarnessFakeWorker $workerProofPath $smokeWorkerExe
        $pin = [ordered]@{ expected_sdk_generation = $start.data.sdk_state.sdk_generation }
        $connect = Invoke-McpTool $mcp 5 "briosa_connect_to_spatial_analyzer" $pin "succeeded" $false $false "$sdkLifecycleService/ConnectToSpatialAnalyzer" "OK"
        Assert-Condition ([object]::Equals($connect.data.sdk_state.ready_for_mp, $true)) "The MCP Connect did not reach readiness."
        $query = Invoke-McpTool $mcp 6 "briosa_query" ([ordered]@{ operation_id = $readOperation; request = [ordered]@{} }) "succeeded" $false $false $readMethod "OK"
        Assert-Frame $query.data.result "MCP after SDK lifecycle Connect"
        $stop = Invoke-McpTool $mcp 7 "briosa_stop_spatial_analyzer_sdk" $pin "succeeded" $false $false "$sdkLifecycleService/StopSpatialAnalyzerSdk" "OK"
        Assert-Condition ($stop.data.sdk_state.sdk_state -ceq "SPATIAL_ANALYZER_SDK_STATE_STOPPED") "The MCP Stop did not stop the SDK."
        Assert-McpSession $mcp @("briosa-cli mcp: attached")
    }
    finally {
        Stop-Mcp $mcp | Out-Null
    }
}

function Assert-OwnedFakeApplication {
    param([Parameter(Mandatory)]$Reply)

    $state = $Reply.data.spatial_analyzer_state
    Assert-Condition ($Reply.data.request.request_sent -and $Reply.data.request.acceptance -ceq "accepted" -and
        $Reply.data.request.completion -ceq "ended" -and $Reply.data.request.effect -ceq "reached" -and
        $state.application_state -ceq "SPATIAL_ANALYZER_APPLICATION_STATE_RUNNING" -and
        $state.ownership -ceq "SPATIAL_ANALYZER_OWNERSHIP_SERVER_LAUNCHED" -and $state.application_generation -gt 0) `
        "The server did not report the launched fake application as its own."
    $children = @(Get-ChildProcessRecord $serverProcess.Id $serverStartTime |
        Where-Object { $_.ExecutablePath -ieq $fakeApplicationExecutable })
    Assert-Condition ($children.Count -eq 1) "The packaged server did not start exactly one process from the fake executable."
    return $state.application_generation
}

function Assert-ClosedFakeApplication {
    param([Parameter(Mandatory)]$Reply)

    $state = $Reply.data.spatial_analyzer_state
    Assert-Condition ($Reply.data.request.request_sent -and $Reply.data.request.acceptance -ceq "accepted" -and
        $Reply.data.request.completion -ceq "ended" -and $Reply.data.request.effect -ceq "reached" -and
        $state.application_state -ceq "SPATIAL_ANALYZER_APPLICATION_STATE_NOT_RUNNING" -and
        $state.ownership -ceq "SPATIAL_ANALYZER_OWNERSHIP_NONE" -and
        $null -eq $state.PSObject.Properties["application_generation"]) "The server did not report a completed normal close."
    $children = @(Get-ChildProcessRecord $serverProcess.Id $serverStartTime |
        Where-Object { $_.ExecutablePath -ieq $fakeApplicationExecutable })
    Assert-Condition ($children.Count -eq 0) "The fake application remained after Close."
}

function Assert-ApplicationArrivals {
    param([Parameter(Mandatory)][int]$Launches)

    $audit = Join-Path $scenarioRoot "server.stdout.log"
    $arrivalPattern = '\bLifecycleAuditLogger\[1303\] LifecycleRpcStarted .*\bRpc=(LaunchSpatialAnalyzer|CloseOwnedSpatialAnalyzer)(?: |$)'
    $terminalPattern = '\bLifecycleAuditLogger\[(1302|1304)\].*\bRpc=CloseOwnedSpatialAnalyzer(?: |$)'
    $clock = [Diagnostics.Stopwatch]::StartNew()
    do {
        $finished = @(Select-String -LiteralPath $audit -CaseSensitive -Pattern $terminalPattern).Count -gt 0
        if (-not $finished) { Start-Sleep -Milliseconds 100 }
    } until ($finished -or $clock.Elapsed.TotalSeconds -ge 5)
    Assert-Condition $finished "The packaged server did not log the Close result."
    $arrivals = @(Select-String -LiteralPath $audit -CaseSensitive -Pattern $arrivalPattern)
    $launchCount = @($arrivals | Where-Object { $_.Matches[0].Groups[1].Value -ceq "LaunchSpatialAnalyzer" }).Count
    $closeCount = @($arrivals | Where-Object { $_.Matches[0].Groups[1].Value -ceq "CloseOwnedSpatialAnalyzer" }).Count
    Assert-Condition ($launchCount -eq $Launches -and $closeCount -eq 1) "The packaged application lifecycle RPC counts differed."
}

function Invoke-ApplicationLifecycleCli {
    $before = Read-CliLifecycle "application-before-launch"
    Assert-Condition ($before.data.sdk_state.sdk_state -ceq "SPATIAL_ANALYZER_SDK_STATE_STOPPED" -and
        $before.data.spatial_analyzer_state.application_state -ceq "SPATIAL_ANALYZER_APPLICATION_STATE_NOT_RUNNING") `
        "The fake station did not start with a stopped SDK and an absent application."
    $run = Invoke-Cli "launch-spatial-analyzer" @("lifecycle", "launch-spatial-analyzer", "--start-minimized",
        "--allow", "application-lifecycle", "--endpoint", $endpoint)
    $launched = Read-Envelope $run "lifecycle launch-spatial-analyzer" "succeeded" 0 "$applicationLifecycleService/LaunchSpatialAnalyzer" "OK"
    $generation = Assert-OwnedFakeApplication $launched
    $run = Invoke-Cli "close-owned-spatial-analyzer" @("lifecycle", "close-owned-spatial-analyzer",
        "--expected-application-generation", [string]$generation, "--allow", "application-lifecycle", "--endpoint", $endpoint)
    $closed = Read-Envelope $run "lifecycle close-owned-spatial-analyzer" "succeeded" 0 "$applicationLifecycleService/CloseOwnedSpatialAnalyzer" "OK"
    Assert-ClosedFakeApplication $closed
    Assert-ApplicationArrivals 1
}

function Invoke-ApplicationLifecycleMcp {
    $mcp = Start-Mcp -AllowApplicationLifecycle
    $initializeArguments = [ordered]@{
        protocolVersion = "2025-11-25"
        capabilities = [ordered]@{}
        clientInfo = [ordered]@{ name = "briosa-cli-scenarios"; version = "1.0.0" }
    }
    try {
        $initialize = Invoke-Mcp $mcp 1 "initialize" $initializeArguments
        Assert-Condition ($initialize.instructions.Contains("The application-lifecycle grant enables", [StringComparison]::Ordinal)) `
            "The MCP server did not describe the application grant."
        Send-McpNotification $mcp "notifications/initialized"
        $tools = Invoke-Mcp $mcp 2 "tools/list" ([ordered]@{})
        Assert-Condition (($tools.tools.name -join ',') -ceq (($mcpTools + $applicationLifecycleTools) -join ',')) `
            "The application grant enabled a different set of tools."
        $launched = Invoke-McpTool $mcp 3 "briosa_launch_spatial_analyzer" ([ordered]@{ start_minimized = $true }) `
            "succeeded" $false $false "$applicationLifecycleService/LaunchSpatialAnalyzer" "OK"
        $generation = Assert-OwnedFakeApplication $launched
        $closed = Invoke-McpTool $mcp 4 "briosa_close_owned_spatial_analyzer" `
            ([ordered]@{ expected_application_generation = $generation }) "succeeded" $false $false `
            "$applicationLifecycleService/CloseOwnedSpatialAnalyzer" "OK"
        Assert-ClosedFakeApplication $closed
        Assert-McpSession $mcp @("briosa-cli mcp: attached")
    }
    finally {
        Stop-Mcp $mcp | Out-Null
    }

    $mcp = Start-Mcp -AllowSdkLifecycle -AllowApplicationLifecycle
    try {
        $null = Invoke-Mcp $mcp 1 "initialize" $initializeArguments
        Send-McpNotification $mcp "notifications/initialized"
        $tools = Invoke-Mcp $mcp 2 "tools/list" ([ordered]@{})
        Assert-Condition (($tools.tools.name -join ',') -ceq (($mcpTools + $sdkLifecycleTools + $applicationLifecycleTools) -join ',')) `
            "Both lifecycle grants did not enable the expected thirteen tools."
        Assert-McpSession $mcp @()
    }
    finally {
        Stop-Mcp $mcp | Out-Null
    }

    Assert-ApplicationArrivals 1
}

function Invoke-CloseAfterSdkAssociation {
    $run = Invoke-Cli "launch-for-sdk-association" @("lifecycle", "launch-spatial-analyzer",
        "--allow", "application-lifecycle", "--endpoint", $endpoint)
    $launched = Read-Envelope $run "lifecycle launch-spatial-analyzer" "succeeded" 0 "$applicationLifecycleService/LaunchSpatialAnalyzer" "OK"
    $applicationGeneration = Assert-OwnedFakeApplication $launched

    $first = Start-CliSdk
    Stop-CliSdk $first.data.sdk_state.sdk_generation
    $second = Start-CliSdk
    $sdkGeneration = $second.data.sdk_state.sdk_generation
    $null = Invoke-CliLifecycleChange "connect-to-spatial-analyzer" "ConnectToSpatialAnalyzer" -Generation $sdkGeneration
    Assert-Condition ($sdkGeneration -ne $applicationGeneration) "The SDK and application test generations must differ."

    $mcp = Start-Mcp -AllowSdkLifecycle -AllowApplicationLifecycle
    try {
        $null = Invoke-Mcp $mcp 1 "initialize" ([ordered]@{
            protocolVersion = "2025-11-25"
            capabilities = [ordered]@{}
            clientInfo = [ordered]@{ name = "briosa-cli-scenarios"; version = "1.0.0" }
        })
        Send-McpNotification $mcp "notifications/initialized"
        $started = Invoke-McpTool $mcp 2 "briosa_start_spatial_analyzer_sdk" ([ordered]@{}) "lifecycle_refused" $true $false `
            "$sdkLifecycleService/StartSpatialAnalyzerSdk" "FAILED_PRECONDITION"
        $shown = $started.data.sdk_state
        Assert-Condition ($started.failure.diagnostic_code -ceq "sdk-already-active" -and
            $null -eq $started.data.spatial_analyzer_state -and $shown.sdk_generation -eq $sdkGeneration -and
            $shown.application_generation -eq $applicationGeneration) "The SDK tool did not show the associated application generation."

        $null = Invoke-McpTool $mcp 3 "briosa_stop_spatial_analyzer_sdk" ([ordered]@{ expected_sdk_generation = $shown.sdk_generation }) `
            "succeeded" $false $false "$sdkLifecycleService/StopSpatialAnalyzerSdk" "OK"
        $closed = Invoke-McpTool $mcp 4 "briosa_close_owned_spatial_analyzer" `
            ([ordered]@{ expected_application_generation = $shown.application_generation }) "succeeded" $false $false `
            "$applicationLifecycleService/CloseOwnedSpatialAnalyzer" "OK"
        Assert-ClosedFakeApplication $closed
        Assert-McpSession $mcp @("briosa-cli mcp: attached",
            "briosa-cli mcp: briosa_start_spatial_analyzer_sdk: lifecycle_refused (sdk-already-active)")
    }
    finally {
        Stop-Mcp $mcp | Out-Null
    }

    Assert-ApplicationArrivals 1
}

function Invoke-ExternalApplicationCloseRefusal {
    $external = Read-CliLifecycle "external-application-before-close"
    $state = $external.data.spatial_analyzer_state
    Assert-Condition ($state.application_state -ceq "SPATIAL_ANALYZER_APPLICATION_STATE_RUNNING" -and
        $state.ownership -ceq "SPATIAL_ANALYZER_OWNERSHIP_EXTERNAL") "The fake application did not appear as external."
    $run = Invoke-Cli "close-external-fake-application" @("lifecycle", "close-owned-spatial-analyzer",
        "--expected-application-generation", [string]$state.application_generation, "--allow", "application-lifecycle",
        "--endpoint", $endpoint)
    $refused = Read-Envelope $run "lifecycle close-owned-spatial-analyzer" "lifecycle_refused" 13 `
        "$applicationLifecycleService/CloseOwnedSpatialAnalyzer" "FAILED_PRECONDITION" -StandardErrorCode "spatial-analyzer-not-owned"
    Assert-Condition ($refused.failure.diagnostic_code -ceq "spatial-analyzer-not-owned" -and
        $refused.data.request.acceptance -ceq "not_accepted" -and $refused.data.request.effect -ceq "not_reached") `
        "Close did not report the expected ownership refusal."
    $survivor = Get-Process -Id $fakeApplication.Id -ErrorAction Stop
    try {
        Assert-Condition (-not $fakeApplication.HasExited -and -not $survivor.HasExited -and
            $survivor.StartTime -eq $fakeApplicationStartTime -and $survivor.Path -ieq $fakeApplicationExecutable) `
            "The external fake application did not survive with the same process identity."
    }
    finally {
        $survivor.Dispose()
    }

    Assert-ApplicationArrivals 0
}

function Invoke-RuntimeIdentityStatus {
    param(
        [Parameter(Mandatory)][string]$ExpectedVersion,
        [Parameter(Mandatory)][bool]$ExpectedReady,
        [Parameter(Mandatory)][string]$ExpectedMatch
    )

    $run = Invoke-Cli $session.Name @("status", "--endpoint", $endpoint)
    $status = Read-Envelope $run "status" "succeeded" 0 $discoveryMethod "OK"
    $serverInfo = $null
    $identity = $null
    if ($status.data -is [pscustomobject]) {
        $serverInfo = $status.data.server_info
    }
    if ($serverInfo -is [pscustomobject]) {
        $identity = $serverInfo.connected_spatial_analyzer_identity
    }
    Assert-Condition -Condition (
        $serverInfo -is [pscustomobject] -and
        $identity -is [pscustomobject] -and
        [object]::Equals($serverInfo.ready_for_mp, $ExpectedReady) -and
        (Test-HarnessReportText $identity.source "RUNTIME_IDENTITY_EVIDENCE_SOURCE_RUNTIME_VERIFICATION") -and
        (Test-HarnessReportText $identity.version $ExpectedVersion) -and
        (Test-HarnessReportText $identity.match_state $ExpectedMatch)
    ) -Message "status did not report the expected runtime-verified SpatialAnalyzer identity and readiness."
    Write-Host "Passed CLI scenario: $($session.Name) ($($run.Milliseconds) ms)"
}

function Invoke-DisconnectedCli {
    # The packaged server before SpatialAnalyzer is connected: status and discovery work,
    # and status says the server is not ready for MP work.
    $run = Invoke-Cli "status-disconnected" @("status", "--endpoint", $endpoint)
    $status = Read-Envelope $run "status" "succeeded" 0 $discoveryMethod "OK"
    Assert-Condition -Condition ($status.data.server_info.ready_for_mp -eq $false -and $status.data.call_available -eq $true) `
        -Message "status before SpatialAnalyzer was connected did not report the server up and not ready for MP work."
    $run = Invoke-Cli "ops-search-disconnected" @("ops", "search", "--query", "working_frame", "--endpoint", $endpoint)
    $search = Read-Envelope $run "ops search" "succeeded" 0 $discoveryMethod "OK"
    Assert-Condition -Condition (@($search.data.operations | Where-Object operation_id -ceq $readOperation).Count -eq 1) `
        -Message "ops search before SpatialAnalyzer was connected did not list $readOperation."
    Write-Host "Passed CLI scenarios before SpatialAnalyzer is connected: status (not ready for MP work), ops search"
}

function Invoke-InspectionCli {
    # status; ops categories, search, describe; a read-only call; a call refused for its
    # tier; one the read-only restriction denies on the server; one the server rejects
    # with a field-level validation failure.
    $run = Invoke-Cli "status" @("status", "--endpoint", $endpoint)
    $status = Read-Envelope $run "status" "succeeded" 0 $discoveryMethod "OK"
    Assert-Condition `
        -Condition ($status.data.call_available -eq $true -and $status.data.admission_profile -ceq "standard" -and
            $status.data.server_info.ready_for_mp -eq $true) `
        -Message "status did not report the packaged server ready for MP and usable for call."
    Write-Host "Passed CLI scenario: status ($($run.Milliseconds) ms)"

    $run = Invoke-Cli "ops-categories" @("ops", "categories", "--endpoint", $endpoint)
    $categories = Read-Envelope $run "ops categories" "succeeded" 0 $discoveryMethod "OK"
    $operationCount = (@($categories.data.categories) | Measure-Object -Property operations -Sum).Sum
    Assert-Condition `
        -Condition ($operationCount -eq 1018 -and @($categories.data.categories | ForEach-Object category) -ccontains "utility_operations") `
        -Message "ops categories did not list the packaged server's 1,018 operations."
    Write-Host "Passed CLI scenario: ops categories, $operationCount operations ($($run.Milliseconds) ms)"

    $run = Invoke-Cli "ops-search" @("ops", "search", "--query", "working_frame", "--endpoint", $endpoint)
    $search = Read-Envelope $run "ops search" "succeeded" 0 $discoveryMethod "OK"
    $found = @($search.data.operations | Where-Object operation_id -ceq $readOperation)
    Assert-Condition `
        -Condition ($found.Count -eq 1 -and $found[0].tier -ceq "read_only" -and $found[0].fully_qualified_method -ceq $readMethod -and
            $search.data.total_matches -eq @($search.data.operations).Count -and
            @($search.data.operations | Where-Object { $_.operation_id -notlike "*working_frame*" }).Count -eq 0) `
        -Message "ops search did not find exactly the working_frame operations, with $readOperation in the read-only tier."
    Write-Host "Passed CLI scenario: ops search, $($search.data.total_matches) matches ($($run.Milliseconds) ms)"

    $run = Invoke-Cli "ops-describe" @("ops", "describe", $readOperation, "--endpoint", $endpoint)
    $describe = Read-Envelope $run "ops describe" "succeeded" 0 $discoveryMethod "OK"
    Assert-Condition `
        -Condition ($describe.data.operation.operation_id -ceq $readOperation -and $describe.data.operation.served_by_call -eq $true -and
            $describe.data.request_message -ceq "briosa.GetWorkingFramePropertiesRequest" -and
            $describe.data.result_message -ceq "briosa.GetWorkingFramePropertiesResult" -and
            -not [string]::IsNullOrWhiteSpace($describe.data.requiredness) -and $null -ne $describe.data.request_schema) `
        -Message "ops describe did not describe $readOperation with its schema and requiredness statement."
    Write-Host "Passed CLI scenario: ops describe ($($run.Milliseconds) ms)"

    $run = Invoke-Cli "call-read" @("call", $readOperation, "--json", "{}", "--endpoint", $endpoint)
    $call = Read-Envelope $run "call" "succeeded" 0 $readMethod "OK"
    Assert-Condition `
        -Condition ($call.execution.request_sent -eq $true -and $call.execution.caller_restriction -ceq $callerRestriction -and
            $call.execution.disposition -ceq "EXECUTION_DISPOSITION_COMPLETED" -and $call.execution.disposition_source -ceq "grpc_ok" -and
            $call.execution.completion_evidence -ceq "available" -and
            $call.execution.mp_execution.state -ceq "MP_EXECUTION_STATE_SUCCEEDED" -and $call.execution.mp_execution.mp_result_code -eq 2 -and
            $null -eq $call.failure -and $call.data.result_delivery -ceq "inline" -and $call.data.operation.tier -ceq "read_only" -and
            $null -eq $call.data.result_file -and @($call.warnings).Count -eq 0) `
        -Message "A read-only call did not succeed inline with MP code 2."
    Assert-Frame $call.data.result "CLI call-read"
    Write-Host "Passed CLI scenario: read-only call ($($run.Milliseconds) ms)"

    $run = Invoke-Cli "call-tier" @("call", $restrictedOperation, "--json", "{}", "--endpoint", $endpoint)
    $tier = Read-Envelope $run "call" "rejected_locally" 3 $discoveryMethod "OK"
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
    $denied = Read-Envelope $run "call" "not_started" 6 $optionMethod "PERMISSION_DENIED"
    Assert-Condition `
        -Condition ($denied.failure.source -ceq "server" -and $denied.failure.kind -ceq "OPERATION_FAILURE_KIND_POLICY_DENIED" -and
            $denied.failure.diagnostic_code -ceq "caller-restriction-option-denied" -and
            $denied.failure.policy_denial.rule -ceq "POLICY_DENIAL_RULE_CALLER_FLAG" -and
            $denied.failure.policy_denial.caller_denied_flag -ceq "interactive_ui" -and
            $denied.failure.policy_denial.request_option_field -ceq "show_results_dialog" -and
            $denied.execution.request_sent -eq $true -and $denied.execution.disposition -ceq "EXECUTION_DISPOSITION_NOT_STARTED" -and
            $denied.execution.disposition_source -ceq "operation_error" -and $null -eq $denied.data.result) `
        -Message "The read-only restriction did not deny a request that opens operator UI."
    Assert-Warning $denied "caller-restriction-denied" "call-restricted"
    Write-Host "Passed CLI scenario: call denied by the read-only restriction ($($run.Milliseconds) ms)"

    # The server's own request validation names the field it requires.
    $run = Invoke-Cli "call-invalid" @("call", $validationOperation, "--json", '{"point_index":0}', "--endpoint", $endpoint)
    $invalid = Read-Envelope $run "call" "invalid_request" 7 $validationMethod "INVALID_ARGUMENT"
    Assert-Condition `
        -Condition ($invalid.failure.source -ceq "server" -and $invalid.failure.kind -ceq "OPERATION_FAILURE_KIND_VALIDATION" -and
            $invalid.failure.diagnostic_code -ceq "request-validation-failed" -and
            $invalid.failure.request_validation.field_path -ceq "group_name" -and
            $invalid.failure.request_validation.constraint -ceq "REQUEST_FIELD_CONSTRAINT_REQUIRED" -and
            $invalid.execution.request_sent -eq $true -and $invalid.execution.disposition -ceq "EXECUTION_DISPOSITION_NOT_STARTED" -and
            $invalid.execution.replay_guidance -ceq "REPLAY_GUIDANCE_DO_NOT_REPLAY" -and
            (@($invalid.guidance) -join "`n") -ceq $namedFieldGuidance) `
        -Message "A server field-level validation failure was not reported with its field, constraint and guidance."
    Write-Host "Passed CLI scenario: call rejected by the server's field-level validation ($($run.Milliseconds) ms)"
}

function Invoke-InspectionMcp {
    # initialize; tools/list; the original tools, in the inspection workflow
    # docs/operations/briosa-mcp.md describes; a query the restriction denies, one refused for its tier, one the server's
    # validation rejects; and arguments outside a tool's schema.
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
                $initialize.serverInfo.version -ceq $package.Version -and -not [string]::IsNullOrWhiteSpace($initialize.instructions)) `
            -Message "The MCP server did not complete initialize."
        Send-McpNotification $mcp "notifications/initialized"

        $tools = Invoke-Mcp $mcp 2 "tools/list" ([ordered]@{})
        $names = @($tools.tools | ForEach-Object name)
        Assert-Condition `
            -Condition (($names -join ',') -ceq ($mcpTools -join ',') -and
                @($tools.tools | Where-Object { $_.annotations.readOnlyHint -ne $true -or $_.annotations.destructiveHint -ne $false }).Count -eq 0) `
            -Message "The MCP server did not list exactly its six read-only tools, in order."

        $status = Invoke-McpTool $mcp 3 "briosa_status" ([ordered]@{}) "succeeded" $false $false $discoveryMethod "OK"
        Assert-Condition -Condition ($status.data.call_available -eq $true -and $status.mcp.notice.StartsWith("Succeeded.", [StringComparison]::Ordinal)) `
            -Message "briosa_status did not report the packaged server usable."
        $categories = Invoke-McpTool $mcp 4 "briosa_list_categories" ([ordered]@{}) "succeeded" $false $false $discoveryMethod "OK"
        Assert-Condition `
            -Condition ((@($categories.data.categories) | Measure-Object -Property operations -Sum).Sum -eq 1018 -and
                @($categories.data.categories | ForEach-Object category) -ccontains "utility_operations") `
            -Message "briosa_list_categories did not list the packaged server's 1,018 operations."
        $search = Invoke-McpTool $mcp 5 "briosa_search_operations" ([ordered]@{ query = "working_frame" }) "succeeded" $false $false $discoveryMethod "OK"
        $found = @($search.data.operations | Where-Object operation_id -ceq $readOperation)
        Assert-Condition `
            -Condition ($found.Count -eq 1 -and $found[0].tier -ceq "read_only" -and $search.data.limit -eq 10 -and
                @($search.data.operations | Where-Object { $_.operation_id -notlike "*working_frame*" }).Count -eq 0) `
            -Message "briosa_search_operations did not find $readOperation in the read-only tier."
        $describe = Invoke-McpTool $mcp 6 "briosa_describe_operation" ([ordered]@{ operation_id = $readOperation }) "succeeded" $false $false $discoveryMethod "OK"
        Assert-Condition `
            -Condition ($describe.data.operation.operation_id -ceq $readOperation -and $null -ne $describe.data.request_schema -and
                -not [string]::IsNullOrWhiteSpace($describe.data.requiredness)) `
            -Message "briosa_describe_operation did not describe $readOperation."
        $query = Invoke-McpTool $mcp 7 "briosa_query" ([ordered]@{ operation_id = $readOperation; request = [ordered]@{} }) "succeeded" $false $false $readMethod "OK"
        Assert-Condition `
            -Condition ($query.execution.request_sent -eq $true -and $query.execution.caller_restriction -ceq $callerRestriction -and
                $query.execution.disposition -ceq "EXECUTION_DISPOSITION_COMPLETED" -and $query.execution.mp_execution.mp_result_code -eq 2 -and
                $query.data.result_delivery -ceq "inline" -and $query.data.inline_cap_bytes -eq 16384 -and
                $query.mcp.notice.StartsWith("Completed:", [StringComparison]::Ordinal)) `
            -Message "briosa_query did not run a read-only operation."
        Assert-Frame $query.data.result "MCP briosa_query"

        $denied = Invoke-McpTool $mcp 8 "briosa_query" ([ordered]@{
                operation_id = $optionOperation
                request = [ordered]@{
                    object_name_list = @([ordered]@{ collection_name = $requestMarker; object_name = $requestMarker; object_type = "OBJECT_TYPE_POINT_GROUP" })
                    show_results_dialog = $true
                }
            }) "not_started" $true $false $optionMethod "PERMISSION_DENIED"
        Assert-Condition `
            -Condition ($denied.failure.policy_denial.rule -ceq "POLICY_DENIAL_RULE_CALLER_FLAG" -and
                $denied.failure.policy_denial.request_option_field -ceq "show_results_dialog" -and
                $denied.execution.request_sent -eq $true -and $denied.mcp.notice.StartsWith("Nothing ran:", [StringComparison]::Ordinal)) `
            -Message "briosa_query was not denied by the read-only restriction."
        $tier = Invoke-McpTool $mcp 9 "briosa_query" ([ordered]@{ operation_id = $restrictedOperation; request = [ordered]@{} }) `
            "rejected_locally" $true $false $discoveryMethod "OK"
        Assert-Condition `
            -Condition ($tier.failure.diagnostic_code -ceq "operation-tier-not-served" -and $tier.execution.request_sent -eq $false -and
                $tier.mcp.notice.StartsWith("No operation was submitted, and only discovery requests were sent", [StringComparison]::Ordinal)) `
            -Message "briosa_query was not refused for its tier."
        $invalid = Invoke-McpTool $mcp 10 "briosa_query" ([ordered]@{ operation_id = $validationOperation; request = [ordered]@{ point_index = 0 } }) `
            "invalid_request" $true $false $validationMethod "INVALID_ARGUMENT"
        Assert-Condition `
            -Condition ($invalid.failure.request_validation.field_path -ceq "group_name" -and
                $invalid.failure.request_validation.constraint -ceq "REQUEST_FIELD_CONSTRAINT_REQUIRED" -and
                $invalid.mcp.notice.StartsWith($validationNotice, [StringComparison]::Ordinal) -and
                (@($invalid.guidance) -join "`n") -ceq $namedFieldGuidance) `
            -Message "briosa_query did not report the server's field-level validation failure."
        $arguments = Invoke-McpTool $mcp 11 "briosa_search_operations" ([ordered]@{ limit = 99 }) "usage_error" $true $false -NothingSent
        Assert-Condition `
            -Condition ($arguments.failure.diagnostic_code -ceq "tool-arguments-invalid" -and $arguments.mcp.argument_error.argument -ceq "limit" -and
                $arguments.mcp.argument_error.rule -ceq "range" -and $arguments.mcp.session.state -ceq "attached") `
            -Message "Arguments outside briosa_search_operations' schema were not answered with mcp.argument_error."
    }
    finally {
        $null = Stop-Mcp $mcp
    }
    Assert-McpSession $mcp @(
        "briosa-cli mcp: attached",
        "briosa-cli mcp: briosa_query: not_started (caller-restriction-option-denied)",
        "briosa-cli mcp: briosa_query: rejected_locally (operation-tier-not-served)",
        "briosa-cli mcp: briosa_query: invalid_request (request-validation-failed)",
        "briosa-cli mcp: briosa_search_operations: usage_error (tool-arguments-invalid)")
    Write-Host "Passed MCP scenarios: initialize, tools/list, status, categories, search, describe, query succeeded, denied by the restriction, refused for its tier, rejected by server validation, schema-invalid arguments ($($stopwatch.ElapsedMilliseconds) ms)"
}

function Invoke-PartialSuccessCli {
    # The fake worker's mp-partial-success scenario: MP code 4 with its outputs, then
    # code 2, then code 4 without them.
    $run = Invoke-Cli "call-partial" @("call", $readOperation, "--json", "{}", "--endpoint", $endpoint)
    $partial = Read-Envelope $run "call" "partial_success" 9 $readMethod "OK"
    Assert-Condition `
        -Condition ($partial.execution.disposition -ceq "EXECUTION_DISPOSITION_COMPLETED" -and $partial.execution.disposition_source -ceq "grpc_ok" -and
            $partial.execution.mp_execution.state -ceq "MP_EXECUTION_STATE_PARTIAL_SUCCESS" -and $partial.execution.mp_execution.mp_result_code -eq 4 -and
            $null -eq $partial.failure -and $partial.data.result_delivery -ceq "inline") `
        -Message "MP code 4 was not reported as a partial success."
    Assert-Warning $partial "partial-success" "call-partial"
    Assert-Frame $partial.data.result "CLI call-partial"
    $run = Invoke-Cli "call-after-partial" @("call", $readOperation, "--json", "{}", "--endpoint", $endpoint)
    $next = Read-Envelope $run "call" "succeeded" 0 $readMethod "OK"
    Assert-Frame $next.data.result "CLI call-after-partial"
    $run = Invoke-Cli "call-partial-outputs" @("call", $readOperation, "--json", "{}", "--endpoint", $endpoint)
    $incomplete = Read-Envelope $run "call" "outputs_incomplete" 9 $readMethod "DATA_LOSS"
    Assert-Condition `
        -Condition ($incomplete.failure.kind -ceq "OPERATION_FAILURE_KIND_OUTPUT_RETRIEVAL_FAILURE" -and
            $incomplete.execution.disposition -ceq "EXECUTION_DISPOSITION_COMPLETED" -and
            $incomplete.execution.replay_guidance -ceq "REPLAY_GUIDANCE_DO_NOT_REPLAY" -and
            $incomplete.execution.mp_execution.state -ceq "MP_EXECUTION_STATE_PARTIAL_SUCCESS" -and
            $incomplete.execution.mp_execution.mp_result_code -eq 4 -and $null -eq $incomplete.data.result) `
        -Message "MP code 4 without its outputs was not reported as outputs_incomplete."
    Assert-Warning $incomplete "partial-success" "call-partial-outputs"
    Write-Host "Passed CLI scenarios: partial success (MP code 4), the next call, and code 4 without its outputs"
}

function Invoke-PartialSuccessMcp {
    $mcp = Start-Mcp
    try {
        $null = Invoke-Mcp $mcp 1 "initialize" ([ordered]@{ protocolVersion = "2025-11-25"; capabilities = [ordered]@{}; clientInfo = [ordered]@{ name = "briosa-cli-scenarios"; version = "1.0.0" } })
        Send-McpNotification $mcp "notifications/initialized"
        $partial = Invoke-McpTool $mcp 2 "briosa_query" ([ordered]@{ operation_id = $readOperation; request = [ordered]@{} }) "partial_success" $false $true $readMethod "OK"
        Assert-Condition `
            -Condition ($partial.execution.mp_execution.mp_result_code -eq 4 -and
                $partial.mcp.notice.StartsWith("DO NOT RETRY. The operation completed with MP code 4 (partial success)", [StringComparison]::Ordinal)) `
            -Message "briosa_query did not report MP code 4 as a partial success that must not be retried."
        Assert-Frame $partial.data.result "MCP partial"
    }
    finally {
        $null = Stop-Mcp $mcp
    }
    Assert-McpSession $mcp @("briosa-cli mcp: attached", "briosa-cli mcp: briosa_query: partial_success")
    Write-Host "Passed MCP scenario: partial success (MP code 4), do not retry"
}

function Invoke-ResultFileScenarios {
    # The fake worker's large-result scenario: a result over both inline caps goes to a new
    # file in the run's own results directory; when that directory cannot be used, the
    # completed call reports that its result could not be delivered.
    $before = @(Get-ResultFiles $defaultProfile)
    $run = Invoke-Cli "call-spill" @("call", $spillOperation, "--json", "{}", "--endpoint", $endpoint)
    $call = Read-Envelope $run "call" "succeeded" 0 $spillMethod "OK"
    $file = $call.data.result_file
    Assert-Condition `
        -Condition ($call.data.result_delivery -ceq "file" -and $null -eq $call.data.result -and $null -ne $file -and
            $file.reason -ceq "inline_cap_exceeded" -and $file.verification -ceq "matched" -and @($file.other_files).Count -eq 0 -and
            $call.data.result_json_bytes -gt $call.data.inline_cap_bytes -and $null -eq $call.data.result_delivery_error -and
            (@($call.data.result_summary.fields | ForEach-Object name) -join ',') -ceq "directory") `
        -Message "A result over the inline cap was not spilled to a matched file."
    Assert-Warning $call "result-spilled" "call-spill"
    Assert-LargeResult (Assert-NewResultFile $file $defaultProfile $before $spillOperation "call-spill") "call-spill"
    Write-Host "Passed CLI scenario: $($file.bytes)-byte result spilled to a matched file in the run's profile ($($run.Milliseconds) ms)"

    $run = Invoke-Cli "call-spill-refused" @("call", $spillOperation, "--json", "{}", "--endpoint", $endpoint) -CliProfile $unusableProfile
    $lost = Read-Envelope $run "call" "output_write_failed" 12 $spillMethod "OK"
    Assert-Condition `
        -Condition ($lost.execution.disposition -ceq "EXECUTION_DISPOSITION_COMPLETED" -and $lost.data.result_delivery -ceq "lost" -and
            $lost.data.result_delivery_error -ceq "spill-write-failed" -and $null -eq $lost.data.result -and $null -eq $lost.data.result_file -and
            @(Get-ResultFiles $unusableProfile).Count -eq 0) `
        -Message "A result that could not be written was not reported as a failed delivery of a completed call."
    Assert-Warning $lost "result-lost" "call-spill-refused"
    Write-Host "Passed CLI scenario: result file could not be written, output_write_failed ($($run.Milliseconds) ms)"

    $mcp = Start-Mcp
    try {
        $null = Invoke-Mcp $mcp 1 "initialize" ([ordered]@{ protocolVersion = "2025-11-25"; capabilities = [ordered]@{}; clientInfo = [ordered]@{ name = "briosa-cli-scenarios"; version = "1.0.0" } })
        Send-McpNotification $mcp "notifications/initialized"
        $before = @(Get-ResultFiles $defaultProfile)
        $spilled = Invoke-McpTool $mcp 2 "briosa_query" ([ordered]@{ operation_id = $spillOperation; request = [ordered]@{} }) "succeeded" $false $false $spillMethod "OK"
        Assert-Condition `
            -Condition ($spilled.data.result_delivery -ceq "file" -and $null -eq $spilled.data.result -and
                $spilled.data.result_file.verification -ceq "matched" -and $spilled.data.inline_cap_bytes -eq 16384) `
            -Message "briosa_query did not spill a result over its cap to a matched file."
        Assert-LargeResult (Assert-NewResultFile $spilled.data.result_file $defaultProfile $before $spillOperation "MCP spill") "MCP spill"
    }
    finally {
        $null = Stop-Mcp $mcp
    }
    Assert-McpSession $mcp @("briosa-cli mcp: attached")

    $mcp = Start-Mcp -CliProfile $unusableProfile
    try {
        $null = Invoke-Mcp $mcp 1 "initialize" ([ordered]@{ protocolVersion = "2025-11-25"; capabilities = [ordered]@{}; clientInfo = [ordered]@{ name = "briosa-cli-scenarios"; version = "1.0.0" } })
        Send-McpNotification $mcp "notifications/initialized"
        $lost = Invoke-McpTool $mcp 2 "briosa_query" ([ordered]@{ operation_id = $spillOperation; request = [ordered]@{}; keep_result_local = $true }) `
            "output_write_failed" $false $true $spillMethod "OK" -TextWithheld
        Assert-Warning $lost "server-text-withheld" "MCP keep_result_local"
        Assert-Condition `
            -Condition ($lost.data.result_delivery -ceq "lost" -and $lost.data.result_delivery_error -ceq "spill-write-failed" -and
                $lost.mcp.notice.StartsWith("DO NOT RETRY. The operation completed, but its result could not be delivered", [StringComparison]::Ordinal) -and
                @(Get-ResultFiles $unusableProfile).Count -eq 0) `
            -Message "briosa_query did not report a result that could not be written as a failed delivery that must not be retried."
    }
    finally {
        $null = Stop-Mcp $mcp
    }
    Assert-McpSession $mcp @("briosa-cli mcp: attached", "briosa-cli mcp: briosa_query: output_write_failed (spill-write-failed)")
    Write-Host "Passed MCP scenarios: result spilled to a matched file, and a result that could not be written (do not retry)"
}

function Save-PackagedTestResults {
    param([Parameter(Mandatory)][string]$Results, [Parameter(Mandatory)][string]$Destination)

    # Into a directory this creates new, file by file, never over an existing file: a
    # destination that already exists, or a file that cannot be written, stops the copy.
    [IO.Directory]::CreateDirectory((Split-Path -Parent $Destination)) | Out-Null
    ([BriosaRunDirectory]::Create($Destination)).Dispose()
    foreach ($file in @(Get-ChildItem -LiteralPath $Results -Recurse -File -Force)) {
        $target = Join-Path $Destination ([IO.Path]::GetRelativePath($Results, $file.FullName))
        [IO.Directory]::CreateDirectory((Split-Path -Parent $target)) | Out-Null
        [IO.File]::Copy($file.FullName, $target, $false)
    }
}

function Invoke-PackagedCliTests {
    # What only a controllable server can produce: tests/Briosa.Cli.Tests/PackagedCliTests.cs
    # against this package's Briosa.Cli.exe. Each case must have run and passed; a
    # skipped case fails this step. Each case claims one profile from a pool below this
    # run's directory, each probed here first; without the pool the class skips.
    $results = Join-Path $temporaryRoot "packaged-cli-tests"
    $pool = Join-Path $profilesRoot "packaged"
    $poolProfiles = @(for ($index = 1; $index -le $packagedTests.Count; $index++) {
            $cliProfile = New-CliProfile (Join-Path "packaged" $index)
            [IO.File]::WriteAllBytes((Join-Path $cliProfile "probed"), [byte[]]@())
            $cliProfile
        })
    $variables = [ordered]@{ BRIOSA_PACKAGED_CLI = $cliExecutable; BRIOSA_PACKAGED_PROFILES = $pool }
    $previous = @{}
    foreach ($name in $variables.Keys) {
        $previous[$name] = [Environment]::GetEnvironmentVariable($name)
        [Environment]::SetEnvironmentVariable($name, $variables[$name])
    }
    $stopwatch = [Diagnostics.Stopwatch]::StartNew()
    try {
        try {
            Invoke-DotNet @("test", $cliTestsProject, "-c", $Configuration, "--no-build", "--no-restore",
                "--filter", "FullyQualifiedName~Briosa.Cli.Tests.PackagedCliTests",
                "--logger", "trx;LogFileName=packaged-cli.trx", "--results-directory", $results,
                "--blame-hang-timeout", "3m", "--blame-hang-dump-type", "none")
        }
        finally {
            foreach ($name in $variables.Keys) {
                [Environment]::SetEnvironmentVariable($name, $previous[$name])
            }
        }
        [xml]$trx = Get-Content -LiteralPath (Join-Path $results "packaged-cli.trx") -Raw
        $outcomes = @{}
        foreach ($result in @($trx.TestRun.Results.UnitTestResult)) {
            $outcomes[$result.testName.Replace("Briosa.Cli.Tests.PackagedCliTests.", "")] = $result.outcome
        }
        foreach ($test in $packagedTests) {
            Assert-Condition -Condition ($outcomes[$test] -ceq "Passed") -Message "The packaged CLI test '$test' did not run and pass."
        }
        Assert-Condition -Condition ($outcomes.Count -eq $packagedTests.Count) -Message "The packaged CLI tests ran other cases than this script expects."
        # Every case used a profile of the pool, and none of them writes a result file.
        foreach ($cliProfile in $poolProfiles) {
            Assert-Condition -Condition (Test-Path -LiteralPath (Join-Path $cliProfile "claimed") -PathType Leaf) `
                -Message "A packaged CLI test did not use the profile this run probed for it."
            Assert-Condition -Condition (@(Get-ResultFiles $cliProfile).Count -eq 0) `
                -Message "A packaged CLI test wrote a result file, which none of them should."
        }
    }
    catch {
        # The test results, kept for the diagnostics upload before this run's directory goes.
        $failure = $_
        if (Test-Path -LiteralPath $results) {
            $destination = Join-Path $diagnosticsRoot "packaged-cli-tests"
            try {
                Save-PackagedTestResults -Results $results -Destination $destination
                Write-Host "Saved the packaged CLI test results to '$destination'."
            }
            catch {
                throw "The packaged CLI tests failed ($($failure.Exception.Message)), and their results could not be saved to '$destination': $($_.Exception.Message)"
            }
        }
        throw $failure
    }
    Write-Host "Passed $($packagedTests.Count) packaged CLI tests against the fake server: broken and missing trailers, earlier server releases refused and Server 0.14.0 on served, per-call relationship reads, hostile text, the working frame, MCP cancellation and reattachment ($($stopwatch.ElapsedMilliseconds) ms)"
}

# --- Main ---------------------------------------------------------------------------

if (-not (Test-Path -LiteralPath $resolvedPackage -PathType Leaf)) {
    throw "The package archive does not exist."
}
$largeResultContract = @((Get-Content -LiteralPath (Join-Path $repositoryRoot "conformance\client\v1\scenarios.json") -Raw |
        ConvertFrom-Json).optional_scenarios | Where-Object { $_.id -eq "large-result" })
if ($largeResultContract.Count -ne 1) {
    throw "The conformance contract does not define the large-result scenario."
}
$largeResult = $largeResultContract[0].expected_working_directory
$realResultsBefore = Get-RealResultsState
$logRoot = $null
$cliWorkingDirectory = $harnessRoot
$failure = $null

# A new directory, held until cleanup. If this fails, nothing of this run exists yet.
$temporaryRootHandle = [BriosaRunDirectory]::Create($temporaryRoot)
try {
    if (-not $NoBuild) {
        Invoke-DotNet @("restore", $lifecycleClientProject, "--locked-mode")
        Invoke-DotNet @("restore", $smokeWorkerProject, "--locked-mode")
        Invoke-DotNet @("restore", $cliTestsProject, "--locked-mode")
        Invoke-DotNet @("build", $lifecycleClientProject, "-c", $Configuration, "--no-restore")
        Invoke-DotNet @("build", $smokeWorkerProject, "-c", $Configuration, "--no-restore")
        Invoke-DotNet @("build", $cliTestsProject, "-c", $Configuration, "--no-restore")
    }
    if (-not (Test-Path -LiteralPath $lifecycleClientDll -PathType Leaf) -or
        -not (Test-Path -LiteralPath $smokeWorkerExe -PathType Leaf)) {
        throw "The lifecycle client and the smoke worker must be built before running CLI scenarios."
    }

    Test-ScenarioHarness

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
    $manifest = Get-Content -LiteralPath (Join-Path $packageRoot "manifest.json") -Raw | ConvertFrom-Json
    $package = [pscustomobject]@{
        Version = $manifest.briosaVersion
        SourceRevision = $manifest.sourceRevision
        InteropFingerprint = $manifest.interopFingerprint
        Major = $manifest.compatibility.major
        Revision = $manifest.compatibility.revision
    }

    # Run-owned profiles, each checked before any call that can write a result file.
    $defaultProfile = New-CliProfile "default"
    $unusableProfile = New-CliProfile "unusable" -UnusableSpillDirectory

    $scenarioRoot = Join-Path $temporaryRoot "unreachable"
    $logRoot = Join-Path $scenarioRoot "output"
    $cliWorkingDirectory = Join-Path $scenarioRoot "cli-cwd"
    foreach ($directory in @($scenarioRoot, $logRoot, $cliWorkingDirectory)) {
        [IO.Directory]::CreateDirectory($directory) | Out-Null
    }
    # Reserve a port without listening so another process cannot claim it during the test.
    $unreachableSocket = [Net.Sockets.Socket]::new([Net.Sockets.AddressFamily]::InterNetwork,
        [Net.Sockets.SocketType]::Stream, [Net.Sockets.ProtocolType]::Tcp)
    try {
        $unreachableSocket.ExclusiveAddressUse = $true
        $unreachableSocket.Bind([Net.IPEndPoint]::new([Net.IPAddress]::Loopback, 0))
        $endpoint = "http://127.0.0.1:$($unreachableSocket.LocalEndPoint.Port)"
        Invoke-UnreachableScenarios
        Invoke-LongPathScenario
    }
    finally {
        $unreachableSocket.Dispose()
    }

    foreach ($session in @(
            [pscustomobject]@{ Name = "runtime-verified-match"; Worker = "runtime-verified-match"; AllowInteractiveUi = $false; Disconnected = $null; Run = { Invoke-RuntimeIdentityStatus $targetVersion $true "RUNTIME_IDENTITY_MATCH_STATE_EXACT_MATCH" } },
            [pscustomobject]@{ Name = "runtime-verified-mismatch"; Worker = "runtime-verified-mismatch"; AllowInteractiveUi = $false; Disconnected = $null; Run = { Invoke-RuntimeIdentityStatus "2024.1.0508.5" $false "RUNTIME_IDENTITY_MATCH_STATE_MISMATCH" } },
            [pscustomobject]@{ Name = "sdk-lifecycle-cli"; Worker = "ready"; AllowInteractiveUi = $false; Disconnected = $null; Run = { Invoke-SdkLifecycleCli } },
            [pscustomobject]@{ Name = "sdk-lifecycle-mcp"; Worker = "ready"; AllowInteractiveUi = $false; Disconnected = $null; Run = { Invoke-SdkLifecycleMcp } },
            [pscustomobject]@{ Name = "sdk-lifecycle-exit"; Worker = "ready"; AllowInteractiveUi = $false; Disconnected = $null; Run = { Invoke-SdkLifecycleCli "exit" } },
            [pscustomobject]@{ Name = "sdk-lifecycle-watchdog"; Worker = "hang-first-execute"; AllowInteractiveUi = $false; Disconnected = $null; Run = { Invoke-SdkLifecycleCli "watchdog" } },
            [pscustomobject]@{ Name = "sdk-lifecycle-reconnect"; Worker = "disconnected"; AllowInteractiveUi = $false; Disconnected = $null; Run = { Invoke-SdkLifecycleCli "reconnect" } },
            [pscustomobject]@{ Name = "sdk-lifecycle-runtime-match"; Worker = "runtime-verified-match"; AllowInteractiveUi = $false; Disconnected = $null; Run = { Invoke-SdkLifecycleCli "runtime-match" } },
            [pscustomobject]@{ Name = "sdk-lifecycle-runtime-mismatch"; Worker = "runtime-verified-mismatch"; AllowInteractiveUi = $false; Disconnected = $null; Run = { Invoke-SdkLifecycleCli "runtime-mismatch" } },
            [pscustomobject]@{ Name = "application-lifecycle-cli"; Worker = "ready"; AllowInteractiveUi = $false; Disconnected = $null; Run = { Invoke-ApplicationLifecycleCli } },
            [pscustomobject]@{ Name = "application-lifecycle-mcp"; Worker = "ready"; AllowInteractiveUi = $false; Disconnected = $null; Run = { Invoke-ApplicationLifecycleMcp } },
            [pscustomobject]@{ Name = "application-lifecycle-sdk-association"; Worker = "ready"; AllowInteractiveUi = $false; Disconnected = $null; Run = { Invoke-CloseAfterSdkAssociation } },
            [pscustomobject]@{ Name = "application-lifecycle-external"; Worker = "ready"; AllowInteractiveUi = $false; Disconnected = $null; Run = { Invoke-ExternalApplicationCloseRefusal } },
            [pscustomobject]@{ Name = "licensed-lifecycle-fake-a"; Worker = "runtime-verified-match"; AllowInteractiveUi = $false; Disconnected = $null; Run = { Invoke-LicensedLifecycleFakeScenario A } },
            [pscustomobject]@{ Name = "licensed-lifecycle-fake-b"; Worker = "runtime-verified-match"; AllowInteractiveUi = $false; Disconnected = $null; Run = { Invoke-LicensedLifecycleFakeScenario B } },
            [pscustomobject]@{ Name = "licensed-lifecycle-fake-handoff"; Worker = "disconnected"; AllowInteractiveUi = $false; Disconnected = $null; Run = { Invoke-LicensedLifecycleFakeScenario B -ConnectFailure } },
            [pscustomobject]@{ Name = "inspection"; Worker = "ready"; AllowInteractiveUi = $true; Disconnected = { Invoke-DisconnectedCli }; Run = { Invoke-InspectionCli; Invoke-InspectionMcp } },
            [pscustomobject]@{ Name = "fixed-smoke-caller-restriction"; Worker = "cli-smoke-inline"; AllowInteractiveUi = $true; Disconnected = $null; Run = $null },
            [pscustomobject]@{ Name = "fixed-smoke-server-policy"; Worker = "cli-smoke-spill"; AllowInteractiveUi = $false; Disconnected = $null; Run = $null },
            [pscustomobject]@{ Name = "partial-success-cli"; Worker = "mp-partial-success"; AllowInteractiveUi = $false; Disconnected = $null; Run = { Invoke-PartialSuccessCli } },
            [pscustomobject]@{ Name = "partial-success-mcp"; Worker = "mp-partial-success"; AllowInteractiveUi = $false; Disconnected = $null; Run = { Invoke-PartialSuccessMcp } },
            [pscustomobject]@{ Name = "large-result"; Worker = "large-result"; AllowInteractiveUi = $false; Disconnected = $null; Run = { Invoke-ResultFileScenarios } })) {
        $serverProcess = $null
        $serverStartTime = $null
        $fakeApplication = $null
        $fakeApplicationStartTime = $null
        $sessionFailure = $null
        $scenarioRoot = Join-Path $temporaryRoot $session.Name
        $settingsRoot = "$scenarioRoot-settings"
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
            if ($session.Name -cnotin @("application-lifecycle-cli", "application-lifecycle-mcp",
                    "application-lifecycle-sdk-association", "licensed-lifecycle-fake-b", "licensed-lifecycle-fake-handoff")) {
                $fakeApplication = Start-Process -FilePath $fakeApplicationExecutable -ArgumentList @("--hold") `
                    -WorkingDirectory $fakeApplicationRoot -WindowStyle Hidden -PassThru
                $fakeApplicationStartTime = $fakeApplication.StartTime
            }
            $workerProofPath = Join-Path $scenarioRoot "worker-image.sha256"
            $workerExitSignalPath = if ($session.Name -ceq "sdk-lifecycle-exit") { Join-Path $scenarioRoot "worker-exit" }
            $workerStatePath = if ($session.Worker -ceq "hang-first-execute") { Join-Path $scenarioRoot "first-execute" }
            $serverArguments = @{
                ServerExecutable = $serverExecutable
                WorkingDirectory = $packageRoot
                WorkerScenario = $session.Worker
                Port = $port
                StandardOutput = Join-Path $scenarioRoot "server.stdout.log"
                StandardError = Join-Path $scenarioRoot "server.stderr.log"
                SpatialAnalyzerExecutable = $fakeApplicationExecutable
                WorkerProofPath = $workerProofPath
                WorkerStatePath = $workerStatePath
                WorkerExitSignalPath = $workerExitSignalPath
                OmitConnectedAttestation = $session.Name -clike "sdk-lifecycle-runtime-*" -or $session.Name -clike "licensed-lifecycle-fake-*"
                AuditLifecycleReads = $session.Name -clike "licensed-lifecycle-fake-*"
                SettingsRoot = $settingsRoot
                LogDirectory = Join-Path $scenarioRoot "server-logs"
                AllowInteractiveUi = $session.AllowInteractiveUi
            }
            $serverProcess = Start-ScenarioServer @serverArguments
            $serverStartTime = $serverProcess.StartTime
            if (-not (Wait-ForListener -Process $serverProcess -Port $port)) {
                throw "The packaged server did not listen for CLI scenario session '$($session.Name)'."
            }
            Assert-HarnessExecutableArguments $serverProcess.Id $smokeWorkerExe $fakeApplicationExecutable
            if ($null -ne $session.Disconnected) {
                & $session.Disconnected
            }

            if ($session.Name -clike "sdk-lifecycle-*") {
                & $session.Run
                Write-Host "Passed packaged SDK lifecycle session: $($session.Name)"
            }
            elseif ($session.Name -clike "application-lifecycle-*") {
                & $session.Run
                Write-Host "Passed packaged application lifecycle session: $($session.Name)"
            }
            elseif ($session.Name -clike "licensed-lifecycle-fake-*") {
                & $session.Run
                Write-Host "Passed packaged fake lifecycle procedure session: $($session.Name)"
            }
            else {
                # Existing inspection and smoke sessions start with a prepared fake SDK.
                $lifecycleScenario = if ($session.Worker -eq "runtime-verified-mismatch") {
                    "external-identity-mismatch"
                } else {
                    "external-connect"
                }
                $identityArguments = @(if ($session.Worker -eq "runtime-verified-match") {
                    "--require-no-connected-sa-attestation"
                })
                $lifecycleOutput = @(& dotnet $lifecycleClientDll --address $endpoint --scenario $lifecycleScenario `
                        --timeout-seconds $lifecycleTimeoutSeconds @identityArguments 2>&1 | ForEach-Object { [string]$_ })
                $lifecycleExitCode = $LASTEXITCODE
                Set-Content -LiteralPath (Join-Path $logRoot "lifecycle-client.log") -Value $lifecycleOutput -Encoding utf8
                if ($lifecycleExitCode -ne 0) {
                    throw "Lifecycle setup failed for CLI scenario session '$($session.Name)'."
                }

                Assert-HarnessFakeWorker $workerProofPath $smokeWorkerExe
                if ($null -ne $session.Run) { & $session.Run }
            }

            if ($session.Name -cin @('fixed-smoke-caller-restriction', 'fixed-smoke-server-policy')) {
                # Use the same fixed requests as the licensed smoke check. Only this
                # harness owns the fake server and connects its fake worker.
                . (Join-Path $PSScriptRoot 'Invoke-CliSmoke.ps1')
                $scriptCommit = git -C $PSScriptRoot rev-parse HEAD
                if ($LASTEXITCODE -ne 0) { throw 'Could not identify the CLI smoke script revision.' }
                $smokeArguments = @{
                    Mode = 'fake-worker'
                    PackageDirectory = $packageRoot
                    ServerAddress = $endpoint
                    EvidenceDirectory = $logRoot
                    ScriptCommit = $scriptCommit
                }
                Invoke-CliSmokeWithProfile @smokeArguments
                $records = @(Get-ChildItem -LiteralPath $logRoot -File -Filter 'briosa-cli-smoke-fake-worker-*.json')
                Assert-Condition ($records.Count -eq 1) "Expected one fixed smoke evidence record."
                $record = Get-Content -LiteralPath $records[0].FullName -Raw | ConvertFrom-Json
                $spills = $session.Worker -ceq 'cli-smoke-spill'
                $expectedCount = if ($spills) { 514 } else { 2 }
                $expectedCollections = if ($spills) { 1 } else { 3 }
                $expectedDenial = if ($spills) { 'server_policy_denied_dialog' } else { 'caller_restriction_denied_dialog' }
                $required = @('redirected_profile', 'real_results_unchanged', 'disposable_profile_removed', $expectedDenial)
                if ($spills) { $required += 'sole_collection_matches_active' }
                $passed = @($record.checks | Where-Object passed -EQ $true | Select-Object -ExpandProperty name)
                $tagSpill = @($record.checks | Where-Object { $_.step -eq 24 -and $_.name -ceq 'spill_integrity' })
                Assert-Condition ($record.passed -and $record.calls.Count -eq 26 -and
                    $record.counts.report_tags -eq $expectedCount -and $record.counts.collections -eq $expectedCollections -and
                    ($tagSpill.Count -eq 1) -eq $spills -and @($required | Where-Object { $_ -cnotin $passed }).Count -eq 0) `
                    "Fixed smoke evidence did not cover the expected delivery, fixture, policy and cleanup checks."
                $journalPath = [IO.Path]::ChangeExtension($records[0].FullName, '.progress.jsonl')
                $journal = @(Get-Content -LiteralPath $journalPath | ForEach-Object { ConvertFrom-Json -InputObject $_ })
                foreach ($step in 19..26) {
                    $entries = @($journal | Where-Object step -EQ $step)
                    $expectedDisposition = if ($step -lt 25) { 'completed' } else { 'not-started' }
                    Assert-Condition ($entries.Count -eq 2 -and $entries[0].disposition -ceq 'outcome-unknown' -and
                        $entries[1].disposition -ceq $expectedDisposition) "Fixed smoke progress did not record both dispositions at step $step."
                }
            }

            if ($null -ne $fakeApplication -and $fakeApplication.HasExited) {
                throw "The CLI scenarios terminated the externally owned fake application in session '$($session.Name)'."
            }
        }
        catch {
            $sessionFailure = $_
        }
        finally {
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
            if ($null -eq $sessionFailure) {
                $sessionFailure = "Cleanup failed for CLI scenario session '$($session.Name)' ($($survivors -join ', '))."
            } else {
                Write-Warning "Additional scenario cleanup issues ($($survivors -join ', '))." -WarningAction Continue
            }
        }
        if ($null -ne $sessionFailure) {
            try {
                $destination = Join-Path $diagnosticsRoot $session.Name
                [IO.Directory]::CreateDirectory($destination) | Out-Null
                foreach ($item in @(Get-ChildItem -LiteralPath $scenarioRoot -Force | Where-Object Name -NE "fake-spatial-analyzer")) {
                    Copy-Item -LiteralPath $item.FullName -Destination $destination -Recurse -Force
                }
                [IO.File]::WriteAllText((Join-Path $destination "failure.txt"), "$sessionFailure")
                Write-Host "Saved diagnostics for CLI scenario session '$($session.Name)' to '$destination'."
            }
            catch {
                Write-Warning "The failed scenario diagnostics could not be retained." -WarningAction Continue
            }
            throw $sessionFailure
        }
    }

    $cliWorkingDirectory = $harnessRoot
    Invoke-PackagedCliTests

    Assert-RealResultsUnchanged -Before $realResultsBefore -After (Get-RealResultsState)
    if ($skippedScenarios.Count -eq 0) {
        Write-Host "All packaged CLI and MCP scenarios passed without SpatialAnalyzer; the real per-user results directory is unchanged."
    }
    else {
        Write-Host ("All executed packaged CLI and MCP scenarios passed without SpatialAnalyzer; the real per-user results " +
            "directory is unchanged. Skipped: $($skippedScenarios -join '; ').")
    }
}
catch {
    $failure = $_
}
finally {
    # Everything this run wrote is below its own directory, every profile and result file
    # included, and that directory is deleted only while its path still names it.
    $cleanupFailure = $null
    try {
        if (-not (Remove-RunDirectory -Handle $temporaryRootHandle -Path $temporaryRoot)) {
            $cleanupFailure = "Left '$temporaryRoot' in place: it is no longer the directory this run created, so this run does not delete it."
            Write-Host $cleanupFailure
        }
    }
    catch {
        $cleanupFailure = $_
        Write-Host "Could not remove this run's temporary directory '$temporaryRoot', which is left in place: $($_.Exception.Message)"
    }
}
if ($null -ne $failure) {
    throw $failure
}
if ($null -ne $cleanupFailure) {
    throw $cleanupFailure
}
