# Shared by the authorized attach-only entry point and the owned fake-worker scenario.
function New-CliSmokeProfile {
    if (-not ('BriosaCliSmokeProfile' -as [type])) {
        # Like the package scenario harness, hold the directory objects during the
        # run. Create them atomically and remove them by identity. Never recurse.
        Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

public sealed class BriosaCliSmokeProfile
{
    private const uint ListDirectory = 1, ReadAttributes = 0x80, Delete = 0x10000;
    private const uint GenericRead = 0x80000000, Synchronize = 0x100000;
    private const uint ShareReadWrite = 3, ShareAll = 7;
    private const uint OpenExisting = 3, BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000;
    private const uint ReparsePoint = 0x400, Directory = 0x10;
    private const uint FileOpen = 1, FileCreate = 2, DirectoryFile = 1, NonDirectoryFile = 0x40;
    private const uint SynchronousIo = 0x20, CaseInsensitive = 0x40;
    private const int FileDispositionInfo = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString { public ushort Length, MaximumLength; public IntPtr Buffer; }
    [StructLayout(LayoutKind.Sequential)]
    private struct ObjectAttributes
    {
        public int Length;
        public IntPtr RootDirectory, ObjectName;
        public uint Attributes;
        public IntPtr SecurityDescriptor, SecurityQualityOfService;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatusBlock { public IntPtr Status, Information; }
    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        public uint Attributes, CreatedLow, CreatedHigh, AccessedLow, AccessedHigh, WrittenLow, WrittenHigh;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }
    private sealed class HeldDirectory
    {
        public string Name;
        public SafeFileHandle Parent, Created, Guard;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);
    [DllImport("ntdll.dll")]
    private static extern int NtCreateFile(out SafeFileHandle handle, uint access, ref ObjectAttributes attributes,
        out IoStatusBlock status, IntPtr allocationSize, uint fileAttributes, uint share, uint disposition,
        uint options, IntPtr extendedAttributes, uint extendedAttributesLength);
    [DllImport("ntdll.dll")]
    private static extern uint RtlNtStatusToDosError(int status);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation info);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int infoClass, ref byte delete, uint length);

    private readonly SafeFileHandle temporaryParent;
    private readonly List<HeldDirectory> directories = new List<HeldDirectory>();
    private bool? removed;
    public string LocalAppData { get; }

    public BriosaCliSmokeProfile(string tempPath, string target)
    {
        var rootName = "briosa-cli-smoke-" + Guid.NewGuid().ToString("N");
        LocalAppData = Path.Combine(tempPath, rootName, "AppData", "Local");
        temporaryParent = CreateFileW(tempPath, ListDirectory | ReadAttributes, ShareReadWrite, IntPtr.Zero,
            OpenExisting, BackupSemantics | OpenReparsePoint, IntPtr.Zero);
        try
        {
            RequireDirectory(temporaryParent);
            var parent = temporaryParent;
            foreach (var name in new[] { rootName, "AppData", "Local", "Briosa", "cli", target, "results" })
            {
                var owned = new HeldDirectory { Name = name, Parent = parent,
                    Created = OpenAt(parent, name, ListDirectory | ReadAttributes, ShareAll, FileCreate, DirectoryFile) };
                directories.Add(owned);
                // Keep the creation handle to identify the exact object at cleanup.
                // A second handle prevents delete/rename until cleanup begins.
                owned.Guard = OpenAt(parent, name, ListDirectory | ReadAttributes, ShareReadWrite, FileOpen, DirectoryFile);
                if (!SameDirectory(owned.Created, owned.Guard))
                    throw new IOException("A smoke profile directory changed during creation.");
                parent = owned.Created;
            }
        }
        catch
        {
            TryRemove();
            throw;
        }
    }

    private static SafeFileHandle OpenAt(SafeFileHandle parent, string name, uint access,
        uint share, uint disposition, uint options)
    {
        if (string.IsNullOrEmpty(name) || name == "." || name == ".." || name.IndexOfAny(new[] { '\\', '/', ':' }) >= 0)
            throw new ArgumentException("Expected a single profile path component.");
        var text = Marshal.StringToHGlobalUni(name);
        var reference = IntPtr.Zero;
        try
        {
            var bytes = checked((ushort)(name.Length * 2));
            reference = Marshal.AllocHGlobal(Marshal.SizeOf<UnicodeString>());
            Marshal.StructureToPtr(new UnicodeString { Length = bytes, MaximumLength = bytes, Buffer = text }, reference, false);
            var attributes = new ObjectAttributes { Length = Marshal.SizeOf<ObjectAttributes>(),
                RootDirectory = parent.DangerousGetHandle(), ObjectName = reference, Attributes = CaseInsensitive };
            var result = NtCreateFile(out var handle, access | Synchronize, ref attributes, out _, IntPtr.Zero,
                0, share, disposition, options | OpenReparsePoint | SynchronousIo, IntPtr.Zero, 0);
            GC.KeepAlive(parent);
            if (result < 0)
            {
                handle.Dispose();
                throw new Win32Exception((int)RtlNtStatusToDosError(result));
            }
            return handle;
        }
        finally
        {
            Marshal.FreeHGlobal(reference);
            Marshal.FreeHGlobal(text);
        }
    }

    private static FileInformation Info(SafeFileHandle handle)
    {
        if (!GetFileInformationByHandle(handle, out var info))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return info;
    }

    private static FileInformation RequireDirectory(SafeFileHandle handle)
    {
        var info = Info(handle);
        if ((info.Attributes & (Directory | ReparsePoint)) != Directory)
            throw new IOException("A smoke profile directory is not an ordinary directory.");
        return info;
    }

    private static bool SameDirectory(SafeFileHandle first, SafeFileHandle second)
    {
        var a = RequireDirectory(first);
        var b = RequireDirectory(second);
        return a.Volume == b.Volume && a.IndexHigh == b.IndexHigh && a.IndexLow == b.IndexLow;
    }

    private static void MarkForDeletion(SafeFileHandle handle)
    {
        byte delete = 1;
        if (!SetFileInformationByHandle(handle, FileDispositionInfo, ref delete, 1))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    public byte[] ReadAndRemoveSpill(string name, int size, string sha256)
    {
        // Read, verify, and delete the same open object, relative to the held
        // results directory. A replacement, link, or unverified file stays put.
        using var handle = OpenAt(directories[directories.Count - 1].Created, name,
            GenericRead | Delete, 0, FileOpen, NonDirectoryFile);
        var info = Info(handle);
        if ((info.Attributes & (Directory | ReparsePoint)) != 0 || info.Links != 1)
            throw new IOException("The spill is not an ordinary file with a single link.");
        using var stream = new FileStream(handle, FileAccess.Read);
        if (size <= 1 || stream.Length != size)
            throw new IOException("The spill size differs from the envelope.");
        var bytes = new byte[size];
        stream.ReadExactly(bytes);
        if (!string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), sha256, StringComparison.OrdinalIgnoreCase))
            throw new IOException("The spill hash differs from the envelope.");
        MarkForDeletion(handle);
        return bytes;
    }

    public bool TryRemove()
    {
        if (removed.HasValue)
            return removed.Value;
        var success = true;
        for (int index = directories.Count - 1; index >= 0; --index)
        {
            var owned = directories[index];
            owned.Guard?.Dispose();
            try
            {
                using var deleting = OpenAt(owned.Parent, owned.Name, ReadAttributes | Delete, ShareAll, FileOpen, DirectoryFile);
                if (SameDirectory(owned.Created, deleting))
                    MarkForDeletion(deleting);
                else
                    success = false;
            }
            catch (Win32Exception) { success = false; }
            catch (IOException) { success = false; }
            finally { owned.Created.Dispose(); }
        }
        temporaryParent.Dispose();
        removed = success;
        return success;
    }
}
'@
    }
    $temp = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath([IO.Path]::GetTempPath()))
    if ($temp.StartsWith('\\') -or [IO.DriveInfo]::new([IO.Path]::GetPathRoot($temp)).DriveType -eq 'Network') {
        throw 'The disposable profile requires a local temporary directory.'
    }
    [BriosaCliSmokeProfile]::new($temp, '2026.1.0529.7')
}

function Invoke-CliSmokeWithProfile {
    param(
        [ValidateSet('licensed', 'fake-worker')][string]$Mode,
        [string]$PackageDirectory,
        [uri]$ServerAddress,
        [string]$EvidenceDirectory,
        [string]$ScriptCommit
    )

    try { $profile = New-CliSmokeProfile }
    catch { throw 'Not started. Could not create and hold a new disposable CLI profile.' }
    try {
        Invoke-CliSmoke @PSBoundParameters -VerifiedLocalAppData $profile.LocalAppData -OwnedProfile $profile
    }
    finally {
        if (-not $profile.TryRemove()) {
            Write-Warning 'The disposable CLI profile could not be fully removed. Unverified entries were left in place.'
        }
    }
}

function Invoke-CliSmoke {
    param(
        [ValidateSet('licensed', 'fake-worker')][string]$Mode,
        [string]$PackageDirectory,
        [uri]$ServerAddress,
        [string]$EvidenceDirectory,
        [string]$ScriptCommit,
        [string]$VerifiedLocalAppData,
        [BriosaCliSmokeProfile]$OwnedProfile
    )

    $ErrorActionPreference = 'Stop'
    Set-StrictMode -Off # Missing JSON members are tested as null.
    $target = '2026.1.0529.7'
    $restriction = 'profile=read-only; deny=interactive_ui'
    $statusMethod = '/briosa.DiscoveryService/ListCapabilities'
    $checks = [Collections.Generic.List[object]]::new()
    $calls = [Collections.Generic.List[object]]::new()
    $state = @{ current = $null; check = 'evidence_destination'; mcp = $null; attachment = $null }
    $evidence = [ordered]@{
        evidence_kind = $Mode
        script_commit = $ScriptCommit
        script_sha256 = [ordered]@{}
        package_files = [ordered]@{}
        server = $null
        counts = $null
        calls = $calls
        checks = $checks
        mcp_process_exit_code = $null
        failed_check = $null
        passed = $false
    }

    function Test-Check([string]$Name, [bool]$Passed) {
        $state.check = $Name
        $checks.Add([ordered]@{ step = $state.current.step; name = $Name; passed = $Passed })
        if (-not $Passed) { throw 'Smoke check failed.' }
    }

    function Assert-NoReparsePoint([string]$Path) {
        for ($ancestor = [IO.DirectoryInfo]::new($Path); $ancestor; $ancestor = $ancestor.Parent) {
            if ($ancestor.Exists -and ($ancestor.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                throw 'A smoke directory traverses a reparse point.'
            }
        }
    }

    function New-SmokeStartInfo([string]$Executable, [string]$WorkingDirectory) {
        $info = [Diagnostics.ProcessStartInfo]::new($Executable)
        $info.WorkingDirectory = $WorkingDirectory
        $info.UseShellExecute = $false
        $info.CreateNoWindow = $true
        $info.RedirectStandardOutput = $true
        $info.RedirectStandardError = $true
        $info.StandardOutputEncoding = [Text.UTF8Encoding]::new($false, $true)
        $info.Environment['LOCALAPPDATA'] = $VerifiedLocalAppData
        $info.Environment['USERPROFILE'] = [IO.DirectoryInfo]::new($VerifiedLocalAppData).Parent.Parent.FullName
        foreach ($name in @('DOTNET_ROOT', 'DOTNET_ROOT_X64', 'DOTNET_ROOT(x86)')) {
            $null = $info.Environment.Remove($name)
        }
        $info
    }

    function Start-CliChild([string[]]$Arguments, [switch]$Stdio) {
        $info = New-SmokeStartInfo $exe $packageRoot
        $info.RedirectStandardInput = $Stdio.IsPresent
        if ($Stdio) { $info.StandardInputEncoding = [Text.UTF8Encoding]::new($false, $true) }
        foreach ($argument in ($Arguments + @('--endpoint', $endpoint))) {
            $info.ArgumentList.Add($argument)
        }
        [Diagnostics.Process]::Start($info)
    }

    function Stop-SmokeChild([Diagnostics.Process]$Child) {
        try {
            if (-not $Child.HasExited) {
                $Child.Kill()
                if (-not $Child.WaitForExit(5000)) { throw 'The CLI child did not exit.' }
            }
        }
        finally {
            $Child.Dispose()
        }
    }

    function Get-RedirectedLocalAppData {
        # Windows expands its known folder in the fresh child. Use the same
        # profile environment as the CLI, before sending anything to the server.
        $info = New-SmokeStartInfo (Join-Path $PSHOME 'pwsh.exe') $VerifiedLocalAppData
        $info.Environment['POWERSHELL_TELEMETRY_OPTOUT'] = '1'
        foreach ($arg in @('-NoProfile', '-NonInteractive', '-Command',
                '[Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)')) {
            $info.ArgumentList.Add($arg)
        }
        # PowerShell may populate a startup cache under Local AppData\Microsoft.
        # Block it for this probe with a new file that Windows removes by handle.
        $cacheBlocker = [IO.FileStream]::new((Join-Path $VerifiedLocalAppData 'Microsoft'),
            [IO.FileMode]::CreateNew, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None, 4096,
            [IO.FileOptions]::DeleteOnClose)
        $probe = $null
        try {
            $probe = [Diagnostics.Process]::Start($info)
            $output = $probe.StandardOutput.ReadToEndAsync()
            $errors = $probe.StandardError.BaseStream.CopyToAsync([IO.Stream]::Null)
            if (-not $probe.WaitForExit(10000) -or $probe.ExitCode -ne 0) {
                throw 'The profile probe did not finish successfully.'
            }
            $null = $errors.WaitAsync([TimeSpan]::FromSeconds(2)).GetAwaiter().GetResult()
            $output.WaitAsync([TimeSpan]::FromSeconds(2)).GetAwaiter().GetResult().Trim()
        }
        finally {
            try { if ($null -ne $probe) { Stop-SmokeChild $probe } }
            finally { $cacheBlocker.Dispose() }
        }
    }

    function Get-ResultsSnapshot([string]$Path) {
        try { $entry = Get-Item -LiteralPath $Path -Force -ErrorAction Stop }
        catch [Management.Automation.ItemNotFoundException] { return 'absent' }
        if (-not $entry.PSIsContainer -or ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw 'The per-user results directory is not an ordinary directory.'
        }
        $rows = [Collections.Generic.List[string]]::new()
        foreach ($item in $entry.EnumerateFileSystemInfos()) {
            $length = if ($item -is [IO.FileInfo]) { $item.Length }
            $rows.Add("$($item.Name)|$($item.Attributes)|$length|$($item.LastWriteTimeUtc.Ticks)")
        }
        $rows.Sort([StringComparer]::Ordinal)
        # The snapshot is used only for comparison and is never printed or recorded.
        "present|$($entry.LastWriteTimeUtc.Ticks)" + [string]::Join([char]0, $rows)
    }

    function Start-SmokeStep([string]$Surface, [string]$Command, [string]$OperationId) {
        $state.check = 'response'
        $state.current = [ordered]@{
            step = $calls.Count + 1
            surface = $Surface
            command = $Command
            operation_id = if ($OperationId) { $OperationId }
            outcome = 'response_unavailable'
            disposition = 'not-started'
            exit_code = $null
            mp_code = $null
            duration_ms = $null
        }
        $calls.Add($state.current)
    }

    function Read-Execution($Envelope, [bool]$IsMp) {
        $row = $state.current
        if ($Envelope.outcome -cin @('succeeded', 'usage_error', 'rejected_locally', 'server_unreachable',
            'server_incompatible', 'not_started', 'invalid_request', 'mp_failed', 'partial_success',
            'outputs_incomplete', 'completion_evidence_unavailable', 'started_outcome_unknown',
            'output_write_failed', 'internal_error')) {
            $row.outcome = $Envelope.outcome
        }
        if ($IsMp -and $Envelope.envelope_version -eq 1) {
            if ($Envelope.execution.disposition -ceq 'EXECUTION_DISPOSITION_NOT_STARTED' -and
                $row.outcome -cin @('usage_error', 'rejected_locally', 'server_unreachable',
                    'server_incompatible', 'not_started', 'invalid_request', 'internal_error')) {
                $row.disposition = 'not-started'
            }
            if ($Envelope.execution.disposition -ceq 'EXECUTION_DISPOSITION_COMPLETED' -and
                $row.outcome -cin @('succeeded', 'mp_failed', 'partial_success', 'outputs_incomplete', 'output_write_failed')) {
                $row.disposition = 'completed'
            }
            $code = $Envelope.execution.mp_execution.mp_result_code
            if ($code -is [long] -or $code -is [int]) { $row.mp_code = $code }
        }
    }

    function Invoke-CliStep([string]$Command, [string[]]$Arguments, [string]$OperationId,
        [switch]$Mp, [string]$Outcome = 'succeeded', [int]$ExitCode = 0) {
        Start-SmokeStep 'CLI' $Command $OperationId
        $timer = [Diagnostics.Stopwatch]::StartNew()
        $child = $null
        try {
            $child = Start-CliChild $Arguments
            if ($Mp) { $state.current.disposition = 'outcome-unknown' }
            $stdout = $child.StandardOutput.ReadToEndAsync()
            $stderr = $child.StandardError.BaseStream.CopyToAsync([IO.Stream]::Null)
            # Let even the longest supported quick server watchdog deliver its outcome.
            $budget = if ($Mp) { 645000 } else { 60000 }
            if (-not $child.WaitForExit($budget)) { throw 'The CLI response timed out.' }
            $state.current.exit_code = $child.ExitCode
            $json = $stdout.WaitAsync([TimeSpan]::FromSeconds(5)).GetAwaiter().GetResult().TrimEnd([char]13, [char]10)
            $null = $stderr.WaitAsync([TimeSpan]::FromSeconds(5)).GetAwaiter().GetResult()
            $envelope = ConvertFrom-Json -AsHashtable -InputObject $json
            Read-Execution $envelope $Mp.IsPresent
            if ($Command -ceq 'status') {
                $evidence.server = Get-SafeStatus $envelope
            }
            Test-Check 'cli_envelope' ($json -notmatch '[\r\n]' -and $envelope.envelope_version -eq 1 -and
                $envelope.command -ceq $Command -and $state.current.outcome -ceq $Outcome -and
                $envelope.exit_code -eq $ExitCode -and $child.ExitCode -eq $ExitCode)
            $envelope
        }
        finally {
            $state.current.duration_ms = $timer.ElapsedMilliseconds
            if ($null -ne $child) { Stop-SmokeChild $child }
        }
    }

    function Invoke-McpStep([string]$Method, $Parameters, [string]$Tool, [string]$OperationId,
        [switch]$Mp, [string]$Outcome = 'succeeded') {
        $command = if ($Tool) { $Tool } else { $Method }
        Start-SmokeStep 'MCP' $command $OperationId
        $timer = [Diagnostics.Stopwatch]::StartNew()
        $child = $state.mcp
        $isNotification = $Method -ceq 'notifications/initialized'
        $request = [ordered]@{ jsonrpc = '2.0'; method = $Method }
        if (-not $isNotification) {
            $request.id = $state.current.step
            $request.params = $Parameters
        }
        try {
            if ($Mp) { $state.current.disposition = 'outcome-unknown' }
            $writeBudget = [TimeSpan]::FromSeconds(10)
            $write = $child.StandardInput.WriteLineAsync(($request | ConvertTo-Json -Depth 12 -Compress))
            $null = $write.WaitAsync($writeBudget).GetAwaiter().GetResult()
            $null = $child.StandardInput.FlushAsync().WaitAsync($writeBudget).GetAwaiter().GetResult()
            if ($isNotification) {
                $state.current.outcome = 'sent'
                return
            }
            $budget = [TimeSpan]::FromSeconds($(if ($Mp) { 645 } else { 60 }))
            $line = $child.StandardOutput.ReadLineAsync().WaitAsync($budget).GetAwaiter().GetResult()
            $response = ConvertFrom-Json -AsHashtable -InputObject $line
            Test-Check 'mcp_response' ($response.jsonrpc -ceq '2.0' -and $response.id -eq $request.id -and
                $null -eq $response.error -and $null -ne $response.result)
            if (-not $Tool) {
                $state.current.outcome = 'succeeded'
                return $response.result
            }
            $envelope = $response.result.structuredContent
            Read-Execution $envelope $Mp.IsPresent
            $isError = $Outcome -cne 'succeeded'
            $session = $envelope.mcp.session
            if ($Tool -ceq 'briosa_status') { $state.attachment = $session.attachment_id }
            Test-Check 'mcp_tool_envelope' ($envelope.envelope_version -eq 1 -and
                $envelope.mcp.tool -ceq $Tool -and $state.current.outcome -ceq $Outcome -and
                $response.result.isError -is [bool] -and $response.result.isError -eq $isError -and
                $envelope.mcp.is_error -eq $isError -and $envelope.mcp.do_not_retry -eq $false -and
                $session.state -ceq 'attached' -and $state.attachment -and $session.attachment_id -ceq $state.attachment)
            $envelope
        }
        finally {
            $state.current.duration_ms = $timer.ElapsedMilliseconds
        }
    }

    function Invoke-SmokeTool([string]$Tool, $Arguments, [string]$OperationId,
        [switch]$Mp, [string]$Outcome = 'succeeded') {
        Invoke-McpStep 'tools/call' @{ name = $Tool; arguments = $Arguments } $Tool $OperationId -Mp:$Mp -Outcome $Outcome
    }

    function Assert-Server($Envelope, [string]$Method = $statusMethod, [string]$Status = 'OK') {
        $server = $Envelope.server
        $reported = $evidence.server
        Test-Check 'server_identity' ($Envelope.endpoint -ceq $endpoint -and $server.verified -eq $true -and
            $server.execution_supported -eq $true -and $server.spatial_analyzer_target -ceq $target -and
            $server.protocol_package -ceq 'briosa' -and $server.compatibility.major -eq 3 -and
            $server.compatibility.revision -ge 2 -and $server.briosa_version -ceq $reported.briosa_version -and
            $server.source_revision -ceq $reported.source_revision -and
            $server.interop_fingerprint -ceq $reported.interop_fingerprint -and
            $server.compatibility.revision -eq $reported.compatibility_revision -and
            $Envelope.transport.method -ceq $Method -and $Envelope.transport.status -ceq $Status)
    }

    function Get-SafeStatus($Envelope) {
        $server = $Envelope.server
        $info = $Envelope.data.server_info
        $claims = foreach ($identity in @($info.activated_sdk_identity, $info.connected_spatial_analyzer_identity)) {
            [ordered]@{
                version = if ($identity.version -cmatch '^\d{4}\.\d+\.\d+\.\d+$') { $identity.version }
                source = if ($identity.source -cmatch '^RUNTIME_IDENTITY_EVIDENCE_SOURCE_(UNSPECIFIED|UNAVAILABLE|OPERATOR_ATTESTATION|RUNTIME_VERIFICATION)$') { $identity.source }
                match_state = if ($identity.match_state -cmatch '^RUNTIME_IDENTITY_MATCH_STATE_(UNSPECIFIED|UNAVAILABLE|EXACT_MATCH|MISMATCH)$') { $identity.match_state }
            }
        }
        [ordered]@{
            briosa_version = if ($server.briosa_version -cmatch '^\d+\.\d+\.\d+(?:[-+][0-9A-Za-z.+-]+)?$') { $server.briosa_version }
            source_revision = if ($server.source_revision -cmatch '^[0-9a-f]{40}$') { $server.source_revision }
            interop_fingerprint = if ($server.interop_fingerprint -cmatch '^sha256:[0-9A-Fa-f]{64}$') { $server.interop_fingerprint }
            protocol_package = if ($server.protocol_package -ceq 'briosa') { 'briosa' }
            spatial_analyzer_target = if ($server.spatial_analyzer_target -cmatch '^\d{4}\.\d+\.\d+\.\d+$') { $server.spatial_analyzer_target }
            compatibility_major = if ($server.compatibility.major -is [long]) { $server.compatibility.major }
            compatibility_revision = if ($server.compatibility.revision -is [long]) { $server.compatibility.revision }
            ready_for_mp = $info.ready_for_mp -eq $true
            call_available = $Envelope.data.call_available -eq $true
            worker_state = if ($info.worker_state -cmatch '^WORKER_RUNTIME_STATE_(UNSPECIFIED|STOPPED|STARTING|READY|DEGRADED|STOPPING)$') { $info.worker_state }
            spatial_analyzer_connection_state = if ($info.spatial_analyzer_connection_state -cmatch '^SPATIAL_ANALYZER_CONNECTION_STATE_(UNSPECIFIED|DISCONNECTED|CONNECTING|CONNECTED|FAULTED|STOPPING)$') { $info.spatial_analyzer_connection_state }
            spatial_analyzer_execution_readiness_state = if ($info.spatial_analyzer_execution_readiness_state -cmatch '^SPATIAL_ANALYZER_EXECUTION_READINESS_STATE_(UNSPECIFIED|UNVERIFIED|VERIFYING|EXECUTION_READY|COMPETING_CLIENT_SUSPECTED|OPERATOR_RECOVERY_REQUIRED)$') { $info.spatial_analyzer_execution_readiness_state }
            admission_profile = if ($Envelope.data.admission_profile -cin @('read-only', 'standard', 'device', 'full')) { $Envelope.data.admission_profile }
            policy_fingerprint = if ($Envelope.data.policy_fingerprint -cmatch '^sha256:[0-9A-Fa-f]{64}$') { $Envelope.data.policy_fingerprint }
            configured_interaction_mode = if ($info.configured_spatial_analyzer_interaction_mode -cmatch '^CONFIGURED_SPATIAL_ANALYZER_INTERACTION_MODE_(UNSPECIFIED|UNCHANGED|SILENT|AUTOMATIC|MANUAL)$') { $info.configured_spatial_analyzer_interaction_mode }
            activated_sdk_identity = $claims[0]
            connected_spatial_analyzer_identity = $claims[1]
        }
    }

    function Assert-Discovery($Envelope) {
        Assert-Server $Envelope
        Test-Check 'discovery_policy' ($Envelope.data.policy_fingerprint -ceq $evidence.server.policy_fingerprint -and
            $Envelope.data.admission_profile -ceq $evidence.server.admission_profile)
    }

    function Get-CategoryCounts($Categories) {
        Test-Check 'category_count' (@($Categories.category | Sort-Object -Unique).Count -eq 20 -and
            $Categories.Count -eq 20)
        $counts = [ordered]@{ categories = 20; operations = 0; server_admitted = 0; server_denied = 0; read_only_tier = 0 }
        foreach ($category in $Categories) {
            $tiers = $category.tiers
            Test-Check 'category_partitions' ($category.operations -gt 0 -and $category.admitted -ge 0 -and
                $category.denied -ge 0 -and $category.operations -eq ($category.admitted + $category.denied) -and
                $category.operations -eq ($tiers.read_only + $tiers.read_only_restricted + $tiers.mutating + $tiers.excluded))
            $counts.operations += $category.operations
            $counts.server_admitted += $category.admitted
            $counts.server_denied += $category.denied
            $counts.read_only_tier += $tiers.read_only
        }
        $counts
    }

    function Assert-Operation($Operation, $Spec) {
        Test-Check 'operation_metadata' ($Operation.operation_id -ceq $Spec.Id -and
            $Operation.mp_step -ceq $Spec.Step -and $Operation.fully_qualified_method -ceq $Spec.Method -and
            $Operation.tier -ceq $Spec.Tier -and @($Operation.risk_flags).Count -eq 0 -and
            $Operation.effect -ceq $Spec.Effect -and $Operation.duration_class -ceq 'OPERATION_DURATION_CLASS_QUICK' -and
            $Operation.validation_status -ceq 'OPERATION_VALIDATION_STATUS_NO_RECORDED_GAP' -and
            ($Spec.Tier -ceq 'mutating' -or $Operation.admission -ceq 'OPERATION_ADMISSION_ADMITTED'))
    }

    function Assert-Completed($Envelope, $Spec, [string]$Delivery = 'inline') {
        Assert-Server $Envelope $Spec.Method
        Assert-Operation $Envelope.data.operation $Spec
        Test-Check 'mp_completed' ($state.current.disposition -ceq 'completed' -and $state.current.mp_code -eq 2 -and
            $Envelope.execution.request_sent -eq $true -and $Envelope.execution.caller_restriction -ceq $restriction -and
            $Envelope.execution.disposition_source -ceq 'grpc_ok' -and $Envelope.execution.completion_evidence -ceq 'available' -and
            $Envelope.execution.mp_execution.state -ceq 'MP_EXECUTION_STATE_SUCCEEDED' -and
            $null -eq $Envelope.failure -and $Envelope.data.result_delivery -ceq $Delivery)
    }

    # Validate destinations before starting children. Evidence never contains private
    # file paths or the CLI's unfiltered stdout, stderr, or error text.
    $record = $null
    $realResultsBefore = $null
    try {
        $workingDirectory = (Get-Location).ProviderPath
        $evidenceRoot = [IO.Path]::GetFullPath($EvidenceDirectory, $workingDirectory)
        $packageRoot = [IO.Path]::GetFullPath($PackageDirectory, $workingDirectory)
        $profileRoot = [IO.DirectoryInfo]::new($VerifiedLocalAppData).Parent.Parent.FullName
        if ($evidenceRoot.StartsWith('\\') -or $packageRoot.StartsWith('\\') -or
            $evidenceRoot.TrimEnd('\') -eq $profileRoot -or
            $evidenceRoot.StartsWith("$profileRoot\", [StringComparison]::OrdinalIgnoreCase)) {
            throw 'Use local directories, with evidence outside the disposable profile.'
        }
        for ($parent = [IO.DirectoryInfo]::new($evidenceRoot); $parent; $parent = $parent.Parent) {
            if (Test-Path -LiteralPath (Join-Path $parent.FullName '.git')) {
                throw 'Evidence must be outside the repository.'
            }
        }
        Assert-NoReparsePoint $evidenceRoot
        $null = [IO.Directory]::CreateDirectory($evidenceRoot)
        $recordName = "briosa-cli-smoke-$Mode-$([Guid]::NewGuid().ToString('N')).json"
        $record = [IO.File]::Open((Join-Path $evidenceRoot $recordName), [IO.FileMode]::CreateNew, [IO.FileAccess]::Write)

        Test-Check 'loopback_endpoint' ($ServerAddress.IsAbsoluteUri -and $ServerAddress.Scheme -ceq 'http' -and
            $ServerAddress.Host -cin @('127.0.0.1', '[::1]') -and $ServerAddress.Port -gt 0 -and
            $ServerAddress.AbsolutePath -ceq '/' -and -not $ServerAddress.UserInfo -and
            -not $ServerAddress.Query -and -not $ServerAddress.Fragment)
        $endpoint = $ServerAddress.GetLeftPart([UriPartial]::Authority)
        Assert-NoReparsePoint $VerifiedLocalAppData
        $resultsDirectory = Join-Path $VerifiedLocalAppData "Briosa\cli\$target\results"
        Test-Check 'fresh_profile' ($OwnedProfile.LocalAppData -ceq $VerifiedLocalAppData -and
            [IO.Directory]::Exists($resultsDirectory) -and @(Get-ChildItem -LiteralPath $resultsDirectory -Force).Count -eq 0)
        $state.check = 'redirected_profile'
        $realLocalAppData = [Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)
        Test-Check 'redirected_profile' ($realLocalAppData -and $realLocalAppData -ne $VerifiedLocalAppData -and
            (Get-RedirectedLocalAppData) -eq $VerifiedLocalAppData)
        $state.check = 'real_results_snapshot'
        $realResultsPath = Join-Path $realLocalAppData "Briosa\cli\$target\results"
        Assert-NoReparsePoint $realResultsPath
        $realResultsBefore = Get-ResultsSnapshot $realResultsPath

        Test-Check 'script_commit' ($ScriptCommit -cmatch '^[0-9a-f]{40}$')
        foreach ($file in @('Test-LicensedCliSmoke.ps1', 'Invoke-CliSmoke.ps1')) {
            $evidence.script_sha256[$file] = (Get-FileHash -LiteralPath (Join-Path $PSScriptRoot $file)).Hash
        }
        $exe = Join-Path $packageRoot 'Briosa.Cli.exe'
        foreach ($file in @('Briosa.Cli.exe', 'Briosa.Cli.dll')) {
            $path = Join-Path $packageRoot $file
            Test-Check 'package_file_present' ([IO.File]::Exists($path))
            $evidence.package_files[$file] = [ordered]@{
                sha256 = (Get-FileHash -LiteralPath $path).Hash
                signature_status = [string](Get-AuthenticodeSignature -LiteralPath $path).Status
            }
        }

        $status = Invoke-CliStep 'status' @('status')
        Assert-Server $status
        Test-Check 'exact_target_ready' ($evidence.server.ready_for_mp -and $evidence.server.call_available -and
            $evidence.server.admission_profile -and $evidence.server.policy_fingerprint -and
            $evidence.server.worker_state -ceq 'WORKER_RUNTIME_STATE_READY' -and
            $evidence.server.spatial_analyzer_connection_state -ceq 'SPATIAL_ANALYZER_CONNECTION_STATE_CONNECTED' -and
            $evidence.server.spatial_analyzer_execution_readiness_state -ceq 'SPATIAL_ANALYZER_EXECUTION_READINESS_STATE_EXECUTION_READY' -and
            $evidence.server.activated_sdk_identity.version -ceq $target -and
            $evidence.server.activated_sdk_identity.source -cin @('RUNTIME_IDENTITY_EVIDENCE_SOURCE_RUNTIME_VERIFICATION', 'RUNTIME_IDENTITY_EVIDENCE_SOURCE_OPERATOR_ATTESTATION') -and
            $evidence.server.activated_sdk_identity.match_state -ceq 'RUNTIME_IDENTITY_MATCH_STATE_EXACT_MATCH' -and
            $evidence.server.connected_spatial_analyzer_identity.version -ceq $target -and
            $evidence.server.connected_spatial_analyzer_identity.source -cin @('RUNTIME_IDENTITY_EVIDENCE_SOURCE_RUNTIME_VERIFICATION', 'RUNTIME_IDENTITY_EVIDENCE_SOURCE_OPERATOR_ATTESTATION') -and
            $evidence.server.connected_spatial_analyzer_identity.match_state -ceq 'RUNTIME_IDENTITY_MATCH_STATE_EXACT_MATCH')

        $categories = Invoke-CliStep 'ops categories' @('ops', 'categories')
        Assert-Discovery $categories
        $counts = Get-CategoryCounts $categories.data.categories
        $evidence.counts = $counts
        $search = Invoke-CliStep 'ops search' @('ops', 'search', '--tier', 'read_only', '--limit', '1')
        Assert-Discovery $search
        $counts.read_only_admitted = $search.data.total_matches
        $counts.read_only_tier_server_denied = $counts.read_only_tier - $counts.read_only_admitted
        $counts.read_only_denied = $counts.operations - $counts.read_only_admitted
        Test-Check 'restricted_discovery_counts' ($counts.read_only_admitted -gt 0 -and $counts.read_only_tier_server_denied -ge 0 -and
            $counts.read_only_admitted -le $counts.server_admitted -and
            $counts.read_only_tier_server_denied -le $counts.server_denied -and
            $search.data.include_denied -eq $false -and $search.data.operations.Count -eq 1 -and
            $search.data.operations[0].tier -ceq 'read_only' -and
            $search.data.operations[0].admission -ceq 'OPERATION_ADMISSION_ADMITTED')

        Start-SmokeStep 'CLI' 'mcp'
        $state.check = 'mcp_start'
        $timer = [Diagnostics.Stopwatch]::StartNew()
        try {
            $state.mcp = Start-CliChild @('mcp') -Stdio
            $mcpErrors = $state.mcp.StandardError.BaseStream.CopyToAsync([IO.Stream]::Null)
            $state.current.outcome = 'launched'
        }
        finally { $state.current.duration_ms = $timer.ElapsedMilliseconds }
        $init = Invoke-McpStep 'initialize' @{
            protocolVersion = '2025-11-25'; capabilities = @{}; clientInfo = @{ name = 'briosa-cli-smoke'; version = '1.0.0' }
        }
        Test-Check 'mcp_initialized' ($init.protocolVersion -ceq '2025-11-25' -and $null -ne $init.capabilities.tools)
        Invoke-McpStep 'notifications/initialized'
        $list = Invoke-McpStep 'tools/list' @{}
        Test-Check 'mcp_tools' (($list.tools.name -join ',') -ceq
            'briosa_status,briosa_list_categories,briosa_search_operations,briosa_describe_operation,briosa_query' -and
            @($list.tools | Where-Object { $_.annotations.readOnlyHint -ne $true -or $_.annotations.destructiveHint -ne $false }).Count -eq 0)

        $mcpStatus = Invoke-SmokeTool 'briosa_status' @{}
        Assert-Server $mcpStatus
        Test-Check 'status_matches' ((Get-SafeStatus $mcpStatus | ConvertTo-Json -Depth 5 -Compress) -ceq
            ($evidence.server | ConvertTo-Json -Depth 5 -Compress))
        $mcpCategories = Invoke-SmokeTool 'briosa_list_categories' @{}
        Assert-Discovery $mcpCategories
        Test-Check 'categories_match' (($mcpCategories.data.categories | ConvertTo-Json -Depth 8 -Compress) -ceq
            ($categories.data.categories | ConvertTo-Json -Depth 8 -Compress))
        $mcpSearch = Invoke-SmokeTool 'briosa_search_operations' @{ tier = 'read_only'; limit = 1 }
        Assert-Discovery $mcpSearch
        Test-Check 'search_matches' (($mcpSearch.data | ConvertTo-Json -Depth 8 -Compress) -ceq
            ($search.data | ConvertTo-Json -Depth 8 -Compress))

        # Describe and check every operation before sending any MP request.
        $specs = @(
            @{ Id = 'analysis_operations.get_number_of_collections'; Step = 'Get Number of Collections'; Method = '/briosa.AnalysisOperations/GetNumberOfCollections'; Surface = 'CLI'; Request = '{}' }
            @{ Id = 'construction_operations.get_active_collection_name'; Step = 'Get Active Collection Name'; Method = '/briosa.ConstructionOperations/GetActiveCollectionName'; Surface = 'CLI'; Request = '{}' }
            @{ Id = 'utility_operations.get_active_units'; Step = 'Get Active Units'; Method = '/briosa.UtilityOperations/GetActiveUnits'; Surface = 'CLI'; Request = '{}'; Spill = $true }
            @{ Id = 'analysis_operations.get_ith_collection_name'; Step = 'Get i-th Collection Name'; Method = '/briosa.AnalysisOperations/GetIthCollectionName'; Surface = 'MCP'; Request = '{"collection_index":0}' }
            @{ Id = 'utility_operations.get_working_frame_properties'; Step = 'Get Working Frame Properties'; Method = '/briosa.UtilityOperations/GetWorkingFrameProperties'; Surface = 'MCP'; Request = '{}' }
            @{ Id = 'reporting_operations.get_defined_report_tags'; Step = 'Get Defined Report Tags'; Method = '/briosa.ReportingOperations/GetDefinedReportTags'; Surface = 'MCP'; Request = '{}' }
            # An unsupported unit prevents server mapping if the local tier guard regresses.
            @{ Id = 'utility_operations.set_active_units'; Step = 'Set Active Units'; Method = '/briosa.UtilityOperations/SetActiveUnits'; Surface = 'CLI'; Request = '{"length":"DISTANCE_UNITS_UNSPECIFIED"}'; LocalDenial = $true }
            # The server evaluates this option before mapping. Required inputs are
            # absent, so unexpected admission still cannot produce a worker command.
            @{ Id = 'analysis_operations.query_points_to_objects'; Step = 'Query Points to Objects'; Method = '/briosa.AnalysisOperations/QueryPointsToObjects'; Surface = 'MCP'; Request = '{"show_results_dialog":true}'; ServerDenial = $true }
        )
        foreach ($spec in $specs) {
            $spec.Tier = if ($spec.LocalDenial) { 'mutating' } else { 'read_only' }
            $spec.Effect = if ($spec.LocalDenial) { 'OPERATION_EFFECT_MUTATING' } else { 'OPERATION_EFFECT_READ_ONLY' }
            $describe = if ($spec.Surface -ceq 'CLI') {
                Invoke-CliStep 'ops describe' @('ops', 'describe', $spec.Id) $spec.Id
            } else {
                Invoke-SmokeTool 'briosa_describe_operation' @{ operation_id = $spec.Id } $spec.Id
            }
            Assert-Server $describe
            Assert-Operation $describe.data.operation $spec
            Test-Check 'describe_schema' ($null -ne $describe.data.request_schema -and $describe.data.request_options.described)
            if ($spec.ServerDenial) {
                $options = @($describe.data.request_options.options | Where-Object field_name -ceq 'show_results_dialog')
                Test-Check 'reviewed_dialog_option' ($options.Count -eq 1 -and
                    $options[0].effect -ceq 'OPERATION_REQUEST_OPTION_EFFECT_INTERACTIVE_UI' -and
                    $options[0].condition -ceq 'OPERATION_REQUEST_OPTION_CONDITION_WHEN_TRUE' -and
                    $options[0].activates_when_omitted -eq $false)
                $spec.Option = $options[0]
            } elseif (-not $spec.LocalDenial) {
                Test-Check 'read_has_no_conditional_options' (@($describe.data.request_options.options).Count -eq 0)
            }
        }

        foreach ($spec in $specs) {
            if ($spec.LocalDenial) {
                $argsForCall = @('call', $spec.Id, '--json', $spec.Request)
                $denial = Invoke-CliStep 'call' $argsForCall $spec.Id -Mp -Outcome rejected_locally -ExitCode 3
                Assert-Server $denial
                Assert-Operation $denial.data.operation $spec
                Test-Check 'mutation_refused_locally' ($state.current.disposition -ceq 'not-started' -and
                    $denial.execution.request_sent -eq $false -and $null -eq $state.current.mp_code -and
                    $denial.failure.source -ceq 'cli' -and $denial.failure.diagnostic_code -ceq 'operation-tier-not-served')
                continue
            }
            if ($spec.ServerDenial) {
                $toolArgs = @{ operation_id = $spec.Id; request = ($spec.Request | ConvertFrom-Json -AsHashtable) }
                $denial = Invoke-SmokeTool 'briosa_query' $toolArgs $spec.Id -Mp -Outcome not_started
                Assert-Server $denial $spec.Method 'PERMISSION_DENIED'
                Assert-Operation $denial.data.operation $spec
                Test-Check 'dialog_refused_before_dispatch' ($state.current.disposition -ceq 'not-started' -and
                    $denial.execution.request_sent -eq $true -and $denial.execution.caller_restriction -ceq $restriction -and
                    $denial.execution.disposition_source -ceq 'operation_error' -and
                    $null -eq $state.current.mp_code -and $denial.failure.source -ceq 'server' -and
                    $denial.failure.kind -ceq 'OPERATION_FAILURE_KIND_POLICY_DENIED' -and
                    $denial.failure.policy_denial.request_option_field -ceq 'show_results_dialog')
                if ($spec.Option.admission -ceq 'OPERATION_ADMISSION_ADMITTED') {
                    Test-Check 'caller_restriction_denied_dialog' ($denial.failure.diagnostic_code -ceq 'caller-restriction-option-denied' -and
                        $denial.failure.policy_denial.rule -ceq 'POLICY_DENIAL_RULE_CALLER_FLAG' -and
                        $denial.failure.policy_denial.caller_denied_flag -ceq 'interactive_ui')
                } else {
                    Test-Check 'server_policy_denied_dialog' ($denial.failure.diagnostic_code -ceq 'operation-option-denied' -and
                        $denial.failure.policy_denial.rule -ceq $spec.Option.policy_denial.rule)
                }
                continue
            }

            $call = if ($spec.Surface -ceq 'CLI') {
                $argsForCall = @('call', $spec.Id, '--json', $spec.Request)
                if ($spec.Spill) { $argsForCall += @('--max-inline-bytes', '1') }
                Invoke-CliStep 'call' $argsForCall $spec.Id -Mp
            } else {
                Invoke-SmokeTool 'briosa_query' @{ operation_id = $spec.Id; request = ($spec.Request | ConvertFrom-Json -AsHashtable) } $spec.Id -Mp
            }
            $result = $call.data.result
            if ($spec.Spill) {
                Assert-Completed $call $spec 'file'
                $file = $call.data.result_file
                $path = [IO.Path]::GetFullPath($file.path)
                Assert-NoReparsePoint $resultsDirectory
                $files = @(Get-ChildItem -LiteralPath $resultsDirectory -Force)
                Test-Check 'spill_owned' ($null -eq $result -and $call.data.inline_cap_bytes -eq 1 -and
                    [IO.Path]::GetDirectoryName($path) -eq $resultsDirectory -and $files.Count -eq 1 -and
                    $files[0].FullName -eq $path -and -not $files[0].PSIsContainer -and
                    -not ($files[0].Attributes -band [IO.FileAttributes]::ReparsePoint) -and
                    $files[0].Name -cmatch '^[0-9]{8}T[0-9]{9}Z-utility_operations-get_active_units-[0-9a-f]+\.json$')
                $state.check = 'spill_integrity'
                $bytes = $OwnedProfile.ReadAndRemoveSpill($files[0].Name, $file.bytes, $file.sha256)
                Test-Check 'spill_integrity' ($bytes.Length -gt 1)
                $result = ConvertFrom-Json -AsHashtable -InputObject ([Text.UTF8Encoding]::new($false, $true).GetString($bytes))
            } else {
                Assert-Completed $call $spec
                Test-Check 'inline_result' ($null -ne $result -and $null -eq $call.data.result_file)
            }

            switch ($spec.Id) {
                'analysis_operations.get_number_of_collections' {
                    Test-Check 'collection_count_allows_index_zero' ($result.total_count -is [long] -and $result.total_count -gt 0)
                    $counts.collections = $result.total_count
                }
                'construction_operations.get_active_collection_name' {
                    $activeCollection = $result.currently_active_collection_name
                    Test-Check 'active_collection_present' (-not [string]::IsNullOrWhiteSpace($activeCollection))
                }
                'utility_operations.get_active_units' {
                    Test-Check 'units_present' (-not [string]::IsNullOrWhiteSpace($result.length) -and
                        -not [string]::IsNullOrWhiteSpace($result.angular) -and -not [string]::IsNullOrWhiteSpace($result.temperature))
                }
                'analysis_operations.get_ith_collection_name' {
                    Test-Check 'collection_zero_present' (-not [string]::IsNullOrWhiteSpace($result.resultant_name))
                    if ($counts.collections -eq 1) {
                        Test-Check 'sole_collection_matches_active' ($result.resultant_name -ceq $activeCollection)
                    }
                }
                'utility_operations.get_working_frame_properties' {
                    Test-Check 'working_frame_present' (-not [string]::IsNullOrWhiteSpace($result.frame_name) -and
                        -not [string]::IsNullOrWhiteSpace($result.collection_name) -and
                        -not [string]::IsNullOrWhiteSpace($result.working_frame.object_name) -and
                        $result.working_frame.object_type -cmatch '^OBJECT_TYPE_[A-Z0-9_]+$')
                }
                'reporting_operations.get_defined_report_tags' {
                    $tags = $result.defined_tags
                    Test-Check 'report_tags_are_a_list' ($tags -is [array] -and
                        @($tags | Where-Object { $_ -isnot [string] }).Count -eq 0)
                    $counts.report_tags = $tags.Count
                }
            }
        }
        $state.check = 'mcp_shutdown'
        $state.mcp.StandardInput.Close()
        if ($state.mcp.WaitForExit(10000)) { $evidence.mcp_process_exit_code = $state.mcp.ExitCode }
        Test-Check 'mcp_clean_exit' ($null -ne $evidence.mcp_process_exit_code -and $evidence.mcp_process_exit_code -eq 0 -and
            $null -eq $state.mcp.StandardOutput.ReadLineAsync().WaitAsync([TimeSpan]::FromSeconds(2)).GetAwaiter().GetResult())
        $null = $mcpErrors.WaitAsync([TimeSpan]::FromSeconds(2)).GetAwaiter().GetResult()
        $evidence.passed = $true
    }
    catch {
        $evidence.failed_check = $state.check
        $last = $state.current
        if ($null -eq $last) { throw "Not started. CLI smoke stopped at '$($state.check)'." }
        throw "CLI smoke stopped at step $($last.step) ($($last.surface) $($last.command)), check '$($state.check)'. MP disposition $($last.disposition). No request was retried."
    }
    finally {
        $wasSuccessful = $evidence.passed
        $cleanupFailure = $null
        try {
            if ($null -ne $state.mcp) { Stop-SmokeChild $state.mcp }
        }
        catch { $cleanupFailure = 'mcp_cleanup' }
        if ($null -ne $realResultsBefore) {
            $unchanged = $false
            try {
                Assert-NoReparsePoint $realResultsPath
                $unchanged = (Get-ResultsSnapshot $realResultsPath) -ceq $realResultsBefore
            }
            catch { }
            $checks.Add([ordered]@{ step = $null; name = 'real_results_unchanged'; passed = $unchanged })
            if (-not $unchanged) { $cleanupFailure = 'real_results_unchanged' }
        }
        $profileRemoved = $OwnedProfile.TryRemove()
        $checks.Add([ordered]@{ step = $null; name = 'disposable_profile_removed'; passed = $profileRemoved })
        if (-not $profileRemoved -and -not $cleanupFailure) { $cleanupFailure = 'disposable_profile_removed' }
        if ($cleanupFailure -and $wasSuccessful) {
            $evidence.failed_check = $cleanupFailure
            $evidence.passed = $false
        }
        if ($null -ne $record) {
            try {
                $json = $evidence | ConvertTo-Json -Depth 12
                $record.Write([Text.Encoding]::UTF8.GetBytes($json + [Environment]::NewLine))
            }
            finally { $record.Dispose() }
        }
        if ($cleanupFailure -and $wasSuccessful) {
            throw "All expected responses arrived. CLI smoke failed its '$cleanupFailure' check. No request was retried."
        }
    }
    Write-Host "CLI smoke passed ($Mode), $($calls.Count) steps. Evidence file $recordName"
}
