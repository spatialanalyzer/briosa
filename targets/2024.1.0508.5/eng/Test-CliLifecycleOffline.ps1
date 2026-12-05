[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Set-StrictMode -Off
. (Join-Path $PSScriptRoot 'Invoke-CliSmoke.ps1')
. (Join-Path $PSScriptRoot 'Invoke-CliLifecycle.ps1')

$entry = Join-Path $PSScriptRoot 'Test-LicensedCliLifecycle.ps1'
$count = 0
function Assert-Rejected([scriptblock]$Action, [string]$Message) {
    try { & $Action }
    catch {
        if ($_.Exception.Message.StartsWith($Message, [StringComparison]::Ordinal)) { return }
        throw
    }
    throw "Expected a refusal starting with '$Message'."
}

Assert-Rejected { & $entry } 'Not started. Pass -ConfirmLicensedSpatialAnalyzerTest'
$count++
# Exercise the real guard in isolation, without the licensed confirmation switch.
$tokens = $null
$parseErrors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile($entry, [ref]$tokens, [ref]$parseErrors)
if ($parseErrors.Count -ne 0) { throw 'The licensed entry point did not parse.' }
$guard = $ast.Find({ param($Node) $Node -is [Management.Automation.Language.FunctionDefinitionAst] -and
    $Node.Name -ceq 'Assert-CliLifecycleReviewedCheckout' }, $false)
. ([scriptblock]::Create($guard.Extent.Text))
$headCommit = git -C $PSScriptRoot rev-parse HEAD
if ($LASTEXITCODE -ne 0 -or -not $headCommit) { throw 'Could not read fixture HEAD.' }
Assert-Rejected { Assert-CliLifecycleReviewedCheckout ('0' * 40) $PSScriptRoot } 'Not started. Checkout HEAD must equal'
$count++
Assert-CliLifecycleReviewedCheckout $headCommit $PSScriptRoot
$count++

$endpoint = 'http://127.0.0.1:1'
$targetRoot = Split-Path -Parent $PSScriptRoot
$scratch = Join-Path $targetRoot "artifacts/cli-lifecycle-$([guid]::NewGuid().ToString('N'))"
$null = [IO.Directory]::CreateDirectory($scratch)

# PowerShell must reach the authorization guard before parsing an endpoint.
$stderr = Join-Path $scratch 'endpoint-stderr.txt'
$marker = 'synthetic-credential-marker'
$startInfo = [Diagnostics.ProcessStartInfo]::new((Join-Path $PSHOME 'pwsh.exe'))
$startInfo.UseShellExecute = $false
$startInfo.RedirectStandardError = $true
foreach ($arg in @('-NoProfile', '-NonInteractive', '-File', $entry, '-ServerAddress', "http://test:${marker}@[broken:321")) {
    $startInfo.ArgumentList.Add($arg)
}
$child = [Diagnostics.Process]::Start($startInfo)
try {
    $errors = $child.StandardError.ReadToEndAsync()
    if (-not $child.WaitForExit(10000)) {
        $null = Stop-OwnedCliLifecycleProcess $child
        throw 'Inert authorization check timed out.'
    }
    $captured = $errors.GetAwaiter().GetResult()
    [IO.File]::WriteAllText($stderr, $captured)
    if ($child.ExitCode -eq 0 -or -not $captured.Contains('Not started. Pass -ConfirmLicensedSpatialAnalyzerTest') -or
        $captured.Contains($marker, [StringComparison]::Ordinal)) {
        throw 'Entry point leaked its synthetic endpoint or failed to reach the guard.'
    }
}
finally { $child.Dispose() }
$count++

# Copy the real entry with only its external effects stubbed. Retain the
# top-level invocation and the runner's actual CLI, midpoint and MCP call sites.
$runner = $ast.Find({ param($Node) $Node -is [Management.Automation.Language.FunctionDefinitionAst] -and
    $Node.Name -ceq 'Invoke-LicensedCliLifecycle' }, $false)
$reportFailure = [scriptblock]::Create(($runner.Body.EndBlock.Statements | Where-Object {
    $_ -is [Management.Automation.Language.IfStatementAst] -and $_.Clauses[0].Item1.Extent.Text -ceq '$failure'
}).Extent.Text)
$consoleReader = $ast.Find({ param($Node) $Node -is [Management.Automation.Language.FunctionDefinitionAst] -and
    $Node.Name -ceq 'Get-CliLifecycleConsoleObservation' }, $false)
$phasesCall = $runner.Body.Find({ param($Node) $Node -is [Management.Automation.Language.CommandAst] -and
    $Node.GetCommandName() -ceq 'Invoke-CliLifecycleConfirmedPhases' }, $false)
if (-not $consoleReader -or -not $phasesCall) { throw 'Missing the production authorization call sites.' }
$fakeRunner = @'
function Invoke-LicensedCliLifecycle($Run, $PackageDirectory, $Endpoint, $EvidenceDirectory, $ScriptCommit) {
    $dispatch.run = $Run
    $phase = @{}; $scenario = @{}
    $confirmations = {}; $wire = @{}; $evidence = @{}; $progress = {}
    function Invoke-CliLifecycleScenario([string]$Surface, [switch]$ObserveOnly) {
        if ($ObserveOnly) { $dispatch.midpoint++ }
        elseif ($Surface -ceq 'CLI') { $dispatch.cli++ }
        else { $dispatch.mcp++ }
    }
    function Start-CliLifecycleMcp($Wire, $Evidence, $Progress) { $dispatch.mcp_starts++ }
    function Read-Host([string]$Prompt) { $dispatch.read++; $case.answer }
    __PHASES__
}
'@.Replace('__PHASES__', $phasesCall.Extent.Text)
# Replace only the environment observations. The production mapping, defaults
# and console policy still decide whether Read-Host is called.
$fakeConsoleReader = $consoleReader.Extent.Text.
    Replace('[Console]::IsInputRedirected', '[bool]$case.redirected').
    Replace('[Environment]::UserInteractive', '$true').
    Replace('$Host.Name', "'ConsoleHost'").
    Replace('[Environment]::GetCommandLineArgs()', '$case.switches').
    Replace('[Console]::KeyAvailable', '[bool]$case.buffered')
$source = [IO.File]::ReadAllText($entry)
$source = $source.Replace($runner.Extent.Text, $fakeRunner).
    Replace($consoleReader.Extent.Text, $fakeConsoleReader).
    Replace($guard.Extent.Text, 'function Assert-CliLifecycleReviewedCheckout($Commit, $Root) {}')
$fakeEntry = Join-Path $scratch 'Test-LicensedCliLifecycle.ps1'
[IO.File]::WriteAllText($fakeEntry, $source)
foreach ($file in @('Invoke-CliSmoke.ps1', 'Invoke-CliLifecycle.ps1')) {
    [IO.File]::WriteAllText((Join-Path $scratch $file), '# Inert import for the fake entry point.')
}
$withheld = 'MCP confirmation was withheld.'
foreach ($case in @(
    @{ noLicensed = $true; answer = 'CONFIRM'; error = 'Not started. Pass -ConfirmLicensedSpatialAnalyzerTest'; cli = 0; run = 'A' },
    @{ noStation = $true; answer = 'CONFIRM'; error = 'Not started. Review the four station preconditions'; cli = 0; run = 'A' },
    @{ run = ('A' + [char]0x200B); error = 'Not started. Provide -Run'; cli = 0 },
    @{ run = 'A'; answer = $null; read = 1; error = $withheld; cli = 1 },
    @{ run = 'A'; answer = 'wrong'; read = 1; error = $withheld; cli = 1 },
    @{ run = 'A'; answer = ('CON' + [char]0x200B + 'FIRM'); read = 1; error = $withheld; cli = 1 },
    @{ run = 'A'; answer = ('CON' + [char]0x00AD + 'FIRM'); read = 1; error = $withheld; cli = 1 },
    @{ run = 'A'; answer = 'CONFIRM'; redirected = $true; error = $withheld; cli = 1 },
    @{ run = 'A'; answer = 'CONFIRM'; buffered = $true; error = $withheld; cli = 1 },
    @{ run = 'A'; answer = 'CONFIRM'; switches = @('-NoProfile', '-NonI'); error = $withheld; cli = 1 },
    @{ run = 'A'; answer = 'CONFIRM'; read = 1; cli = 1; mcp = 1 },
    @{ run = 'B'; switches = @('-NonInteractive'); cli = 1 }
)) {
    $dispatch = @{ cli = 0; mcp = 0; mcp_starts = 0; midpoint = 0; read = 0 }
    $invoke = @{
        Run = $case.run; PackageDirectory = $scratch; EvidenceDirectory = $scratch; ServerAddress = $endpoint
        ScriptCommit = $headCommit; ConfirmLicensedSpatialAnalyzerTest = -not $case.noLicensed
        ConfirmStationPreconditions = -not $case.noStation
    }
    $orchestrate = { & $fakeEntry @invoke 6>$null }
    if ($case.error) { Assert-Rejected $orchestrate $case.error }
    else { & $orchestrate }
    if ($dispatch.cli -ne $case.cli -or $dispatch.mcp -ne [int]$case.mcp -or
        $dispatch.mcp_starts -ne [int]$case.mcp -or $dispatch.midpoint -ne [int]$case.mcp -or
        $dispatch.read -ne [int]$case.read -or ($case.cli -and -not (Test-CliSmokeEqual $dispatch.run $case.run))) {
        throw 'The fake entry point crossed an authorization boundary.'
    }
    $count++
}

$packageFixture = Join-Path $scratch 'package'
$null = [IO.Directory]::CreateDirectory((Join-Path $packageFixture 'desktop'))
$manifestFixture = [ordered]@{
    spatialAnalyzerTarget = '2024.1.0508.5'; runtimeIdentifier = 'win-x64'; protocolPackage = 'briosa'
    briosaVersion = '0.12.0'; sourceRevision = 'a' * 40; interopFingerprint = 'sha256:' + ('b' * 64)
}
$fixtureFiles = @('Briosa.Cli.exe', 'Briosa.Server.exe', 'Briosa.Cli.dll', 'desktop/vendor.dll')
foreach ($file in $fixtureFiles) { [IO.File]::WriteAllText((Join-Path $packageFixture $file), 'inert fixture') }
function Write-FixturePackageManifest {
    [IO.File]::WriteAllText((Join-Path $packageFixture 'manifest.json'), ($manifestFixture | ConvertTo-Json))
    $signed = foreach ($file in ($fixtureFiles + 'manifest.json')) {
        "$((Get-FileHash -LiteralPath (Join-Path $packageFixture $file)).Hash)  $file"
    }
    [IO.File]::WriteAllLines((Join-Path $packageFixture 'files.sha256'), [string[]]$signed)
}
Write-FixturePackageManifest
$null = Read-CliLifecyclePackage $packageFixture ([semver]'0.12.0')
$count++
$checksums = Join-Path $packageFixture 'files.sha256'
$list = [IO.File]::ReadAllText($checksums)
[IO.File]::WriteAllText($checksums, $list.Replace('Briosa.Cli.exe', 'briosa.cli.exe'))
Assert-Rejected { Read-CliLifecyclePackage $packageFixture } 'A package file is missing from the checksum list.'
$count++
[IO.File]::WriteAllText($checksums, $list)
$originalCli = Join-Path $packageFixture 'Briosa.Cli.exe'
$impostorCli = Join-Path $packageFixture ('Briosa.Cli' + [char]0x200B + '.exe')
[IO.File]::Move($originalCli, $impostorCli)
[IO.File]::WriteAllText($checksums, $list.Replace('Briosa.Cli.exe', [IO.Path]::GetFileName($impostorCli)))
Assert-Rejected { Read-CliLifecyclePackage $packageFixture } 'A required package file is unavailable.'
$count++
[IO.File]::Move($impostorCli, $originalCli)
$impostorChecksum = Join-Path $packageFixture ('files' + [char]0x200B + '.sha256')
[IO.File]::Move($checksums, $impostorChecksum)
Assert-Rejected { Read-CliLifecyclePackage $packageFixture } 'The package checksum file is unavailable.'
$count++
[IO.File]::Move($impostorChecksum, $checksums)
[IO.File]::WriteAllText($impostorChecksum, 'unlisted')
Assert-Rejected { Read-CliLifecyclePackage $packageFixture } 'A package file is missing from the checksum list.'
[IO.File]::Delete($impostorChecksum)
$count++
$managed = Join-Path $packageFixture 'Briosa.Cli.dll'
[IO.File]::WriteAllText($managed, 'different')
Assert-Rejected { Read-CliLifecyclePackage $packageFixture } 'Package file checksum did not match.'
[IO.File]::WriteAllText($managed, 'inert fixture')
$count++
$unexpected = Join-Path $packageFixture 'desktop/extra.dll'
[IO.File]::WriteAllText($unexpected, 'unlisted')
Assert-Rejected { Read-CliLifecyclePackage $packageFixture } 'A package file is missing from the checksum list.'
[IO.File]::Delete($unexpected)
$count++
$manifestFixture.briosaVersion = '0.12.0-rc.1'
Write-FixturePackageManifest
Assert-Rejected { Read-CliLifecyclePackage $packageFixture ([semver]'0.12.0') } 'Package predates the connected version probe.'
$count++
$manifestFixture.briosaVersion = '0.12.0+review-station.203.0.113.7'
Write-FixturePackageManifest
$attributed = Read-CliLifecyclePackage $packageFixture ([semver]'0.12.0')
$published = Get-CliLifecyclePublishedPackage $attributed.identity
if ($published.briosa_version -cne '0.12.0' -or
    $published.source_revision -cne $manifestFixture.sourceRevision -or -not $attributed.files['files.sha256'].sha256) {
    throw 'Package publication retained metadata or lost attribution.'
}
$count++

$profileFixture = Join-Path $scratch 'profile/AppData/Local'
$null = [IO.Directory]::CreateDirectory($profileFixture)
$processFixture = Join-Path $scratch 'child.ps1'
[IO.File]::WriteAllText($processFixture, @'
param([string]$Marker)
Start-Sleep -Seconds 3
[IO.File]::WriteAllText($Marker, 'child survived')
'@)
$markers = @()
foreach ($mode in @('CLI', 'MCP')) {
    $marker = Join-Path $scratch "$mode-marker"
    $markers += $marker
    $info = New-CliLifecycleStartInfo (Join-Path $PSHOME 'pwsh.exe') @('-NoProfile', '-NonInteractive', '-File', $processFixture, $marker) $profileFixture
    $info.Environment['TEMP'] = $scratch
    $info.Environment['TMP'] = $scratch
    $info.Environment['APPDATA'] = Join-Path $scratch 'profile/AppData/Roaming'
    if ($mode -ceq 'CLI') {
        $caught = $null
        try { $null = Invoke-CliLifecycleProcess $info 1 }
        catch { $caught = $_.Exception }
        if ($caught -isnot [TimeoutException] -or $null -eq $caught.Data['duration_to_abandonment'] -or
            $caught.Data['client_exit_unconfirmed']) { throw 'One-shot client abandonment was not confirmed.' }
    }
    else {
        $info.RedirectStandardInput = $true
        $child = [Diagnostics.Process]::Start($info)
        $wire = @{ mcp = $child; mcp_errors = $child.StandardError.BaseStream.CopyToAsync([IO.Stream]::Null) }
        Assert-Rejected { Stop-CliLifecycleMcp $wire 1 } 'MCP did not exit after stdin closed.'
        if ($wire.mcp -or $wire.client_exit_unconfirmed -or $null -eq $wire.mcp_exit_code) {
            throw 'MCP client abandonment was not confirmed.'
        }
    }
    $count++
}
Start-Sleep -Seconds 4
if (@($markers | Where-Object { Test-Path -LiteralPath $_ }).Count -gt 0) {
    throw 'A timed-out fake child continued after handoff.'
}

$package = [ordered]@{
    briosa_version = '0.12.0-fixture'; source_revision = 'a' * 40
    interop_fingerprint = 'sha256:' + ('b' * 64); spatial_analyzer_target = '2024.1.0508.5'
}
$unsafe = 'private/raw-job-text'
$transport = {
    param($Surface, $Spec, $Arguments, $Id)
    $rpc = $Spec.rpc
    $fixture.dispatches.Add(@{ step = $Id; command = $Spec.command; surface = $Surface; arguments = $Arguments.Count })
    if ($rpc) { $fixture.changes.Add($rpc) }
    if ($fixture.compoundProcessFault -and $rpc -ceq 'ConnectToSpatialAnalyzer') {
        $info = New-CliLifecycleStartInfo (Join-Path $scratch 'inert-cli.exe') @('lifecycle', 'connect-to-spatial-analyzer') $profileFixture
        try {
            Invoke-CliLifecycleProcess $info 1 -StartProcess {
                $fake = [Diagnostics.Process]::new()
                $fake | Add-Member -Force NoteProperty StandardOutput ([IO.StreamReader]::new([IO.MemoryStream]::new()))
                $fake | Add-Member -Force NoteProperty StandardError ([IO.StreamReader]::new([IO.MemoryStream]::new()))
                $fake | Add-Member -Force NoteProperty HasExited $false
                $fake | Add-Member -Force ScriptMethod Kill { throw [InvalidOperationException]::new() }
                $fake | Add-Member -Force ScriptMethod WaitForExit { param($ms) $ms -eq 5000 -and $fixture.confirmedExit }
                $fake | Add-Member -Force ScriptMethod Dispose { throw [IO.IOException]::new() }
                $fake
            }
        }
        finally {
            # Simulate a later disposal fault that leaves no exception metadata.
            throw [IO.IOException]::new()
        }
    }
    $facts = $null
    $exitCode = 0
    $outcome = 'succeeded'
    $failure = $null
    $methodStatus = 'OK'
    $stateSource = if ($rpc) { 'response' } else { 'read' }
    if ($rpc) {
        $facts = @{ rpc = $rpc; request_sent = $true; acceptance = 'accepted'; completion = 'ended'
            effect = 'reached'; evidence = 'response'; deadline_milliseconds = 5000 }
        switch -CaseSensitive ($rpc) {
            'LaunchSpatialAnalyzer' {
                if (-not [object]::Equals($Arguments.start_minimized, $true)) { throw 'Fixture expected minimized.' }
                $fixture.app = 'RUNNING'; $fixture.owner = 'SERVER_LAUNCHED'; $fixture.appGeneration = 72
            }
            'StartSpatialAnalyzerSdk' {
                $fixture.sdk = 'RUNNING'
                $fixture.sdkGeneration = if ($fixture.wrongStart) { 20 } else { 19 }
            }
            'ConnectToSpatialAnalyzer' {
                if ($Arguments.expected_sdk_generation -ne 19) { throw 'Fixture expected SDK generation.' }
                if ($fixture.readyWrongOwner) { $fixture.owner = 'EXTERNAL' }
                if ($fixture.failConnect) {
                    if ($fixture.replaceSdk) { $fixture.sdkGeneration = 20 }
                    if ($fixture.externalApp) { $fixture.owner = 'EXTERNAL' }
                    if ($fixture.replaceApp) { $fixture.appGeneration = 73 }
                } elseif (-not $fixture.unsentConnect) { $fixture.sdk = 'READY' }
            }
            'StopSpatialAnalyzerSdk' {
                if ($Arguments.expected_sdk_generation -ne 19) { throw 'Fixture expected SDK generation.' }
                if (-not $fixture.leaveSdk) { $fixture.sdk = 'STOPPED'; $fixture.sdkGeneration = $null }
                if ($fixture.replaceAppAfterStop) { $fixture.appGeneration = 73 }
            }
            'CloseOwnedSpatialAnalyzer' {
                if ($Arguments.expected_application_generation -ne 72) { throw 'Fixture expected application generation.' }
                if ($fixture.closeObservedExit) { $fixture.app = 'EXITED'; $fixture.owner = 'NONE' }
                elseif (-not $fixture.leaveApp) { $fixture.app = 'NOT_RUNNING'; $fixture.owner = 'NONE'; $fixture.appGeneration = $null }
            }
        }
        if ($rpc -ceq $fixture.uncertainRpc) {
            $exitCode = $fixture.uncertainCode
            $outcome = if ($exitCode -eq 15) { 'lifecycle_continuing' } else { 'lifecycle_outcome_unknown' }
            $facts.acceptance = if ($exitCode -eq 15) { 'accepted' } else { 'unknown' }
            $facts.completion = if ($fixture.timeout) { 'server_stopped_waiting' }
            elseif ($exitCode -eq 15) { 'continuing' }
            else { 'unknown' }
            $facts.effect = 'unknown'
            $facts.evidence = if ($fixture.contradiction) { 'response' } else { 'lifecycle_error' }
            $stateSource = $facts.evidence
            $methodStatus = if ($fixture.timeout) { 'DEADLINE_EXCEEDED' } elseif ($fixture.contradiction) { 'OK' } else { 'CANCELLED' }
            $failure = @{
                source = if ($fixture.contradiction) { 'cli' } else { 'server' }
                diagnostic_code = if ($fixture.diagnostic) { $fixture.diagnostic } else { $unsafe }
                message = $unsafe
            }
        }
        elseif (($rpc -ceq 'ConnectToSpatialAnalyzer' -and $fixture.failConnect) -or
            ($rpc -ceq 'StopSpatialAnalyzerSdk' -and $fixture.failStop) -or
            ($rpc -ceq 'CloseOwnedSpatialAnalyzer' -and $fixture.failClose)) {
            $exitCode = 14; $outcome = 'lifecycle_failed'; $facts.effect = 'not_reached'; $facts.evidence = 'lifecycle_error'
            $stateSource = $facts.evidence
            $failure = @{ source = 'server'; message = $unsafe }
            $facts.recovery_guidance = 'LIFECYCLE_RECOVERY_GUIDANCE_REFRESH_STATE'
            switch -CaseSensitive ($rpc) {
                'ConnectToSpatialAnalyzer' {
                    $methodStatus = 'UNAVAILABLE'
                    $failure.diagnostic_code = 'sdk-connection-not-ready'
                    $facts.failure_kind = 'SPATIAL_ANALYZER_SDK_LIFECYCLE_FAILURE_KIND_SDK_CONNECTION_FAILED'
                    $facts.recovery_guidance = 'LIFECYCLE_RECOVERY_GUIDANCE_RETRY_AFTER_STATE_CHANGE'
                }
                'StopSpatialAnalyzerSdk' {
                    $methodStatus = 'DEADLINE_EXCEEDED'
                    $failure.diagnostic_code = 'worker-stop-ack-timeout'
                    $facts.failure_kind = 'SPATIAL_ANALYZER_SDK_LIFECYCLE_FAILURE_KIND_TIMEOUT'
                }
                'CloseOwnedSpatialAnalyzer' {
                    $methodStatus = 'FAILED_PRECONDITION'
                    $failure.diagnostic_code = 'spatial-analyzer-close-not-accepted'
                    $facts.failure_kind = 'SPATIAL_ANALYZER_LIFECYCLE_FAILURE_KIND_STATE_CONFLICT'
                }
            }
            if ($rpc -ceq 'CloseOwnedSpatialAnalyzer' -and $fixture.closeObservedExit) {
                $methodStatus = 'DEADLINE_EXCEEDED'
                $failure.diagnostic_code = 'spatial-analyzer-shutdown-timeout'
                $facts.failure_kind = 'SPATIAL_ANALYZER_LIFECYCLE_FAILURE_KIND_TIMEOUT'
                $facts.effect = 'reached'
            }
            if ($rpc -ceq 'StopSpatialAnalyzerSdk' -and -not $fixture.leaveSdk) { $facts.effect = 'reached' }
            if ($rpc -ceq 'ConnectToSpatialAnalyzer' -and $fixture.refusal) {
                $exitCode = 13; $outcome = 'lifecycle_refused'
                $facts.acceptance = 'not_accepted'; $facts.completion = $null
                $facts.effect = if ($fixture.falseRefusal) { 'not_reached' } else { 'invented' }
                $failure.diagnostic_code = 'sdk-lifecycle-caller-stopped-waiting'
            }
            if ($rpc -ceq 'ConnectToSpatialAnalyzer' -and $fixture.wrongFailureKind) {
                $facts.failure_kind = 'SPATIAL_ANALYZER_SDK_LIFECYCLE_FAILURE_KIND_SDK_STOP_FAILED'
            }
        }
    }
    elseif ($Spec.command -ceq 'lifecycle status' -and $fixture.rejectedRead) {
        $exitCode = 3
        $outcome = 'rejected_locally'
        $failure = @{ source = 'cli'; diagnostic_code = 'lifecycle-state-not-understood' }
    }
    $statusRead = $Spec.command -ceq 'lifecycle status'
    if ($statusRead -and $fixture.externalStop -and $fixture.changes.Contains('StartSpatialAnalyzerSdk')) {
        $fixture.sdk = 'STOPPED'
        $fixture.sdkGeneration = $null
    }
    $ready = $fixture.sdk -ceq 'READY'
    if ($ready -and $statusRead -and $fixture.replaceBeforeCall) { $fixture.appGeneration = 71 }
    $contradict = ($statusRead -and $fixture.contradictInitial -and $fixture.changes.Count -eq 0) -or
        ($rpc -ceq 'StopSpatialAnalyzerSdk' -and $fixture.contradictStopReply) -or
        ($statusRead -and $fixture.contradictAfterStop -and $fixture.changes.Contains('StopSpatialAnalyzerSdk')) -or
        ($statusRead -and $fixture.contradictHandoff -and $fixture.changes.Contains('ConnectToSpatialAnalyzer'))
    $sdkObserved = if ($contradict) { 'STOPPED' } else { $fixture.sdk }
    $connection = if ($ready -or $contradict -or ($rpc -ceq 'StartSpatialAnalyzerSdk' -and $fixture.wrongStart)) {
        'SPATIAL_ANALYZER_CONNECTION_STATE_CONNECTED'
    } else { 'SPATIAL_ANALYZER_CONNECTION_STATE_DISCONNECTED' }
    $identity = if ($fixture.attested -or ($fixture.attestedAfterStart -and $rpc -ceq 'StartSpatialAnalyzerSdk')) {
        @{ version = $package.spatial_analyzer_target; source = 'RUNTIME_IDENTITY_EVIDENCE_SOURCE_OPERATOR_ATTESTATION'; match_state = 'RUNTIME_IDENTITY_MATCH_STATE_EXACT_MATCH' }
    } elseif ($ready) {
        @{ version = $package.spatial_analyzer_target; source = 'RUNTIME_IDENTITY_EVIDENCE_SOURCE_RUNTIME_VERIFICATION'; match_state = 'RUNTIME_IDENTITY_MATCH_STATE_EXACT_MATCH' }
    } else {
        @{ source = 'RUNTIME_IDENTITY_EVIDENCE_SOURCE_UNAVAILABLE'; match_state = 'RUNTIME_IDENTITY_MATCH_STATE_UNAVAILABLE' }
    }
    $activated = if ($fixture.sdk -ceq 'STOPPED' -or ($ready -and $fixture.missingReadyIdentity) -or
        ($fixture.missingActivation -and $fixture.sdk -ceq 'RUNNING')) {
        @{ source = 'RUNTIME_IDENTITY_EVIDENCE_SOURCE_UNAVAILABLE'; match_state = 'RUNTIME_IDENTITY_MATCH_STATE_UNAVAILABLE' }
    } else {
        @{ version = $package.spatial_analyzer_target; source = 'RUNTIME_IDENTITY_EVIDENCE_SOURCE_RUNTIME_VERIFICATION'; match_state = 'RUNTIME_IDENTITY_MATCH_STATE_EXACT_MATCH' }
    }
    if ($fixture.activationMismatch -and $fixture.sdk -cne 'STOPPED') {
        $activated.version = '2026.1.0529.7'
        $activated.match_state = 'RUNTIME_IDENTITY_MATCH_STATE_MISMATCH'
    }
    if ($fixture.connectedMismatch -and $fixture.changes.Contains('ConnectToSpatialAnalyzer')) {
        $identity = @{ version = '2026.1.0529.7'; source = 'RUNTIME_IDENTITY_EVIDENCE_SOURCE_RUNTIME_VERIFICATION'
            match_state = 'RUNTIME_IDENTITY_MATCH_STATE_MISMATCH' }
    }
    $readiness = if ($ready) { 'SPATIAL_ANALYZER_EXECUTION_READINESS_STATE_EXECUTION_READY' }
        else { 'SPATIAL_ANALYZER_EXECUTION_READINESS_STATE_UNVERIFIED' }
    $server = [ordered]@{}
    foreach ($key in $package.Keys) { $server[$key] = $package[$key] }
    $server.verified = $true; $server.execution_supported = $true; $server.protocol_package = 'briosa'
    if ($fixture.otherServer) { $server.source_revision = 'c' * 40 }
    $envelope = @{
        envelope_version = 1; command = $Spec.command; outcome = $outcome; exit_code = $exitCode
        endpoint = $endpoint; server = $server; transport = @{ method = $Spec.method; status = $methodStatus }; failure = $failure
        data = @{
            lifecycle_version = 1; request = $facts; raw_path = $unsafe
            state_source = $stateSource
            server_info_read = if ($rpc -and $exitCode -ne 15) { 'after_request' } else { 'before_request' }
            server_info = @{ ready_for_mp = $ready; connected_spatial_analyzer_identity = $identity; version = @{}
                worker_state = if ($fixture.sdk -ceq 'STOPPED') { 'WORKER_RUNTIME_STATE_STOPPED' } else { 'WORKER_RUNTIME_STATE_READY' }
                activated_sdk_identity = $activated; spatial_analyzer_connection_state = $connection
                spatial_analyzer_execution_readiness_state = $readiness }
            sdk_state = @{
                sdk_state = "SPATIAL_ANALYZER_SDK_STATE_$sdkObserved"
                sdk_generation = if (-not $contradict) { $fixture.sdkGeneration }
                application_generation = if ($ready -and -not $fixture.noAssociation) {
                    if ($fixture.wrongAssociation -and $rpc) { 71 } else { $fixture.appGeneration }
                }
                ready_for_mp = $ready
                state_revision = if ($fixture.invalidRevision) { $fixture.invalidRevision } else { '2' }
                connection_state = $connection
                recovery_state = 'SPATIAL_ANALYZER_SDK_RECOVERY_STATE_NOT_REQUIRED'
                execution_readiness_state = $readiness
            }
            spatial_analyzer_state = @{
                application_state = "SPATIAL_ANALYZER_APPLICATION_STATE_$($fixture.app)"; ownership = "SPATIAL_ANALYZER_OWNERSHIP_$($fixture.owner)"
                application_generation = $fixture.appGeneration; state_revision = '3'
                diagnostic_code = if ($fixture.unconfirmed) { 'external-spatial-analyzer-unconfirmed' }
                elseif ($fixture.app -ceq 'EXITED' -and $fixture.changes.Count -eq 0) { 'external-spatial-analyzer-exited' }
                elseif ($fixture.app -ceq 'EXITED') { 'owned-spatial-analyzer-exited' }
                elseif ($fixture.app -ceq 'FAULTED') { 'spatial-analyzer-launch-failed' }
                elseif ($fixture.app -ceq 'NOT_RUNNING') { 'spatial-analyzer-not-running' }
                elseif ($fixture.owner -ceq 'EXTERNAL') { 'external-spatial-analyzer-running' }
            elseif ($rpc -ceq 'CloseOwnedSpatialAnalyzer' -and $fixture.failClose) { 'spatial-analyzer-close-not-accepted' }
                else { 'spatial-analyzer-running' }
            }
        }
    }
    foreach ($key in $server.Keys) { $envelope.data.server_info.version[$key] = $server[$key] }
    if ($rpc -eq 'LaunchSpatialAnalyzer' -or $rpc -eq 'CloseOwnedSpatialAnalyzer') { $envelope.data.sdk_state = $null }
    if ($rpc -eq 'StartSpatialAnalyzerSdk' -or $rpc -eq 'StopSpatialAnalyzerSdk') { $envelope.data.spatial_analyzer_state = $null }
    if ($fixture.legacyAttestation -and $rpc -eq 'StartSpatialAnalyzerSdk') {
        $envelope.data.server_info.connected_spatial_analyzer_version_state = 'CONNECTED_SPATIAL_ANALYZER_VERSION_STATE_OPERATOR_ATTESTED_MATCH'
    }
    if ($fixture.inconsistentLaunch -and $rpc -eq 'LaunchSpatialAnalyzer') {
        $envelope.data.server_info.ready_for_mp = $true
        $envelope.data.server_info.activated_sdk_identity = @{ version = $package.spatial_analyzer_target
            source = 'RUNTIME_IDENTITY_EVIDENCE_SOURCE_RUNTIME_VERIFICATION'; match_state = 'RUNTIME_IDENTITY_MATCH_STATE_EXACT_MATCH' }
        $envelope.data.server_info.connected_spatial_analyzer_identity = $envelope.data.server_info.activated_sdk_identity
        $envelope.data.server_info.worker_state = 'WORKER_RUNTIME_STATE_READY'
        $envelope.data.server_info.spatial_analyzer_connection_state = 'SPATIAL_ANALYZER_CONNECTION_STATE_CONNECTED'
        $envelope.data.server_info.spatial_analyzer_execution_readiness_state = 'SPATIAL_ANALYZER_EXECUTION_READINESS_STATE_EXECUTION_READY'
    }
    if ($fixture.otherDiscovery -and $rpc) { $envelope.data.server_info.version.source_revision = 'd' * 40 }
    if ($Spec.command -ceq 'ops describe') {
        $envelope.data.operation = @{
            operation_id = $Spec.operation_id; tier = 'read_only'; served_by_call = $true
            admission = if ($fixture.denyOperation) { 'OPERATION_ADMISSION_DENIED_PROFILE' } else { 'OPERATION_ADMISSION_ADMITTED' }
        }
    }
    if ($fixture.rejectedRead) { $envelope.data.spatial_analyzer_state = $null }
    if ($fixture.abandonedConnect -and $rpc -ceq 'ConnectToSpatialAnalyzer') {
        $abandoned = [TimeoutException]::new('Fake client abandoned.')
        $abandoned.Data['duration_to_abandonment'] = [long]123
        if ($fixture.clientUnconfirmed) { $abandoned.Data['client_exit_unconfirmed'] = $true }
        throw $abandoned
    }
    if ($rpc -ceq 'CloseOwnedSpatialAnalyzer' -and $fixture.wrongCloseEffect) {
        $envelope.data.spatial_analyzer_state = @{ application_state = 'SPATIAL_ANALYZER_APPLICATION_STATE_RUNNING'
            ownership = 'SPATIAL_ANALYZER_OWNERSHIP_SERVER_LAUNCHED'; application_generation = 73
            state_revision = '5'; diagnostic_code = 'spatial-analyzer-running' }
    }
    if ($Spec.command -ceq 'call') {
        $fixture.mpCalls++
        $envelope.data.operation = @{ operation_id = $Spec.operation_id }
        $envelope.execution = @{ request_sent = $true; disposition = 'EXECUTION_DISPOSITION_COMPLETED'
            disposition_source = 'grpc_ok'; completion_evidence = 'available'
            caller_restriction = 'profile=read-only; deny=interactive_ui'
            mp_execution = @{ state = 'MP_EXECUTION_STATE_SUCCEEDED'; mp_result_code = 2 } }
        switch ($fixture.mpOutcome) {
            'partial_success' {
                $exitCode = 9
                $envelope.execution.mp_execution = @{ state = 'MP_EXECUTION_STATE_PARTIAL_SUCCESS'; mp_result_code = 4 }
            }
            'mp_failed' {
                $exitCode = 8
                $envelope.transport.status = 'FAILED_PRECONDITION'
                $envelope.failure = @{ source = 'server'; kind = 'OPERATION_FAILURE_KIND_MP_FAILURE'; diagnostic_code = 'mp-command-failed' }
                $envelope.execution.disposition_source = 'operation_error'
                $envelope.execution.mp_execution = @{ state = 'MP_EXECUTION_STATE_FAILED'; mp_result_code = 1 }
            }
            'not_started' {
                $exitCode = 6
                $envelope.transport.status = 'PERMISSION_DENIED'
                $envelope.failure = @{ source = 'server'; kind = 'OPERATION_FAILURE_KIND_POLICY_DENIED'; diagnostic_code = 'operation-policy-denied' }
                $envelope.execution.disposition_source = 'operation_error'
                $envelope.execution.disposition = 'EXECUTION_DISPOSITION_NOT_STARTED'
                $envelope.execution.worker_generation = 0
                $envelope.execution.mp_execution = $null
            }
            'outputs_incomplete' {
                $exitCode = 9
                $envelope.transport.status = 'DATA_LOSS'
                $envelope.failure = @{ source = 'server'; kind = 'OPERATION_FAILURE_KIND_OUTPUT_RETRIEVAL_FAILURE' }
                $envelope.execution.disposition_source = 'operation_error'
            }
            'output_write_failed' {
                $exitCode = 12
                $envelope.failure = @{ source = 'cli'; diagnostic_code = 'result-format-failed' }
            }
            'completion_evidence_unavailable' { $exitCode = 10 }
        }
        if ($fixture.mpOutcome) { $envelope.outcome = $fixture.mpOutcome; $envelope.exit_code = $exitCode }
        if ($fixture.wrongMpGeneration) { $envelope.execution.worker_generation = 20 }
    }
    if ($fixture.missingReply -and $rpc -ceq $fixture.uncertainRpc) { return }
    if ($statusRead -or $rpc) {
        $methods = @('/briosa.DiscoveryService/GetServerInfo', '/briosa.DiscoveryService/ListCapabilities')
        $sdkRead = '/briosa.SpatialAnalyzerSdkLifecycle/GetSpatialAnalyzerSdkState'
        if ($statusRead -or $Spec.method.StartsWith('/briosa.SpatialAnalyzerSdkLifecycle/', [StringComparison]::Ordinal)) {
            if ($rpc -eq 'ConnectToSpatialAnalyzer') { $methods += '/briosa.SpatialAnalyzerLifecycle/GetSpatialAnalyzerState' }
            $methods += $sdkRead
        }
        $methods += $Spec.method
        if ($rpc -and $exitCode -ne 15) { $methods += @($methods[0], $sdkRead) }
        $envelope.data.grpc_requests = @(
            foreach ($method in $methods) {
                @{ method = $method; status = if ($method -eq $Spec.method) { $methodStatus } else { 'OK' }
                    elapsed_milliseconds = 3.5 }
            }
        )
        if ($fixture.timingEdit -and $rpc -eq $fixture.timingRpc) {
            $change = $envelope.data.grpc_requests | Where-Object { $_.method -eq $Spec.method } | Select-Object -Last 1
            & $fixture.timingEdit $envelope $change
            $exitCode = $envelope.exit_code
        }
    }
    if ($fixture.replyEdit) {
        & $fixture.replyEdit $envelope $Spec
        $exitCode = $envelope.exit_code
    }
    if ($fixture.unreadableReply -and $rpc -ceq $fixture.uncertainRpc) {
        return @{ envelope = @($envelope); exit_code = $exitCode }
    }
    if ($Surface -ceq 'MCP') {
        $envelope.Remove('exit_code')
        $isError = $exitCode -in @(1, 2, 3, 4, 5, 6, 13)
        $envelope.mcp = @{ tool = $Spec.tool; is_error = $isError; do_not_retry = -not $isError -and $exitCode -ne 0
            session = @{ state = 'attached'; attachment_id = '0102030405060708' } }
        if ($fixture.mcpBoundary -and $Spec.tool -ceq $fixture.mcpBoundary) {
            $sink = [pscustomobject]@{ attempts = $fixture.stdinAttempts; journal = $journal; fault = [bool]$fixture.failMcpWrite }
            $sink | Add-Member ScriptMethod WriteLineAsync {
                param($Line)
                $request = ConvertFrom-CliSmokeJson $Line
                $pending = ConvertFrom-CliSmokeJson $this.journal[$this.journal.Count - 1]
                $this.attempts.Add(@{ id = $request.id; tool = $request.params.name; pending = $pending })
                if ($this.fault) { return [Threading.Tasks.Task]::FromException([IO.IOException]::new('Offline stdin write failed.')) }
                [Threading.Tasks.Task]::CompletedTask
            }
            $sink | Add-Member ScriptMethod FlushAsync { [Threading.Tasks.Task]::CompletedTask }
            $reply = @{ jsonrpc = '2.0'; id = $Id; result = @{ structuredContent = $envelope; isError = $isError } }
            $child = [Diagnostics.Process]::new()
            $child | Add-Member -Force NoteProperty StandardInput $sink
            $child | Add-Member -Force NoteProperty StandardOutput ([IO.StringReader]::new(($reply | ConvertTo-Json -Depth 16 -Compress)))
            $child | Add-Member -Force NoteProperty HasExited $true
            $child | Add-Member -Force NoteProperty ExitCode 0
            $child | Add-Member -Force ScriptMethod WaitForExit { param($Ms) $true }
            $wire = @{ mcp = $child }
            try { return (Invoke-CliLifecycleWire $wire $Surface $Spec $Arguments $Id) }
            finally { if ($wire.mcp) { $child.Dispose() } }
        }
        return @{ envelope = $envelope; is_error = $isError }
    }
    @{ envelope = $envelope; exit_code = $exitCode }
}

function Test-Scenario($Case) {
    $fixture = @{
        sdk = 'STOPPED'; app = 'NOT_RUNNING'; owner = 'NONE'; changes = [Collections.Generic.List[string]]::new()
        dispatches = [Collections.Generic.List[object]]::new()
    }
    foreach ($key in $Case.setup.Keys) { $fixture[$key] = $Case.setup[$key] }
    if ($fixture.mcpBoundary) { $fixture.stdinAttempts = [Collections.Generic.List[object]]::new() }
    if ($fixture.app -ceq 'RUNNING' -and -not $fixture.appGeneration) { $fixture.appGeneration = 70 }
    $evidence = New-CliLifecycleEvidence
    $journal = [Collections.Generic.List[string]]::new()
    $RunState = @{ external_generation = $Case.midpointPin }
    $scenario = @{
        Run = $Case.run; Surface = $(if ($Case.surface) { $Case.surface } else { 'CLI' })
        Endpoint = $endpoint; Package = $package; Evidence = $evidence; Transport = $transport
        RunState = $RunState
        Progress = {
            param($Row)
            if ($fixture.handoffProgress -and $evidence.failed_check -and
                (($null -eq $Row.duration_ms) -eq ($fixture.handoffProgress -ceq 'pending'))) {
                throw 'Offline handoff progress write failed.'
            }
            if ($fixture.failProgress -and $Row.command -ceq $fixture.failProgress -and
                (($null -ne $Row.duration_ms) -eq [bool]$fixture.failProgressAfterReply)) {
                throw 'Offline progress write failed.'
            }
            $journal.Add(($Row | ConvertTo-Json -Depth 10 -Compress))
        }
        AfterStart = { if ($fixture.rejectProof) { throw 'Offline worker proof unavailable.' } }
        EndMcp = { if ($fixture.failEndMcp) { throw 'Offline MCP shutdown failed.' } }
    }
    try { Invoke-CliLifecycleScenario @scenario }
    catch { if (-not $evidence.failed_check) { throw } }
    $record = $evidence | ConvertTo-Json -Depth 10 -Compress
    $last = $evidence.calls[$evidence.calls.Count - 1]
    $lastCommand = if ($Case.lastCommand) { $Case.lastCommand } else { 'lifecycle status' }
    if ($Case.check) {
        $afterFailure = @($fixture.dispatches | Where-Object { $_.step -gt $evidence.failed_step })
        if (@($afterFailure | Where-Object { $_.command -cne 'lifecycle status' -or $_.surface -cne 'CLI' -or $_.arguments -ne 0 }).Count) {
            throw "Offline case '$($Case.name)' dispatched a non-status command after failure."
        }
        $readCount = if ($Case.ContainsKey('handoffReads')) { $Case.handoffReads }
            elseif ($Case.changes -and -not $fixture.clientUnconfirmed -and $Case.check -ne 'progress_write') { 1 }
            else { 0 }
        if ($afterFailure.Count -ne $readCount -or $null -eq $evidence.handoff -or $evidence.handoff.changes_sent -ne 0 -or
            ($readCount -eq 1 -and $evidence.handoff.step -ne $afterFailure[0].step) -or
            ($readCount -eq 0 -and $null -ne $evidence.handoff.step)) {
            throw "Offline case '$($Case.name)' recorded a different handoff sequence."
        }
        $hasTrustedState = [bool]$scenario.RunState.station_observation
        if ($evidence.handoff.passed -ne $hasTrustedState -or
            ($hasTrustedState -and $readCount -ne 1) -or
            ($Case.ContainsKey('trustedState') -and $hasTrustedState -ne $Case.trustedState)) {
            throw "Offline case '$($Case.name)' recorded different observation confidence."
        }
        $operatorText = Get-CliLifecycleStationHandoffText $scenario.RunState
        if ($Case.stationText -and -not $operatorText.StartsWith($Case.stationText, [StringComparison]::Ordinal)) {
            throw "Offline case '$($Case.name)' reported a different station observation."
        }
        if (-not $hasTrustedState -and -not $operatorText.StartsWith(' Station state is unconfirmed.', [StringComparison]::Ordinal)) {
            throw "Offline case '$($Case.name)' reported an untrusted observation."
        }
    }
    $progressRows = 2 * $evidence.calls.Count
    if ($fixture.failProgress) { $progressRows -= if ($fixture.failProgressAfterReply) { 1 } else { 2 } }
    if ($fixture.handoffProgress) {
        $progressRows -= if ($fixture.handoffProgress -ceq 'pending') { 2 } else { 1 }
        $tempRecord = Join-Path $scratch "handoff-$($fixture.handoffProgress).tmp"
        $finalRecord = Join-Path $scratch "handoff-$($fixture.handoffProgress).json"
        $file = [IO.File]::Open($tempRecord, [IO.FileMode]::CreateNew)
        $ioFailed = Complete-CliLifecycleRecord $evidence $file $tempRecord $finalRecord $RunState $true $false
        if (-not $ioFailed -or -not [IO.File]::Exists($tempRecord) -or [IO.File]::Exists($finalRecord)) {
            throw "Offline case '$($Case.name)' published after a progress I/O fault."
        }
    }
    if ($evidence.failed_check -cne $Case.check -or ($fixture.changes -join ',') -cne $Case.changes -or
        $last.command -cne $lastCommand -or $journal.Count -ne $progressRows -or
        [int]$fixture.mpCalls -ne [int]$Case.mpCalls -or
        ($evidence.secondary_cleanup_diagnostic_codes -join ',') -cne $Case.secondary -or
        ($record + ($journal -join '')) -clike "*$unsafe*") {
        throw "Offline case '$($Case.name)' differed. Commands: $($fixture.changes -join ','). Failure: $($evidence.failed_check). Client disposal: $($evidence.secondary_cleanup_diagnostic_codes -join ',')."
    }
    if ($Case.reply) {
        $recorded = $evidence.calls[$evidence.failed_step - 1]
        foreach ($key in $Case.reply.Keys) {
            $actual = if ($key -cin @('completion', 'request_sent', 'acceptance', 'effect')) { $recorded.request[$key] }
                else { $recorded[$key] }
            if (-not [object]::Equals($actual, $Case.reply[$key])) {
                throw "Offline case '$($Case.name)' recorded a different $key."
            }
        }
    }
    if ($Case.ContainsKey('timingCount')) {
        $timings = $evidence.calls[0].grpc_requests
        if ($timings -isnot [object[]] -or $timings.Length -ne $Case.timingCount -or
            ($timings.Length -gt 0 -and $timings[0].elapsed_milliseconds -ne 3.5)) {
            throw "Offline case '$($Case.name)' recorded different request timings."
        }
    }
    if ($Case.ContainsKey('failedTimingCount') -and
        $evidence.calls[$evidence.failed_step - 1].grpc_requests.Count -ne $Case.failedTimingCount) {
        throw "Offline case '$($Case.name)' recorded different request timings in the failed row."
    }
    if ($Case.ContainsKey('stdinAttempts')) {
        $attempts = $fixture.stdinAttempts
        if ($attempts.Count -ne $Case.stdinAttempts -or ($attempts.Count -eq 1 -and
            ($attempts[0].id -ne $evidence.failed_step -or $attempts[0].pending.step -ne $evidence.failed_step -or
             $attempts[0].tool -cne $fixture.mcpBoundary -or $attempts[0].pending.command -cne $fixture.mcpBoundary -or
             $null -ne $attempts[0].pending.duration_ms))) {
            throw "Offline case '$($Case.name)' had a different MCP stdin write or pending row."
        }
    }
    if ($Case.ContainsKey('failureMessage')) {
        $failure = 'Offline lifecycle failure.'
        $expected = $failure + $Case.failureMessage + (Get-CliLifecycleStationHandoffText $RunState)
        $printed = try { . $reportFailure } catch { $_.Exception.Message }
        if (-not (Test-CliSmokeEqual $printed $expected)) {
            throw "Offline case '$($Case.name)' printed a different failure message."
        }
    }
}

$launch = 'LaunchSpatialAnalyzer'
$start = "$launch,StartSpatialAnalyzerSdk"
$connect = "$start,ConnectToSpatialAnalyzer"
$stop = "$connect,StopSpatialAnalyzerSdk"
$close = "$stop,CloseOwnedSpatialAnalyzer"
$preflights = @(
    @{ name = 'SDK active'; run = 'A'; setup = @{ sdk = 'RUNNING'; sdkGeneration = 7 }; check = 'sdk_stopped' },
    @{ name = 'unconfirmed application'; run = 'A'; setup = @{ app = 'RUNNING'; owner = 'EXTERNAL'; unconfirmed = $true }; check = 'command_outcome' },
    @{ name = 'external application'; run = 'B'; setup = @{ app = 'RUNNING'; owner = 'EXTERNAL' }; check = 'owned_scenario_requires_no_spatial_analyzer' },
    @{ name = 'malformed state revision'; run = 'B'; setup = @{ invalidRevision = $true }; check = 'command_outcome' },
    @{ name = 'zero state revision'; run = 'B'; setup = @{ invalidRevision = '0' }; check = 'command_outcome' },
    @{ name = 'contradictory stopped preflight'; run = 'B'; setup = @{ contradictInitial = $true }; check = 'command_outcome' },
    @{ name = 'different external generation at midpoint'; run = 'A'; setup = @{ app = 'RUNNING'; owner = 'EXTERNAL'; appGeneration = 71 };
        midpointPin = 70; check = 'external_spatial_analyzer_required' },
    @{ name = 'CLI rejected a contradictory state read'; run = 'B'; setup = @{ rejectedRead = $true }; check = 'command_outcome';
        reply = @{ outcome = 'rejected_locally'; diagnostic_code = 'lifecycle-state-not-understood' } },
    @{ name = 'different server'; run = 'B'; setup = @{ otherServer = $true }; check = 'server_identity' },
    @{ name = 'attestation visible before Start'; run = 'A'; setup = @{ attested = $true }; check = 'connected_spatial_analyzer_attestation_not_absent' },
    @{ name = 'read denied'; run = 'A'; setup = @{ app = 'RUNNING'; owner = 'EXTERNAL'; denyOperation = $true };
        check = 'read_only_operation_admitted'; lastCommand = 'ops describe' }
)
foreach ($case in $preflights) {
    $case.changes = ''; $case.secondary = ''
    Test-Scenario $case
    $count++
}

foreach ($action in @(
    @{ rpc = 'LaunchSpatialAnalyzer'; changes = $launch },
    @{ rpc = 'StartSpatialAnalyzerSdk'; changes = $start },
    @{ rpc = 'ConnectToSpatialAnalyzer'; changes = $connect },
    @{ rpc = 'StopSpatialAnalyzerSdk'; changes = $stop },
    @{ rpc = 'CloseOwnedSpatialAnalyzer'; changes = $close }
)) {
    foreach ($code in @(15, 16)) {
        Test-Scenario @{ name = "$($action.rpc) exit $code"; run = 'B'; setup = @{ uncertainRpc = $action.rpc; uncertainCode = $code }
            check = 'command_outcome'; changes = $action.changes; secondary = '' }
        $count++
    }
}

$failureCases = @(
    @{ name = 'abandoned Connect with reaped client'; setup = @{ abandonedConnect = $true }; check = 'response'; changes = $connect; secondary = '';
        reply = @{ duration_to_abandonment = $true; duration_ms = [long]123 } },
    @{ name = 'abandoned Connect with client exit unconfirmed'; setup = @{ abandonedConnect = $true; clientUnconfirmed = $true };
        check = 'response'; changes = $connect; secondary = ''; lastCommand = 'lifecycle connect-to-spatial-analyzer' },
    @{ name = 'missing Close reply'; setup = @{ uncertainRpc = 'CloseOwnedSpatialAnalyzer'; uncertainCode = 16; missingReply = $true }; check = 'response'; changes = $close; secondary = '' },
    @{ name = 'Connect failure leaves the owned SDK and application running'; setup = @{ failConnect = $true }; check = 'command_outcome'; changes = $connect; secondary = ''
        trustedState = $true; stationText = " Final status showed SDK RUNNING (matches this run's Start generation: yes) and SpatialAnalyzer RUNNING (matches this run's Launch generation: yes)." },
    @{ name = 'replacement SDK'; setup = @{ failConnect = $true; replaceSdk = $true }; check = 'command_outcome'; changes = $connect; secondary = ''
        trustedState = $true; stationText = " Final status showed SDK RUNNING (matches this run's Start generation: no) and SpatialAnalyzer RUNNING (matches this run's Launch generation: yes)." },
    @{ name = 'external replacement app'; setup = @{ failConnect = $true; externalApp = $true }; check = 'command_outcome'; changes = $connect; secondary = ''
        trustedState = $true; stationText = " Final status showed SDK RUNNING (matches this run's Start generation: yes) and SpatialAnalyzer RUNNING (matches this run's Launch generation: no)." },
    @{ name = 'replacement app generation'; setup = @{ failConnect = $true; replaceApp = $true }; check = 'command_outcome'; changes = $connect; secondary = '' },
    @{ name = 'failed Stop with confirmed shutdown'; setup = @{ failStop = $true }; check = 'command_outcome'; changes = $stop; secondary = '' },
    @{ name = 'failed Stop still active'; setup = @{ failStop = $true; leaveSdk = $true }; check = 'command_outcome'; changes = $stop; secondary = '' },
    @{ name = 'failed run Close still open'; setup = @{ failClose = $true; leaveApp = $true }; check = 'command_outcome'; changes = $close; secondary = '' },
    @{ name = 'Launch withdrawn'; setup = @{ uncertainRpc = 'LaunchSpatialAnalyzer'; uncertainCode = 16; diagnostic = 'application-lifecycle-request-withdrawn' }; check = 'command_outcome'; changes = $launch; secondary = '';
        reply = @{ outcome = 'lifecycle_outcome_unknown'; completion = 'unknown'; diagnostic_code = 'application-lifecycle-request-withdrawn' } },
    @{ name = 'Launch continuing'; setup = @{ uncertainRpc = 'LaunchSpatialAnalyzer'; uncertainCode = 15; diagnostic = 'application-lifecycle-caller-stopped-waiting' }; check = 'command_outcome'; changes = $launch; secondary = '';
        reply = @{ outcome = 'lifecycle_continuing'; completion = 'continuing'; diagnostic_code = 'application-lifecycle-caller-stopped-waiting' } },
    @{ name = 'contradictory Close reply'; setup = @{ uncertainRpc = 'CloseOwnedSpatialAnalyzer'; uncertainCode = 16; diagnostic = 'lifecycle-evidence-conflict'; contradiction = $true }; check = 'command_outcome'; changes = $close; secondary = '';
        reply = @{ outcome = 'lifecycle_outcome_unknown'; completion = 'unknown'; diagnostic_code = 'lifecycle-evidence-conflict' } },
    @{ name = 'unfamiliar Close timeout diagnostic with application absent'; setup = @{ uncertainRpc = 'CloseOwnedSpatialAnalyzer'; uncertainCode = 15; timeout = $true }; check = 'command_outcome'; changes = $close; secondary = '';
        reply = @{ outcome = 'lifecycle_continuing'; completion = 'server_stopped_waiting'; diagnostic_code = $null } },
    @{ name = 'Close timed out with named application exited'; setup = @{ failClose = $true; closeObservedExit = $true }; check = 'command_outcome'; changes = $close; secondary = '';
        reply = @{ outcome = 'lifecycle_failed'; completion = 'ended'; diagnostic_code = 'spatial-analyzer-shutdown-timeout' } },
    @{ name = 'replacement app before Close'; setup = @{ replaceAppAfterStop = $true }; check = 'spatial_analyzer_was_not_launched_owned'; changes = $stop; secondary = '' },
    @{ name = 'contradictory stopped before Close'; setup = @{ contradictAfterStop = $true }; check = 'command_outcome'; changes = $stop; secondary = ''; trustedState = $false },
    @{ name = 'contradictory Stop reply'; setup = @{ contradictStopReply = $true }; check = 'command_outcome'; changes = $stop; secondary = '' },
    @{ name = 'contradictory stopped during handoff'; setup = @{ failConnect = $true; contradictHandoff = $true }; check = 'command_outcome'; changes = $connect; secondary = ''; trustedState = $false },
    @{ name = 'activated SDK mismatch'; setup = @{ activationMismatch = $true }; check = 'command_outcome'; changes = $start; secondary = ''; trustedState = $false },
    @{ name = 'connected application mismatch'; setup = @{ connectedMismatch = $true; failConnect = $true }; check = 'command_outcome'; changes = $connect; secondary = ''; trustedState = $false },
    @{ name = 'missing activated SDK claim at readiness'; setup = @{ missingReadyIdentity = $true }; check = 'command_outcome'; changes = $connect; secondary = ''; trustedState = $false },
    @{ name = 'Close claims success without its effect'; setup = @{ wrongCloseEffect = $true }; check = 'owned_spatial_analyzer_did_not_close'; changes = $close; secondary = '' },
    @{ name = 'refusal with unknown effect'; setup = @{ failConnect = $true; refusal = $true }; check = 'command_outcome'; changes = $connect; secondary = '' },
    @{ name = 'refusal with continuing diagnostic'; setup = @{ failConnect = $true; refusal = $true; falseRefusal = $true }
        check = 'command_outcome'; changes = $connect; secondary = ''; handoffReads = 1 },
    @{ name = 'connection error with Stop failure kind'; setup = @{ failConnect = $true; wrongFailureKind = $true }
        check = 'command_outcome'; changes = $connect; secondary = ''; handoffReads = 1 },
    @{ name = 'ready SDK attached to external application on run B'; setup = @{ readyWrongOwner = $true }
        check = 'command_outcome'; changes = $connect; secondary = ''; handoffReads = 1 },
    @{ name = 'Launch discovery claims an active connected SDK'; setup = @{ inconsistentLaunch = $true }
        check = 'command_outcome'; changes = $launch; secondary = ''; handoffReads = 1 },
    @{ name = 'fresh discovery describes a different package'; setup = @{ otherDiscovery = $true }
        check = 'server_identity'; changes = $launch; secondary = ''; handoffReads = 1
        trustedState = $true; stationText = " Final status showed SDK STOPPED (matches this run's Start generation: no) and SpatialAnalyzer RUNNING (matches this run's Launch generation: unconfirmed)." },
    @{ name = 'attestation only visible after Start'; setup = @{ attestedAfterStart = $true }
        check = 'connected_spatial_analyzer_attestation_not_absent'; changes = $start; secondary = ''; handoffReads = 1 },
    @{ name = 'legacy attestation contradicts Start identity'; setup = @{ legacyAttestation = $true }
        check = 'connected_spatial_analyzer_attestation_not_absent'; changes = $start; secondary = ''; handoffReads = 1 },
    @{ name = 'activated identity unavailable after Start'; setup = @{ missingActivation = $true }
        check = 'sdk_did_not_become_execution_ready'; changes = $start
        secondary = ''; handoffReads = 1 },
    @{ name = 'another actor stopped the SDK before handoff'; setup = @{ missingActivation = $true; externalStop = $true }
        check = 'sdk_did_not_become_execution_ready'; changes = $start; secondary = ''
        trustedState = $true; stationText = " Final status showed SDK STOPPED (matches this run's Start generation: no) and SpatialAnalyzer RUNNING (matches this run's Launch generation: yes)." },
    @{ name = 'progress write failed after Launch'; setup = @{ failProgress = 'lifecycle start-spatial-analyzer-sdk' }
        check = 'progress_write'; changes = $launch; secondary = ''; trustedState = $false; lastCommand = 'lifecycle start-spatial-analyzer-sdk'
        failureMessage = '' },
    @{ name = 'malformed Start leaves the generation unconfirmed'; setup = @{ wrongStart = $true }; check = 'sdk_did_not_start_disconnected'; changes = $start; secondary = '' },
    @{ name = 'unproven worker'; setup = @{ rejectProof = $true }; check = 'after_start'; changes = $start; secondary = '' }
)
foreach ($case in $failureCases) {
    $case.run = 'B'
    Test-Scenario $case
    $count++
}
Test-Scenario @{ name = 'external application left alone'; run = 'A'; setup = @{ app = 'RUNNING'; owner = 'EXTERNAL'; failConnect = $true }
    check = 'command_outcome'; changes = 'StartSpatialAnalyzerSdk,ConnectToSpatialAnalyzer'; secondary = '' }
$count++
foreach ($case in @(
    @{ name = 'MP unknown despite completed disposition'; setup = @{ mpOutcome = 'completion_evidence_unavailable' }
        check = 'command_outcome'; mpCalls = 1; reply = @{ disposition = 'outcome-unknown' } },
    @{ name = 'MP worker generation differs'; setup = @{ wrongMpGeneration = $true }
        check = 'command_outcome'; mpCalls = 1; reply = @{ disposition = 'outcome-unknown' } },
    @{ name = 'different external association'; setup = @{ wrongAssociation = $true }; check = 'command_outcome' },
    @{ name = 'missing external association'; setup = @{ noAssociation = $true }; check = 'sdk_did_not_become_execution_ready' },
    @{ name = 'external application replaced before MP'; setup = @{ replaceBeforeCall = $true }; check = 'sdk_did_not_become_execution_ready' }
)) {
    $case.run = 'A'; $case.setup.app = 'RUNNING'; $case.setup.owner = 'EXTERNAL'
    $case.changes = 'StartSpatialAnalyzerSdk,ConnectToSpatialAnalyzer'; $case.secondary = ''
    Test-Scenario $case
    $count++
}
Test-Scenario @{ name = 'external application replaced by final read'; run = 'A'
    setup = @{ app = 'RUNNING'; owner = 'EXTERNAL'; replaceAppAfterStop = $true }; check = 'final_application_state'
    changes = 'StartSpatialAnalyzerSdk,ConnectToSpatialAnalyzer,StopSpatialAnalyzerSdk'; secondary = ''; mpCalls = 1 }
$count++
Test-Scenario @{ name = 'MCP shutdown failed after the normal Stop'; run = 'A'; surface = 'MCP'
    setup = @{ app = 'RUNNING'; owner = 'EXTERNAL'; failEndMcp = $true }; check = 'mcp_cleanup'
    changes = 'StartSpatialAnalyzerSdk,ConnectToSpatialAnalyzer,StopSpatialAnalyzerSdk'; secondary = ''; mpCalls = 1
    trustedState = $true; stationText = " Final status showed SDK STOPPED (matches this run's Start generation: no) and SpatialAnalyzer RUNNING (matches this run's Launch generation: no)." }
$count++
foreach ($mpCase in @(
    @{ outcome = 'partial_success'; disposition = 'completed' },
    @{ outcome = 'mp_failed'; disposition = 'completed' },
    @{ outcome = 'outputs_incomplete'; disposition = 'completed' },
    @{ outcome = 'output_write_failed'; disposition = 'completed' },
    @{ outcome = 'not_started'; disposition = 'not-started' }
)) {
    foreach ($surface in @('CLI', 'MCP')) {
        Test-Scenario @{ name = "proven MP $($mpCase.outcome) over $surface"; run = 'A'; surface = $surface
            setup = @{ app = 'RUNNING'; owner = 'EXTERNAL'; mpOutcome = $mpCase.outcome }
            check = 'command_outcome'; changes = 'StartSpatialAnalyzerSdk,ConnectToSpatialAnalyzer'
            secondary = ''; mpCalls = 1; reply = @{ disposition = $mpCase.disposition }; handoffReads = 1 }
        $count++
    }
}
foreach ($setup in @(@{ app = 'EXITED'; appGeneration = 70 }, @{ app = 'FAULTED' })) {
    Test-Scenario @{ name = "empty station retained $($setup.app)"; run = 'B'; setup = $setup
        changes = $close; secondary = '' }
    $count++
}

$timingEdits = [ordered]@{
    'missing list' = { param($Envelope) $Envelope.data.Remove('grpc_requests') }
    'object instead of list' = { param($Envelope, $Change) $Envelope.data.grpc_requests = $Change }
    'additional entry member' = { param($Envelope, $Change) $Change.extension = $unsafe }
    'unexpected method for the step' = { param($Envelope, $Change) $Change.method = '/briosa.SpatialAnalyzerLifecycle/CloseOwnedSpatialAnalyzer' }
    'unknown auxiliary method' = { param($Envelope) $Envelope.data.grpc_requests[0].method = $unsafe }
    'unknown auxiliary status' = { param($Envelope)
        $Envelope.data.server_info_read = 'before_request'
        $Envelope.data.grpc_requests[-1].status = $unsafe
        $Envelope.warnings = @(@{ code = 'lifecycle-refresh-failed' })
    }
    'failed prerequisite application read' = { param($Envelope) $Envelope.data.grpc_requests[2].status = 'UNAVAILABLE' }
    'failed SDK refresh claimed as complete' = { param($Envelope) $Envelope.data.grpc_requests[-1].status = 'UNAVAILABLE' }
    'successful refresh with failure warning' = { param($Envelope) $Envelope.warnings = @(@{ code = 'lifecycle-refresh-failed' }) }
    'change alone without prerequisite reads' = { param($Envelope, $Change) $Envelope.data.grpc_requests = @($Change) }
    'reversed dispatch order' = { param($Envelope) [array]::Reverse($Envelope.data.grpc_requests) }
    'duplicate changing request' = { param($Envelope, $Change) $Envelope.data.grpc_requests += $Change }
    'negative duration' = { param($Envelope, $Change) $Change.elapsed_milliseconds = -1 }
    'numeric string duration' = { param($Envelope, $Change) $Change.elapsed_milliseconds = '3.5' }
    'non-finite duration' = { param($Envelope, $Change) $Change.elapsed_milliseconds = [double]::PositiveInfinity }
    'unknown gRPC status' = { param($Envelope, $Change) $Change.status = $unsafe }
    'gRPC status differs from transport' = { param($Envelope, $Change) $Change.status = 'CANCELLED' }
    'sent change identifies a read as outer transport' = { param($Envelope)
        $Envelope.transport = @{ method = $Envelope.data.grpc_requests[0].method; status = 'OK' }
    }
    'missing timed change' = { param($Envelope, $Change)
        $Envelope.data.grpc_requests = @($Envelope.data.grpc_requests | Where-Object { $_.method -ne $Change.method })
        $Envelope.transport = $Envelope.data.grpc_requests[0]
    }
    'timed change reported as unsent' = { param($Envelope) $Envelope.data.request.request_sent = $false }
}
foreach ($surface in @('CLI', 'MCP')) {
    foreach ($edit in $timingEdits.GetEnumerator()) {
        Test-Scenario @{ name = "$($edit.Key) over $surface"; run = 'A'; surface = $surface
            setup = @{ app = 'RUNNING'; owner = 'EXTERNAL'; timingRpc = 'ConnectToSpatialAnalyzer'; timingEdit = $edit.Value }
            check = 'response'; changes = 'StartSpatialAnalyzerSdk,ConnectToSpatialAnalyzer'; secondary = ''
            handoffReads = 1; reply = @{ grpc_requests = $null }; timingCount = 4 }
        $count++
    }
}
Test-Scenario @{ name = 'missing request timings before the first change'; run = 'B'
    setup = @{ timingEdit = $timingEdits['missing list'] }; check = 'response'
    changes = ''; secondary = ''; handoffReads = 0; reply = @{ grpc_requests = $null } }
$count++
Test-Scenario @{ name = 'empty timing list for a command that made no requests'; run = 'B'
    setup = @{ timingEdit = { param($Envelope)
        $Envelope.data.grpc_requests = @()
        $Envelope.transport = $null
        $Envelope.outcome = 'rejected_locally'; $Envelope.exit_code = 3
    } }
    check = 'command_outcome'; changes = ''; secondary = ''; timingCount = 0 }
$count++

foreach ($surface in @('CLI', 'MCP')) {
    $connectChanges = 'StartSpatialAnalyzerSdk,ConnectToSpatialAnalyzer'
    Test-Scenario @{ name = "Connect refused before dispatch over $surface"; run = 'A'; surface = $surface
        setup = @{ app = 'RUNNING'; owner = 'EXTERNAL'; timingRpc = 'ConnectToSpatialAnalyzer'; unsentConnect = $true
            timingEdit = { param($Envelope)
                $Envelope.outcome = 'rejected_locally'; $Envelope.exit_code = 3
                $Envelope.failure = @{ source = 'cli'; diagnostic_code = 'lifecycle-application-not-identified' }
                $Envelope.data.spatial_analyzer_state.diagnostic_code = 'external-spatial-analyzer-unconfirmed'
                $Envelope.data.request.request_sent = $false; $Envelope.data.request.evidence = 'cli'
                $Envelope.data.request.acceptance = 'not_accepted'; $Envelope.data.request.completion = $null
                $Envelope.data.request.effect = $null; $Envelope.data.state_source = 'read'
                $Envelope.data.request.deadline_milliseconds = $null
                $Envelope.data.server_info_read = 'before_request'
                $Envelope.data.grpc_requests = @($Envelope.data.grpc_requests[0..3])
                $Envelope.transport = @{ method = $Envelope.data.grpc_requests[-1].method; status = 'OK' }
            } }
        check = 'command_outcome'; changes = $connectChanges; secondary = ''; handoffReads = 1
        failedTimingCount = 4 }
    $count++
    Test-Scenario @{ name = "Connect acknowledged before a failed refresh over $surface"; run = 'A'; surface = $surface
        setup = @{ app = 'RUNNING'; owner = 'EXTERNAL'; timingRpc = 'ConnectToSpatialAnalyzer'
            timingEdit = { param($Envelope)
                $Envelope.data.server_info_read = 'before_request'
                $Envelope.data.grpc_requests[-1].status = 'UNAVAILABLE'
                $Envelope.warnings = @(@{ code = 'lifecycle-refresh-failed'; message = $unsafe })
            } }
        check = 'command_outcome'; changes = $connectChanges; secondary = ''; handoffReads = 1
        failedTimingCount = 7 }
    $count++
    foreach ($timedStatus in @('OK', 'UNAVAILABLE')) {
    Test-Scenario @{ name = "post-send client fault retains $timedStatus timing over $surface"; run = 'A'; surface = $surface
        setup = @{ app = 'RUNNING'; owner = 'EXTERNAL'; timingRpc = 'ConnectToSpatialAnalyzer'
            timingEdit = { param($Envelope, $Change)
                $Change.status = $timedStatus
                $Envelope.outcome = 'lifecycle_outcome_unknown'; $Envelope.exit_code = 16
                $Envelope.transport.status = 'UNKNOWN'
                $Envelope.data.request.acceptance = 'unknown'; $Envelope.data.request.completion = 'unknown'
                $Envelope.data.request.effect = 'unknown'; $Envelope.data.request.evidence = $null
                $Envelope.failure = @{ source = 'cli'; diagnostic_code = if ($Surface -eq 'MCP') { 'result-report-failed' } else { 'client-fault-after-send' } }
                if ($Surface -eq 'MCP') {
                    $Envelope.server = $null
                    $Envelope.data.server_info = $null; $Envelope.data.server_info_read = $null
                    $Envelope.data.sdk_state = $null; $Envelope.data.spatial_analyzer_state = $null
                    $Envelope.data.state_source = $null
                }
                else {
                    $Envelope.data.server_info_read = 'before_request'
                    $Envelope.data.grpc_requests = @($Envelope.data.grpc_requests[0..4])
                }
            } }
        check = $(if ($surface -eq 'MCP') { 'server_identity' } else { 'command_outcome' })
        changes = $connectChanges; secondary = ''; handoffReads = 1
        failedTimingCount = $(if ($surface -eq 'MCP') { 7 } else { 5 }) }
    $count++
    }
    Test-Scenario @{ name = "interrupted Connect without refresh over $surface"; run = 'A'; surface = $surface
        setup = @{ app = 'RUNNING'; owner = 'EXTERNAL'; timingRpc = 'ConnectToSpatialAnalyzer'
            timingEdit = { param($Envelope, $Change)
                $Envelope.outcome = 'lifecycle_outcome_unknown'; $Envelope.exit_code = 16
                $Envelope.transport.status = 'CANCELLED'; $Change.status = 'CANCELLED'
                $Envelope.data.request.acceptance = 'unknown'; $Envelope.data.request.completion = 'unknown'
                $Envelope.data.request.effect = 'unknown'; $Envelope.data.request.evidence = $null
                $Envelope.data.server_info_read = 'before_request'
                $Envelope.data.grpc_requests = @($Envelope.data.grpc_requests[0..4])
                $Envelope.failure = @{ source = 'transport' }
            } }
        check = 'command_outcome'; changes = $connectChanges; secondary = ''; handoffReads = 1
        failedTimingCount = 5 }
    $count++
}
foreach ($revisionKind in @('sdk_state', 'spatial_analyzer_state')) {
    Test-Scenario @{ name = "independent numeric $revisionKind bound"; run = 'B'; changes = $close; secondary = ''
        setup = @{ replyEdit = { param($Envelope, $Spec)
            $snapshot = $Envelope.data[$revisionKind]
            if ($snapshot) { $snapshot.state_revision = if ($Spec.rpc -or $fixture.changes.Count) { '100' } else { '99' } }
        } } }
    $count++
    Test-Scenario @{ name = "pre-Close $revisionKind revision regresses"; run = 'B'; changes = $stop; secondary = ''
        check = 'command_outcome'; handoffReads = 1; trustedState = $false
        setup = @{ replyEdit = { param($Envelope, $Spec)
            $snapshot = $Envelope.data[$revisionKind]
            if ($snapshot) {
                $snapshot.state_revision = if (-not $Spec.rpc -and $fixture.changes.Contains('StopSpatialAnalyzerSdk')) { '99' } else { '100' }
            }
        } } }
    $count++
    Test-Scenario @{ name = "$revisionKind revision regresses only on handoff"; run = 'B'; changes = $connect; secondary = ''
        check = 'command_outcome'; handoffReads = 1; trustedState = $false
        setup = @{ failConnect = $true; replyEdit = { param($Envelope)
            $snapshot = $Envelope.data[$revisionKind]
            if ($snapshot) { $snapshot.state_revision = if ($evidence.failed_check) { '99' } else { '100' } }
        } } }
    $count++
}
foreach ($confirmedExit in @($false, $true)) {
    Test-Scenario @{ name = "client timeout and disposal fault, exit confirmed=$confirmedExit"; run = 'A'
        changes = 'StartSpatialAnalyzerSdk,ConnectToSpatialAnalyzer'; secondary = ''; check = 'response'
        lastCommand = $(if ($confirmedExit) { 'lifecycle status' } else { 'lifecycle connect-to-spatial-analyzer' })
        handoffReads = [int]$confirmedExit; trustedState = $confirmedExit
        setup = @{ app = 'RUNNING'; owner = 'EXTERNAL'; compoundProcessFault = $true; confirmedExit = $confirmedExit } }
    $count++
}
foreach ($confirmedProcess in @($false, $true)) {
    Test-Scenario @{ name = "external presence on handoff, confirmed=$confirmedProcess"; run = 'A'
        changes = 'StartSpatialAnalyzerSdk,ConnectToSpatialAnalyzer'; secondary = ''; check = 'command_outcome'
        handoffReads = 1; trustedState = $confirmedProcess
        stationText = $(if ($confirmedProcess) {
            " Final status showed SDK RUNNING (matches this run's Start generation: yes) and SpatialAnalyzer RUNNING (matches this run's Launch generation: no)."
        } else { ' Station state is unconfirmed.' })
        setup = @{ app = 'RUNNING'; owner = 'EXTERNAL'; failConnect = $true; replyEdit = { param($Envelope)
            if ($evidence.failed_check -and -not $confirmedProcess) {
                $Envelope.data.spatial_analyzer_state.diagnostic_code = 'external-spatial-analyzer-unconfirmed'
            }
        } } }
    $count++
}
foreach ($write in @('pending', 'completed')) {
    Test-Scenario @{ name = "handoff $write progress write fails"; run = 'B'; changes = $connect; secondary = ''
        check = 'command_outcome'; handoffReads = [int]($write -ceq 'completed'); trustedState = $false
        setup = @{ failConnect = $true; handoffProgress = $write } }
    $count++
}
foreach ($surface in @('CLI', 'MCP')) {
    foreach ($defect in @('future generation', 'invalid termination', 'invalid disposition', 'older generation')) {
        $validIncident = $defect -ceq 'older generation'
        Test-Scenario @{ name = "Start incident $defect over $surface"; run = 'A'; surface = $surface; secondary = ''
            check = $(if (-not $validIncident) { 'command_outcome' })
            lastCommand = $(if ($validIncident -and $surface -ceq 'MCP') { 'briosa_lifecycle_status' } else { 'lifecycle status' })
            changes = $(if ($validIncident) { 'StartSpatialAnalyzerSdk,ConnectToSpatialAnalyzer,StopSpatialAnalyzerSdk' }
                else { 'StartSpatialAnalyzerSdk' })
            mpCalls = [int]$validIncident; handoffReads = [int](-not $validIncident)
            setup = @{ app = 'RUNNING'; owner = 'EXTERNAL'; timingRpc = 'StartSpatialAnalyzerSdk'
                timingEdit = { param($Envelope)
                    $Envelope.data.sdk_state.last_incident = @{
                        sdk_generation = if ($defect -ceq 'future generation') { 20 } else { 18 }
                        termination_kind = if ($defect -ceq 'invalid termination') { 'SPATIAL_ANALYZER_SDK_TERMINATION_KIND_UNSPECIFIED' }
                            else { 'SPATIAL_ANALYZER_SDK_TERMINATION_KIND_SDK_PROCESS_EXITED' }
                        execution_disposition = if ($defect -ceq 'invalid disposition') { 'invalid' } else { 'EXECUTION_DISPOSITION_COMPLETED' }
                    }
                } } }
        $count++
    }
    foreach ($handoffRevision in @('199', '201')) {
        $freshHandoff = $handoffRevision -ceq '201'
        Test-Scenario @{ name = "unconfirmed prerequisite at 200, confirmed handoff at $handoffRevision over $surface"; run = 'A'; surface = $surface
            check = 'command_outcome'; changes = 'StartSpatialAnalyzerSdk,ConnectToSpatialAnalyzer'; secondary = ''
            handoffReads = 1; trustedState = $freshHandoff
            stationText = $(if ($freshHandoff) {
                " Final status showed SDK RUNNING (matches this run's Start generation: yes) and SpatialAnalyzer RUNNING (matches this run's Launch generation: no)."
            } else { ' Station state is unconfirmed.' })
            setup = @{ app = 'RUNNING'; owner = 'EXTERNAL'; unsentConnect = $true; timingRpc = 'ConnectToSpatialAnalyzer'
                timingEdit = { param($Envelope)
                    $Envelope.outcome = 'rejected_locally'; $Envelope.exit_code = 3
                    $Envelope.failure = @{ source = 'cli'; diagnostic_code = 'lifecycle-application-not-identified' }
                    $Envelope.data.request = @{ rpc = 'ConnectToSpatialAnalyzer'; request_sent = $false; evidence = 'cli'; acceptance = 'not_accepted' }
                    $Envelope.data.state_source = 'read'; $Envelope.data.server_info_read = 'before_request'
                    $Envelope.data.spatial_analyzer_state.state_revision = '200'
                    $Envelope.data.spatial_analyzer_state.diagnostic_code = 'external-spatial-analyzer-unconfirmed'
                    $Envelope.data.grpc_requests = @($Envelope.data.grpc_requests[0..3])
                    $Envelope.transport = $Envelope.data.grpc_requests[-1]
                }
                replyEdit = { param($Envelope, $Spec)
                    if ($Spec.command -ceq 'lifecycle status') {
                        $Envelope.data.spatial_analyzer_state.state_revision = if ($evidence.failed_check) { $handoffRevision } else { '199' }
                    }
                } } }
        $count++
    }
    foreach ($caseKind in @('transport', 'incompatible', 'empty refusal', 'earlier OK', 'regressed prerequisite', 'equal prerequisite',
        'unverified prerequisite', 'unsent response source', 'unsent error source', 'unsent snapshot after a failed read', 'local response source')) {
        $isRefusal = $caseKind -cin @('empty refusal', 'earlier OK')
        $local = $caseKind -ceq 'local response source'
        $removedTrace = $caseKind -ceq 'earlier OK'
        $checkRevision = $caseKind -cin @('regressed prerequisite', 'equal prerequisite', 'unverified prerequisite')
        Test-Scenario @{ name = "$caseKind before dispatch over $surface"; run = 'A'; surface = $surface
            changes = 'StartSpatialAnalyzerSdk,ConnectToSpatialAnalyzer'; secondary = ''; handoffReads = 1
            check = $(if ($removedTrace) { 'response' } elseif ($caseKind -cin @('empty refusal', 'unverified prerequisite')) { 'server_identity' }
                else { 'command_outcome' })
            failedTimingCount = $(if ($caseKind -ceq 'incompatible') { 2 }
                elseif ($caseKind -cnotin @('empty refusal', 'earlier OK')) { 4 } else { 0 })
            reply = @{ request_sent = $false; acceptance = 'not_accepted'; effect = $null }
            setup = @{ app = 'RUNNING'; owner = 'EXTERNAL'; unsentConnect = $true; timingRpc = 'ConnectToSpatialAnalyzer'
                replyEdit = { param($Envelope, $Spec)
                    if ($checkRevision -and $Envelope.data.spatial_analyzer_state) {
                        $Envelope.data.spatial_analyzer_state.state_revision = if ($Spec.rpc) { '200' }
                            elseif (-not $evidence.failed_check) { '150' }
                            elseif ($caseKind -ceq 'equal prerequisite') { '200' } else { '199' }
                        if ($Spec.rpc -and $caseKind -ceq 'unverified prerequisite') {
                            $Envelope.data.server_info.version.source_revision = 'c' * 40
                        }
                    }
                }
                timingEdit = { param($Envelope)
                    $Envelope.outcome = if ($isRefusal -or $local) { 'rejected_locally' }
                        elseif ($caseKind -ceq 'incompatible') { 'server_incompatible' } else { 'server_unreachable' }
                    $Envelope.exit_code = if ($isRefusal -or $local) { 3 } elseif ($caseKind -ceq 'incompatible') { 5 } else { 4 }
                    $Envelope.failure = if ($caseKind -ceq 'incompatible') {
                        @{ source = 'cli'; diagnostic_code = 'capabilities-target-mismatch' }
                    } elseif ($isRefusal -or $local) {
                        @{ source = 'cli'; diagnostic_code = 'client-cancelled-before-send' }
                    } else { @{ source = 'transport'; diagnostic_code = 'lifecycle-read-failed' } }
                    $Envelope.data.request = @{ rpc = 'ConnectToSpatialAnalyzer'; request_sent = $false
                        evidence = 'cli'; acceptance = 'not_accepted' }
                    $Envelope.data.state_source = 'read'
                    $Envelope.data.server_info_read = 'before_request'
                    if ($caseKind -ceq 'empty refusal') {
                        $Envelope.data.grpc_requests = @()
                        $Envelope.transport = $null
                        $Envelope.server = $null
                        $Envelope.data.server_info = $null; $Envelope.data.server_info_read = $null
                        $Envelope.data.state_source = $null; $Envelope.data.sdk_state = $null; $Envelope.data.spatial_analyzer_state = $null
                    } elseif ($caseKind -ceq 'incompatible') {
                        $Envelope.data.grpc_requests = @($Envelope.data.grpc_requests[0..1])
                        $Envelope.transport = $Envelope.data.grpc_requests[-1]
                        $Envelope.data.state_source = $null; $Envelope.data.sdk_state = $null; $Envelope.data.spatial_analyzer_state = $null
                    } else {
                        $Envelope.data.grpc_requests = @($Envelope.data.grpc_requests[0..3])
                        if (-not $local) {
                            $Envelope.data.grpc_requests[-1].status = 'UNAVAILABLE'
                            if ($caseKind -cne 'unsent snapshot after a failed read') { $Envelope.data.sdk_state = $null }
                        }
                        if ($caseKind -cin @('unsent response source', 'local response source')) { $Envelope.data.state_source = 'response' }
                        if ($caseKind -ceq 'unsent error source') { $Envelope.data.state_source = 'lifecycle_error' }
                        $Envelope.transport = if ($removedTrace) { $Envelope.data.grpc_requests[0] } else { $Envelope.data.grpc_requests[-1] }
                    }
                } }
            trustedState = $caseKind -cne 'regressed prerequisite' }
        $count++
    }
    foreach ($refusalCase in @('unknown diagnostic', 'future incident', 'older incident')) {
        Test-Scenario @{ name = "server refusal $refusalCase over $surface"; run = 'A'; surface = $surface
            changes = 'StartSpatialAnalyzerSdk,ConnectToSpatialAnalyzer'; secondary = ''; handoffReads = 1
            check = 'command_outcome'
            failedTimingCount = 7
            reply = @{ request_sent = $true; acceptance = 'not_accepted'; effect = 'not_reached' }
            setup = @{ app = 'RUNNING'; owner = 'EXTERNAL'; unsentConnect = $true; timingRpc = 'ConnectToSpatialAnalyzer'
                timingEdit = { param($Envelope, $Change)
                    $Envelope.outcome = 'lifecycle_refused'; $Envelope.exit_code = 13
                    $Change.status = 'NOT_FOUND'; $Envelope.transport.status = $Change.status
                    $Envelope.failure = @{ source = 'server'; diagnostic_code = if ($refusalCase -cne 'unknown diagnostic') {
                        'spatial-analyzer-application-not-found' } else { 'sdk-lifecycle-caller-stopped-waiting' } }
                    $Envelope.data.state_source = 'lifecycle_error'
                    $Envelope.data.request.acceptance = 'not_accepted'; $Envelope.data.request.completion = $null
                    $Envelope.data.request.effect = 'not_reached'; $Envelope.data.request.evidence = 'lifecycle_error'
                    $Envelope.data.request.failure_kind = 'SPATIAL_ANALYZER_SDK_LIFECYCLE_FAILURE_KIND_APPLICATION_NOT_FOUND'
                    $Envelope.data.request.recovery_guidance = 'LIFECYCLE_RECOVERY_GUIDANCE_RETRY_AFTER_STATE_CHANGE'
                    $Envelope.data.sdk_state.last_incident = @{
                        sdk_generation = if ($refusalCase -ceq 'future incident') { 20 } else { 18 }
                        termination_kind = 'SPATIAL_ANALYZER_SDK_TERMINATION_KIND_SDK_PROCESS_EXITED'
                    }
                } } }
        $count++
    }
    foreach ($early in @('usage', 'cancel after deadline', 'internal')) {
        if ($surface -ceq 'CLI' -and $early -ceq 'internal') { continue }
        $cancellation = $early -ceq 'cancel after deadline'
        Test-Scenario @{ name = "$early with no changing RPC over $surface"; run = 'A'; surface = $surface
            changes = 'StartSpatialAnalyzerSdk,ConnectToSpatialAnalyzer'; secondary = ''; handoffReads = 1
            check = $(if ($cancellation) { 'command_outcome' } else { 'server_identity' })
            failedTimingCount = $(if ($cancellation) { 4 } else { 0 })
            setup = @{ app = 'RUNNING'; owner = 'EXTERNAL'; unsentConnect = $true; timingRpc = 'ConnectToSpatialAnalyzer'
                timingEdit = { param($Envelope)
                    $Envelope.data.request = @{ rpc = 'ConnectToSpatialAnalyzer'; request_sent = $false
                        evidence = 'cli'; acceptance = 'not_accepted' }
                    if ($cancellation) {
                        $Envelope.data.request.deadline_milliseconds = 5000
                        $Envelope.outcome = 'rejected_locally'; $Envelope.exit_code = 3
                        $Envelope.failure = @{ source = 'cli'; diagnostic_code = 'client-cancelled-before-send' }
                        $Envelope.data.state_source = 'read'
                        $Envelope.data.server_info_read = 'before_request'
                        $Envelope.data.grpc_requests = @($Envelope.data.grpc_requests[0..3])
                        $Envelope.transport = $Envelope.data.grpc_requests[-1]
                    } else {
                        $Envelope.outcome = if ($early -ceq 'usage') { 'usage_error' } else { 'internal_error' }
                        $Envelope.exit_code = if ($early -ceq 'usage') { 2 } else { 1 }
                        $Envelope.failure = @{ source = 'cli'; diagnostic_code = if ($early -ceq 'internal') { 'client-internal-error' }
                            elseif ($surface -ceq 'MCP') { 'tool-arguments-invalid' } else { 'usage-invalid-value' } }
                        if ($surface -ceq 'CLI') { $Envelope.endpoint = $null }
                        $Envelope.server = $null; $Envelope.transport = $null
                        $Envelope.data.server_info = $null; $Envelope.data.server_info_read = $null
                        $Envelope.data.state_source = $null; $Envelope.data.sdk_state = $null
                        $Envelope.data.spatial_analyzer_state = $null; $Envelope.data.grpc_requests = @()
                    }
                } } }
        $count++
    }
    if ($surface -ceq 'MCP') {
        # The MCP reporting fallback before the change was sent copies the timed reads.
        Test-Scenario @{ name = 'pre-send reporting fallback keeps its read timing over MCP'; run = 'A'; surface = $surface
            changes = 'StartSpatialAnalyzerSdk,ConnectToSpatialAnalyzer'; secondary = ''; handoffReads = 1
            check = 'server_identity'; failedTimingCount = 1
            reply = @{ outcome = 'internal_error'; request_sent = $false; acceptance = 'not_accepted'; effect = $null }
            setup = @{ app = 'RUNNING'; owner = 'EXTERNAL'; unsentConnect = $true; timingRpc = 'ConnectToSpatialAnalyzer'
                timingEdit = { param($Envelope)
                    $Envelope.outcome = 'internal_error'; $Envelope.exit_code = 1
                    $Envelope.failure = @{ source = 'cli'; diagnostic_code = 'result-report-failed' }
                    $Envelope.server = $null; $Envelope.transport = $null
                    $Envelope.data.request = @{ rpc = 'ConnectToSpatialAnalyzer'; request_sent = $false; acceptance = 'not_accepted'
                        completion = $null; effect = $null; evidence = 'cli'; failure_kind = $null; recovery_guidance = $null
                        deadline_milliseconds = $null }
                    $Envelope.data.server_info = $null; $Envelope.data.server_info_read = $null
                    $Envelope.data.state_source = $null; $Envelope.data.sdk_state = $null; $Envelope.data.spatial_analyzer_state = $null
                    $Envelope.data.grpc_requests = @($Envelope.data.grpc_requests[0])
                } } }
        $count++
    }
    Test-Scenario @{ name = "Connect claims no association and supplies one over $surface"; run = 'A'; surface = $surface
        changes = 'StartSpatialAnalyzerSdk,ConnectToSpatialAnalyzer'; secondary = ''; handoffReads = 1
        check = 'command_outcome'
        setup = @{ app = 'RUNNING'; owner = 'EXTERNAL'; timingRpc = 'ConnectToSpatialAnalyzer'
            timingEdit = { param($Envelope) $Envelope.warnings = @(@{ code = 'application-not-associated' }) } } }
    $count++
}
Test-Scenario @{ name = 'Start cannot supply an application snapshot'; run = 'A'
    changes = 'StartSpatialAnalyzerSdk'; secondary = ''; handoffReads = 1; check = 'command_outcome'
    setup = @{ app = 'RUNNING'; owner = 'EXTERNAL'; timingRpc = 'StartSpatialAnalyzerSdk'
        timingEdit = { param($Envelope)
            $Envelope.data.spatial_analyzer_state = @{ application_state = 'SPATIAL_ANALYZER_APPLICATION_STATE_RUNNING'
                ownership = 'SPATIAL_ANALYZER_OWNERSHIP_EXTERNAL'; application_generation = 70; state_revision = '3'
                diagnostic_code = 'external-spatial-analyzer-running' }
        } } }
$count++
Test-Scenario @{ name = 'status contradicts its application observation'; run = 'B'; changes = ''; secondary = ''
    check = 'command_outcome'; handoffReads = 0
    setup = @{ replyEdit = { param($Envelope)
        $Envelope.warnings = @(@{ code = 'sdk-connected-application-not-running' })
    } } }
$count++
foreach ($surface in @('CLI', 'MCP')) {
    Test-Scenario @{ name = "retained SDK prerequisite over $surface"; run = 'A'; surface = $surface
        check = 'command_outcome'; changes = 'StartSpatialAnalyzerSdk'; secondary = ''; handoffReads = 1
        trustedState = $false; failedTimingCount = 3
        setup = @{ app = 'RUNNING'; owner = 'EXTERNAL'; timingRpc = 'StartSpatialAnalyzerSdk'
            replyEdit = { param($Envelope)
                if ($evidence.failed_check) { $Envelope.data.sdk_state.state_revision = '199' }
                elseif ($null -eq $Envelope.data.request) { $fixture.beforeStartSdk = $Envelope.data.sdk_state }
            }
            timingEdit = { param($Envelope)
                $fixture.sdk = 'STOPPED'; $fixture.sdkGeneration = $null
                $Envelope.data.sdk_state = $fixture.beforeStartSdk.Clone()
                $Envelope.data.sdk_state.state_revision = '200'
                $Envelope.outcome = 'rejected_locally'; $Envelope.exit_code = 3
                $Envelope.failure = @{ source = 'cli'; diagnostic_code = 'client-cancelled-before-send' }
                $Envelope.data.request = @{ rpc = 'StartSpatialAnalyzerSdk'; request_sent = $false; evidence = 'cli'; acceptance = 'not_accepted' }
                $Envelope.data.state_source = 'read'; $Envelope.data.server_info_read = 'before_request'
                $Envelope.data.grpc_requests = @($Envelope.data.grpc_requests[0..2]); $Envelope.transport = $Envelope.data.grpc_requests[-1]
            } } }
    $count++
    foreach ($action in @(
        @{ rpc = 'StartSpatialAnalyzerSdk'; name = 'start-spatial-analyzer-sdk'; run = 'A'; changes = 'StartSpatialAnalyzerSdk' },
        @{ rpc = 'ConnectToSpatialAnalyzer'; name = 'connect-to-spatial-analyzer'; run = 'A'; changes = 'StartSpatialAnalyzerSdk,ConnectToSpatialAnalyzer' },
        @{ rpc = 'StopSpatialAnalyzerSdk'; name = 'stop-spatial-analyzer-sdk'; run = 'A'; changes = 'StartSpatialAnalyzerSdk,ConnectToSpatialAnalyzer,StopSpatialAnalyzerSdk' },
        @{ rpc = 'LaunchSpatialAnalyzer'; name = 'launch-spatial-analyzer'; run = 'B'; changes = $launch },
        @{ rpc = 'CloseOwnedSpatialAnalyzer'; name = 'close-owned-spatial-analyzer'; run = 'B'; changes = $close }
    )) {
        $label = if ($surface -ceq 'CLI') { "lifecycle $($action.name)" } else { 'briosa_' + $action.name.Replace('-', '_') }
        $sdkRpc = $action.run -ceq 'A'
        $mpCalls = [int]($action.rpc -ceq 'StopSpatialAnalyzerSdk')
        $faults = @('pending write', 'completed write')
        if ($surface -ceq 'MCP') { $faults += 'stdin write' }
        foreach ($fault in $faults) {
            $pendingFault = $fault -ceq 'pending write'
            $stdinFault = $fault -ceq 'stdin write'
            $case = @{ name = "$($action.rpc) $fault fails over $surface"; run = $action.run; surface = $surface
                setup = @{ app = $(if ($sdkRpc) { 'RUNNING' } else { 'NOT_RUNNING' })
                    owner = $(if ($sdkRpc) { 'EXTERNAL' } else { 'NONE' })
                    failProgress = $(if (-not $stdinFault) { $label })
                    failProgressAfterReply = $fault -ceq 'completed write'
                    mcpBoundary = $(if ($surface -ceq 'MCP') { $label })
                    failMcpWrite = $stdinFault }
                changes = $(if ($pendingFault) { ($action.changes.Split(',') | Select-Object -SkipLast 1) -join ',' }
                    else { $action.changes })
                check = $(if ($stdinFault) { 'response' } else { 'progress_write' })
                lastCommand = $(if (-not $stdinFault) { $label })
                secondary = ''; handoffReads = [int]$stdinFault; mpCalls = $mpCalls
                failureMessage = $(if ($stdinFault) { " Outcome unresolved for '$label'. Do not send it again." }
                    elseif (-not $pendingFault) { " The CLI reported outcome 'succeeded' for '$label'. Do not send it again." }
                    else { '' }) }
            if ($surface -ceq 'MCP') { $case.stdinAttempts = [int](-not $pendingFault) }
            Test-Scenario $case
            $count++
        }
        foreach ($kind in @('local refusal', 'failed discovery', 'server refusal')) {
            foreach ($defect in @('none', 'outcome', 'exit or flags', 'request facts', 'response provenance', 'diagnostic', 'diagnostic type')) {
                $sent = $kind -ceq 'server refusal'
                $timingCount = if ($sent) {
                    if ($action.rpc -ceq 'ConnectToSpatialAnalyzer') { 7 } elseif ($sdkRpc) { 6 } else { 5 }
                } elseif ($kind -ceq 'local refusal') { 0 } else { 1 }
                Test-Scenario @{ name = "$($action.rpc) $kind with $defect over $surface"; run = $action.run; surface = $surface
                    setup = @{ app = $(if ($sdkRpc) { 'RUNNING' } else { 'NOT_RUNNING' })
                        owner = $(if ($sdkRpc) { 'EXTERNAL' } else { 'NONE' })
                        unsentConnect = $sent -and $action.rpc -ceq 'ConnectToSpatialAnalyzer'; timingRpc = $action.rpc
                        timingEdit = { param($Envelope, $Change)
                            if ($sent) {
                                $Change.status = 'ABORTED'; $Envelope.transport.status = 'ABORTED'
                                $Envelope.outcome = 'lifecycle_refused'; $Envelope.exit_code = 13
                                $kindPrefix = if ($sdkRpc) { 'SPATIAL_ANALYZER_SDK_LIFECYCLE_FAILURE_KIND_' }
                                    else { 'SPATIAL_ANALYZER_LIFECYCLE_FAILURE_KIND_' }
                                $Envelope.data.request.acceptance = 'not_accepted'; $Envelope.data.request.completion = $null
                                $Envelope.data.request.effect = if ($action.rpc -ceq 'ConnectToSpatialAnalyzer') { 'not_reached' } else { 'reached' }
                                $Envelope.data.request.evidence = 'lifecycle_error'; $Envelope.data.state_source = 'lifecycle_error'
                                $Envelope.data.request.failure_kind = $kindPrefix + 'STATE_CONFLICT'
                                $Envelope.data.request.recovery_guidance = 'LIFECYCLE_RECOVERY_GUIDANCE_REFRESH_STATE'
                                $Envelope.failure = @{ source = 'server'; diagnostic_code = if ($sdkRpc) { 'sdk-lifecycle-transition-in-progress' }
                                    else { 'application-lifecycle-transition-in-progress' } }
                            } else {
                                $Envelope.outcome = if ($kind -ceq 'local refusal') { 'rejected_locally' } else { 'server_unreachable' }
                                $Envelope.exit_code = if ($kind -ceq 'local refusal') { 3 } else { 4 }
                                $Envelope.failure = if ($kind -ceq 'local refusal') { @{ source = 'cli'; diagnostic_code = 'lifecycle-not-allowed' } }
                                    else { @{ source = 'transport'; diagnostic_code = 'transport-unavailable' } }
                                $Envelope.data.request = @{ rpc = $action.rpc; request_sent = $false; evidence = 'cli'; acceptance = 'not_accepted' }
                                $Envelope.data.state_source = $null; $Envelope.data.server_info_read = $null
                                $Envelope.data.sdk_state = $null; $Envelope.data.spatial_analyzer_state = $null
                                $Envelope.server = $null; $Envelope.data.server_info = $null
                                if ($kind -ceq 'local refusal') { $Envelope.data.grpc_requests = @(); $Envelope.transport = $null }
                                else {
                                    $Envelope.data.grpc_requests = @($Envelope.data.grpc_requests[0])
                                    $Envelope.data.grpc_requests[0].status = 'UNAVAILABLE'
                                    $Envelope.transport = $Envelope.data.grpc_requests[0]
                                }
                            }
                            switch -CaseSensitive ($defect) {
                                'outcome' { $Envelope.outcome = 'lifecycle_outcome_unknown' }
                                'exit or flags' { $Envelope.exit_code = 16 }
                                'request facts' { $Envelope.data.request.completion = 'unknown' }
                                'response provenance' { $Envelope.data.state_source = 'response' }
                                'diagnostic' { $Envelope.failure.diagnostic_code = 'lifecycle-evidence-conflict' }
                                'diagnostic type' { $Envelope.failure.diagnostic_code = @($Envelope.failure.diagnostic_code) }
                            }
                        } }
                    check = $(if ($sent) { 'command_outcome' } else { 'server_identity' })
                    changes = $action.changes; secondary = ''; handoffReads = 1; mpCalls = $mpCalls
                    failedTimingCount = $timingCount }
                $count++
            }
        }
        foreach ($replyKind in @('reported failure', 'reported success with bad timings', 'unknown outcome', 'missing outcome',
            'non-string outcome', 'unreadable reply', 'missing reply')) {
            $reported = switch -CaseSensitive ($replyKind) {
                'reported failure' { 'lifecycle_outcome_unknown' }
                'reported success with bad timings' { 'succeeded' }
            }
            Test-Scenario @{ name = "$($action.rpc) $replyKind over $surface"; run = $action.run; surface = $surface
                setup = @{ app = $(if ($sdkRpc) { 'RUNNING' } else { 'NOT_RUNNING' })
                    owner = $(if ($sdkRpc) { 'EXTERNAL' } else { 'NONE' })
                    uncertainRpc = $action.rpc; uncertainCode = 16; timingRpc = $action.rpc
                    missingReply = $replyKind -ceq 'missing reply'; unreadableReply = $replyKind -ceq 'unreadable reply'
                    timingEdit = { param($Envelope)
                        switch -CaseSensitive ($replyKind) {
                            'reported success with bad timings' { $Envelope.outcome = 'succeeded'; $Envelope.data.grpc_requests = $null }
                            'unknown outcome' { $Envelope.outcome = $unsafe }
                            'missing outcome' { $null = $Envelope.Remove('outcome') }
                            'non-string outcome' { $Envelope.outcome = @('lifecycle_outcome_unknown') }
                        }
                    } }
                check = $(if ($replyKind -cin @('reported success with bad timings', 'unreadable reply', 'missing reply')) { 'response' }
                    else { 'command_outcome' })
                changes = $action.changes; secondary = ''; handoffReads = 1; mpCalls = $mpCalls
                failureMessage = $(if ($reported) { " The CLI reported outcome '$reported' for '$label'. Do not send it again." }
                    else { " Outcome unresolved for '$label'. Do not send it again." }) }
            $count++
        }
    }
    if ($surface -ceq 'MCP') {
        Test-Scenario @{ name = 'Start pending write fails after Launch over MCP'; run = 'B'; surface = 'MCP'
            setup = @{ failProgress = 'briosa_start_spatial_analyzer_sdk'; mcpBoundary = 'briosa_start_spatial_analyzer_sdk' }
            check = 'progress_write'; changes = $launch; secondary = ''; handoffReads = 0
            lastCommand = 'briosa_start_spatial_analyzer_sdk'; failureMessage = ''; stdinAttempts = 0 }
        $count++
    }
    foreach ($foreignOutcome in @('rejected_locally', 'server_unreachable', 'lifecycle_refused')) {
        Test-Scenario @{ name = "status cannot report $foreignOutcome for a change over $surface"; run = 'A'; surface = $surface
            check = 'command_outcome'; changes = ''; secondary = ''; handoffReads = 0
            failedTimingCount = 4; failureMessage = ''
            lastCommand = $(if ($surface -ceq 'CLI') { 'lifecycle status' } else { 'briosa_lifecycle_status' })
            setup = @{ app = 'RUNNING'; owner = 'EXTERNAL'; timingEdit = { param($Envelope)
                $Envelope.outcome = $foreignOutcome
                $Envelope.exit_code = switch -CaseSensitive ($foreignOutcome) {
                    'rejected_locally' { 3 }
                    'server_unreachable' { 4 }
                    'lifecycle_refused' { 13 }
                }
                $Envelope.data.request = @{ rpc = 'StartSpatialAnalyzerSdk'; request_sent = $foreignOutcome -ceq 'lifecycle_refused'
                    acceptance = 'not_accepted' }
            } } }
        $count++
    }
    foreach ($transition in @(
        @{ rpc = 'LaunchSpatialAnalyzer'; changes = $launch; diagnostic = 'spatial-analyzer-already-running'; guidance = 'REFRESH_STATE' },
        @{ rpc = 'LaunchSpatialAnalyzer'; changes = $launch; diagnostic = 'sdk-state-prevents-spatial-analyzer-launch'; guidance = 'STOP_SDK_FIRST' },
        @{ rpc = 'CloseOwnedSpatialAnalyzer'; changes = $close; diagnostic = 'application-generation-stale'; guidance = 'REFRESH_STATE' }
    )) {
        foreach ($ownedStarting in @($false, $true)) {
            Test-Scenario @{ name = "$($transition.diagnostic) with STARTING owned=$ownedStarting over $surface"
                run = 'B'; surface = $surface; check = 'command_outcome'; changes = $transition.changes; secondary = ''
                handoffReads = 1
                failedTimingCount = 5
                setup = @{ timingRpc = $transition.rpc; timingEdit = { param($Envelope, $Change)
                    $Envelope.outcome = 'lifecycle_refused'; $Envelope.exit_code = 13
                    $Change.status = if ($transition.rpc -ceq 'CloseOwnedSpatialAnalyzer') { 'ABORTED' } else { 'FAILED_PRECONDITION' }
                    $Envelope.transport.status = $Change.status
                    $Envelope.failure = @{ source = 'server'; diagnostic_code = $transition.diagnostic }
                    $Envelope.data.request.acceptance = 'not_accepted'; $Envelope.data.request.completion = $null
                    $Envelope.data.request.effect = 'not_reached'; $Envelope.data.request.evidence = 'lifecycle_error'
                    $Envelope.data.request.failure_kind = 'SPATIAL_ANALYZER_LIFECYCLE_FAILURE_KIND_STATE_CONFLICT'
                    $Envelope.data.request.recovery_guidance = 'LIFECYCLE_RECOVERY_GUIDANCE_' + $transition.guidance
                    $Envelope.data.state_source = 'lifecycle_error'
                    $Envelope.data.spatial_analyzer_state.application_state = 'SPATIAL_ANALYZER_APPLICATION_STATE_STARTING'
                    $Envelope.data.spatial_analyzer_state.diagnostic_code = 'spatial-analyzer-starting'
                    $Envelope.data.spatial_analyzer_state.application_generation = 73
                    $Envelope.data.spatial_analyzer_state.ownership = if ($ownedStarting) { 'SPATIAL_ANALYZER_OWNERSHIP_SERVER_LAUNCHED' }
                        else { 'SPATIAL_ANALYZER_OWNERSHIP_NONE' }
                } } }
            $count++
        }
    }
}
foreach ($action in @(@{ rpc = 'LaunchSpatialAnalyzer'; changes = $launch }, @{ rpc = 'CloseOwnedSpatialAnalyzer'; changes = $close })) {
    Test-Scenario @{ name = "$($action.rpc) supplies an SDK snapshot"; run = 'B'; check = 'command_outcome'
        changes = $action.changes; secondary = ''; handoffReads = 1
        setup = @{ timingRpc = $action.rpc; timingEdit = { param($Envelope)
            if ($Envelope.data.request.rpc -eq 'CloseOwnedSpatialAnalyzer') {
                # Even a coherent stopped snapshot is an unexpected member.
                $Envelope.data.sdk_state = @{
                    sdk_state = 'SPATIAL_ANALYZER_SDK_STATE_STOPPED'; state_revision = '5'; ready_for_mp = $false
                    connection_state = $Envelope.data.server_info.spatial_analyzer_connection_state
                    execution_readiness_state = $Envelope.data.server_info.spatial_analyzer_execution_readiness_state
                    recovery_state = 'SPATIAL_ANALYZER_SDK_RECOVERY_STATE_NOT_REQUIRED'
                }
                return
            }
            $info = $Envelope.data.server_info
            $info.worker_state = 'WORKER_RUNTIME_STATE_READY'
            $info.ready_for_mp = $true
            $info.spatial_analyzer_connection_state = 'SPATIAL_ANALYZER_CONNECTION_STATE_CONNECTED'
            $info.spatial_analyzer_execution_readiness_state = 'SPATIAL_ANALYZER_EXECUTION_READINESS_STATE_EXECUTION_READY'
            $identity = @{ version = '2024.1.0508.5'; source = 'RUNTIME_IDENTITY_EVIDENCE_SOURCE_RUNTIME_VERIFICATION'
                match_state = 'RUNTIME_IDENTITY_MATCH_STATE_EXACT_MATCH' }
            $info.activated_sdk_identity = $identity
            $info.connected_spatial_analyzer_identity = $identity
            $Envelope.data.sdk_state = @{
                sdk_state = 'SPATIAL_ANALYZER_SDK_STATE_READY'; state_revision = '5'; sdk_generation = 19
                ready_for_mp = $true; connection_state = $info.spatial_analyzer_connection_state
                execution_readiness_state = $info.spatial_analyzer_execution_readiness_state
                recovery_state = 'SPATIAL_ANALYZER_SDK_RECOVERY_STATE_NOT_REQUIRED'
            }
        } } }
    $count++
}

# Exercise the real wire and process boundary with inert process and stdin
# sinks. A mutation below the scenario's Transport callback still reaches this check.
& {
    $RunState = @{}
    $processes = [Collections.Generic.List[object]]::new()
    $productionProcess = (Get-Command Invoke-CliLifecycleProcess).ScriptBlock
    function Invoke-CliLifecycleProcess($Info, [int]$TimeoutSeconds) {
        & $productionProcess $Info $TimeoutSeconds -StartProcess {
            param($StartInfo)
            $processes.Add(@($StartInfo.ArgumentList))
            $json = [IO.StreamReader]::new([IO.MemoryStream]::new([Text.Encoding]::UTF8.GetBytes('{}')))
            [pscustomobject]@{ StandardOutput = $json; StandardError = [IO.StreamReader]::new([IO.MemoryStream]::new())
                ExitCode = 0 } |
                Add-Member ScriptMethod WaitForExit { param($Ms) $true } -PassThru |
                Add-Member ScriptMethod Dispose {} -PassThru
        }
    }
    $mcpInput = [IO.StringWriter]::new()
    $wire = @{ exe = Join-Path $scratch 'inert-cli.exe'; endpoint = $endpoint; run = 'A'; local_app_data = $profileFixture
        mcp = @{ StandardInput = $mcpInput; StandardOutput = [IO.StringReader]::new('{"jsonrpc":"2.0","id":2,"result":{}}') } }
    $stopSpec = @{ command = 'lifecycle stop-spatial-analyzer-sdk'; rpc = 'StopSpatialAnalyzerSdk'
        tool = 'briosa_stop_spatial_analyzer_sdk' }
    $null = Invoke-CliLifecycleWire $wire 'CLI' $stopSpec @{ expected_sdk_generation = 19 } 1
    $null = Invoke-CliLifecycleWire $wire 'MCP' $stopSpec @{ expected_sdk_generation = 19 } 2
    if ($RunState.changing_dispatches -ne 2 -or $processes.Count -ne 1 -or -not $mcpInput.ToString().Contains($stopSpec.tool)) {
        throw 'The real client wire did not count both changing dispatches.'
    }
    $RunState.handoff = New-CliLifecycleHandoff
    $null = Invoke-CliLifecycleWire $wire 'CLI' @{ command = 'lifecycle status' } @{} 3
    $duplicate = New-CliLifecycleStartInfo $wire.exe @('lifecycle', 'stop-spatial-analyzer-sdk', '--allow', 'sdk-lifecycle',
        '--endpoint', $endpoint, '--expected-sdk-generation', '19') $profileFixture
    Assert-Rejected { Invoke-CliLifecycleProcess $duplicate 1 } 'CLI lifecycle check failed.'
    $sent = $mcpInput.ToString()
    Assert-Rejected {
        Invoke-CliLifecycleMcpMessage $wire 'tools/call' @{ name = $stopSpec.tool; arguments = @{} } 0
    } 'CLI lifecycle check failed.'
    if ($processes.Count -ne 2 -or $RunState.changing_dispatches -ne 2 -or
        ($processes[1] -join ' ') -cne "lifecycle status --endpoint $endpoint" -or $mcpInput.ToString() -cne $sent) {
        throw 'A handoff sent a change to an actual wire sink.'
    }
}
$count++

# No licensed run of this check has been made on this target. The guides must say
# so, and must not report a run or link to a licensed record that does not exist.
$docPins = [ordered]@{
    'operations/briosa-cli.md' = @(
        'Both licensed runs await separate authorization and have not been run.',
        'No licensed run of the CLI or MCP server on SpatialAnalyzer `2024.1.0508.5` has been made.'
    )
    'operations/briosa-mcp.md' = @(
        'Both licensed runs await separate authorization and have not been run.'
    )
    'testing/licensed-cli-lifecycle.md' = @(
        'Both licensed runs await separate authorization and have not been run.'
    )
}
# The runner writes briosa-cli-lifecycle-licensed-<id>.json and .progress.jsonl, and a
# published summary is named cli-lifecycle-licensed-<date>.md. A file or link whose name
# contains cli-lifecycle-licensed, in any case, is a licensed record. The result wording
# is best effort: the linked sentence, run A or run B passed, and both runs passed.
$assertNoLicensedRun = {
    param([string]$Docs)
    foreach ($document in $docPins.Keys) {
        $guide = (Get-Content -Raw -LiteralPath (Join-Path $Docs $document)) -replace '\s+', ' '
        if ($guide.Contains('Both authorized', [StringComparison]::Ordinal) -or
            (Test-CliSmokeText $guide '(?i)(?:\]\([^)]*|evidence/[^\s)]*)cli-lifecycle-licensed') -or
            (Test-CliSmokeText $guide '(?i)(?:\brun [ab] (?:and run [ab] )?passed\b|\bboth runs passed\b|both runs of the \[licensed check\]\([^)]*\) passed)')) {
            throw "Lifecycle documentation '$document' reports a licensed run that has not been made on this target."
        }
        foreach ($sentence in $docPins[$document]) {
            if (-not $guide.Contains($sentence, [StringComparison]::Ordinal)) {
                throw "Lifecycle documentation '$document' must state that both licensed runs await separate authorization."
            }
        }
    }
    if (@(Get-ChildItem -LiteralPath (Join-Path $Docs 'testing') -Recurse -File |
            Where-Object { $_.Name.IndexOf('cli-lifecycle-licensed', [StringComparison]::OrdinalIgnoreCase) -ge 0 }).Count -ne 0) {
        throw 'No licensed CLI lifecycle record exists for this target, so none may be committed before a run.'
    }
    $docPins.Count + 1
}
$count += & $assertNoLicensedRun (Join-Path $targetRoot 'docs')

# The same guard on a copy of the three documents: it must refuse a runner-named record
# file, a link to one, and each result wording while the pending sentence stays.
$docsFixture = Join-Path $scratch 'docs'
$resetDocsFixture = {
    if ([IO.Directory]::Exists($docsFixture)) { [IO.Directory]::Delete($docsFixture, $true) }
    foreach ($document in $docPins.Keys) {
        $copy = Join-Path $docsFixture $document
        $null = [IO.Directory]::CreateDirectory((Split-Path -Parent $copy))
        [IO.File]::Copy((Join-Path $targetRoot "docs/$document"), $copy)
    }
}
& $resetDocsFixture
$null = & $assertNoLicensedRun $docsFixture
$count++
foreach ($name in @('briosa-cli-lifecycle-licensed-0123abcd.json', 'briosa-cli-lifecycle-licensed-0123abcd.progress.jsonl',
        'CLI-Lifecycle-Licensed-2026-12-04.md')) {
    & $resetDocsFixture
    $null = [IO.Directory]::CreateDirectory((Join-Path $docsFixture 'testing/evidence'))
    [IO.File]::WriteAllText((Join-Path $docsFixture "testing/evidence/$name"), '{}')
    Assert-Rejected { & $assertNoLicensedRun $docsFixture } 'No licensed CLI lifecycle record exists for this target'
    $count++
}
foreach ($record in @($false, $true)) {
    & $resetDocsFixture
    $link = '[record](../testing/evidence/briosa-cli-lifecycle-licensed-0123abcd.json)'
    [IO.File]::AppendAllText((Join-Path $docsFixture 'operations/briosa-cli.md'), "`nThe $link is committed.`n")
    if ($record) {
        $null = [IO.Directory]::CreateDirectory((Join-Path $docsFixture 'testing/evidence'))
        [IO.File]::WriteAllText((Join-Path $docsFixture 'testing/evidence/briosa-cli-lifecycle-licensed-0123abcd.json'), '{}')
    }
    Assert-Rejected { & $assertNoLicensedRun $docsFixture } "Lifecycle documentation 'operations/briosa-cli.md' reports a licensed run"
    $count++
}
foreach ($wording in @('CLI lifecycle run A passed, 20 steps.', 'CLI lifecycle run B passed, 8 steps.', 'Both runs passed.')) {
    & $resetDocsFixture
    [IO.File]::AppendAllText((Join-Path $docsFixture 'operations/briosa-mcp.md'), "`n$wording`n")
    Assert-Rejected { & $assertNoLicensedRun $docsFixture } "Lifecycle documentation 'operations/briosa-mcp.md' reports a licensed run"
    $count++
}
$procedure = Get-Content -Raw -LiteralPath (Join-Path $targetRoot 'docs/testing/licensed-cli-lifecycle.md')
if (-not (Test-CliSmokeText $procedure '(?m)^.*New-WindowsPackage\.ps1 -Version 0\.13\.0.*\(\.\./\.\./\.\./\.\./README\.md#build-a-target\)') -or
    -not (Test-CliSmokeText (Get-Content -Raw -LiteralPath (Join-Path $targetRoot '../../README.md')) '(?m)^## Build a target\r?$')) {
    throw 'The pre-tag package command must link to the repository build requirements.'
}
$count++
$cliGuide = Get-Content -Raw -LiteralPath (Join-Path $targetRoot 'docs/operations/briosa-cli.md')
if (-not $cliGuide.Contains('servers older than the one selected for the licensed check.') -or
    -not $procedure.Contains("establish that the run's own client process has exited before making a manual change.") -or
    -not $procedure.Contains('Briosa.Cli.exe lifecycle status --endpoint <server-address>') -or
    -not $procedure.Contains('ownership, and generations with the journal before choosing a manual action.') -or
    -not $procedure.Contains('A new status read does not resolve an earlier ambiguous command.')) {
    throw 'Lifecycle documentation must describe the read-only handoff and the planned licensed server.'
}
$count++
Write-Host "Passed $count offline CLI lifecycle checks."
