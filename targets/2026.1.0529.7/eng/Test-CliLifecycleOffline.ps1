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

# Load only orchestration functions from the real entry. The callbacks below
# have no package, evidence writer or network transport.
foreach ($name in @('Invoke-CliLifecycleEntry', 'Test-CliLifecycleConsole',
        'Read-CliLifecycleConsent', 'Invoke-CliLifecyclePhases')) {
    $definition = $ast.Find({ param($Node) $Node -is [Management.Automation.Language.FunctionDefinitionAst] -and
        $Node.Name -ceq $name }, $false)
    if (-not $definition) { throw "Missing authorization boundary $name." }
    . ([scriptblock]::Create($definition.Extent.Text))
}
foreach ($case in @(
    @{ licensed = $false; station = $true; error = 'Not started. Pass -ConfirmLicensedSpatialAnalyzerTest' },
    @{ licensed = $true; station = $false; error = 'Not started. Review the four station preconditions' }
)) {
    $dispatch = @{ count = 0 }
    Assert-Rejected { Invoke-CliLifecycleEntry $case.licensed $case.station { $dispatch.count++ } } $case.error
    if ($dispatch.count -ne 0) { throw 'A missing authorization switch reached the fake dispatch.' }
    $count++
}
foreach ($case in @(
    @{ answer = $null; read = 1 }, @{ answer = 'wrong'; read = 1 },
    @{ answer = 'CONFIRM'; redirected = $true; read = 0 },
    @{ answer = 'CONFIRM'; buffered = $true; read = 0 },
    @{ answer = 'CONFIRM'; switches = @('-NoProfile', '-NonI'); read = 0 },
    @{ answer = 'CONFIRM'; read = 1; accepted = $true }
)) {
    $dispatch = @{ cli = 0; mcp = 0; read = 0 }
    $phases = @{
        Run = 'A'
        Cli = { $dispatch.cli++ }
        Consent = {
            Read-CliLifecycleConsent -CanRead {
                Test-CliLifecycleConsole ([bool]$case.redirected) $true 'ConsoleHost' $case.switches { $case.buffered }
            } -Read { $dispatch.read++; $case.answer }
        }
        Mcp = { $dispatch.mcp++ }
    }
    $orchestrate = { Invoke-CliLifecycleEntry $true $true { Invoke-CliLifecyclePhases @phases } }
    if ($case.accepted) { & $orchestrate }
    else { Assert-Rejected $orchestrate 'MCP confirmation was withheld.' }
    if ($dispatch.cli -ne 1 -or $dispatch.mcp -ne [int][bool]$case.accepted -or $dispatch.read -ne $case.read) {
        throw 'Midpoint consent dispatched or read input outside its authorized phase.'
    }
    $count++
}

$endpoint = 'http://127.0.0.1:1'
$targetRoot = Split-Path -Parent $PSScriptRoot
$scratch = Join-Path $targetRoot "artifacts/cli-lifecycle-$([guid]::NewGuid().ToString('N'))"
$packageFixture = Join-Path $scratch 'package'
$null = [IO.Directory]::CreateDirectory((Join-Path $packageFixture 'desktop'))
$manifestFixture = [ordered]@{
    spatialAnalyzerTarget = '2026.1.0529.7'; runtimeIdentifier = 'win-x64'; protocolPackage = 'briosa'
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
    interop_fingerprint = 'sha256:' + ('b' * 64); spatial_analyzer_target = '2026.1.0529.7'
}
$unsafe = 'private/raw-job-text'
$transport = {
    param($Surface, $Spec, $Arguments, $Id)
    $rpc = $Spec.rpc
    if ($rpc) { $fixture.changes.Add($rpc) }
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
                if ($fixture.failConnect) {
                    if ($fixture.replaceSdk) { $fixture.sdkGeneration = 20 }
                    if ($fixture.externalApp) { $fixture.owner = 'EXTERNAL' }
                    if ($fixture.replaceApp) { $fixture.appGeneration = 73 }
                } else { $fixture.sdk = 'READY' }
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
            $failure = @{ source = 'server'; diagnostic_code = $unsafe; message = $unsafe }
            $methodStatus = 'FAILED_PRECONDITION'
            if ($rpc -ceq 'CloseOwnedSpatialAnalyzer' -and $fixture.closeObservedExit) {
                $methodStatus = 'DEADLINE_EXCEEDED'
                $failure.diagnostic_code = 'spatial-analyzer-shutdown-timeout'
                $facts.effect = 'reached'
            }
            if ($rpc -ceq 'StopSpatialAnalyzerSdk' -and -not $fixture.leaveSdk) { $facts.effect = 'reached' }
            if ($rpc -ceq 'ConnectToSpatialAnalyzer' -and $fixture.refusal) {
                $exitCode = 13; $outcome = 'lifecycle_refused'
                $facts.acceptance = 'not_accepted'; $facts.completion = $null; $facts.effect = 'invented'
            }
        }
    }
    elseif ($Spec.command -ceq 'lifecycle status' -and $fixture.rejectedRead) {
        $exitCode = 3
        $outcome = 'rejected_locally'
        $failure = @{ source = 'cli'; diagnostic_code = 'lifecycle-state-not-understood' }
    }
    $ready = $fixture.sdk -ceq 'READY'
    $statusRead = $Spec.command -ceq 'lifecycle status'
    if ($ready -and $statusRead -and $fixture.replaceBeforeCall) { $fixture.appGeneration = 71 }
    $contradict = ($statusRead -and $fixture.contradictInitial -and $fixture.changes.Count -eq 0) -or
        ($rpc -ceq 'StopSpatialAnalyzerSdk' -and $fixture.contradictStopReply) -or
        ($statusRead -and $fixture.contradictAfterStop -and $fixture.changes.Contains('StopSpatialAnalyzerSdk')) -or
        ($statusRead -and $fixture.contradictCleanup -and $fixture.changes.Contains('ConnectToSpatialAnalyzer'))
    $sdkObserved = if ($contradict) { 'STOPPED' } else { $fixture.sdk }
    $connection = if ($ready -or $contradict -or ($rpc -ceq 'StartSpatialAnalyzerSdk' -and $fixture.wrongStart)) {
        'SPATIAL_ANALYZER_CONNECTION_STATE_CONNECTED'
    } else { 'SPATIAL_ANALYZER_CONNECTION_STATE_DISCONNECTED' }
    $identity = if ($fixture.attested) {
        @{ version = $package.spatial_analyzer_target; source = 'RUNTIME_IDENTITY_EVIDENCE_SOURCE_OPERATOR_ATTESTATION'; match_state = 'RUNTIME_IDENTITY_MATCH_STATE_EXACT_MATCH' }
    } elseif ($ready) {
        @{ version = $package.spatial_analyzer_target; source = 'RUNTIME_IDENTITY_EVIDENCE_SOURCE_RUNTIME_VERIFICATION'; match_state = 'RUNTIME_IDENTITY_MATCH_STATE_EXACT_MATCH' }
    } else {
        @{ source = 'RUNTIME_IDENTITY_EVIDENCE_SOURCE_UNAVAILABLE'; match_state = 'RUNTIME_IDENTITY_MATCH_STATE_UNAVAILABLE' }
    }
    $activated = if ($fixture.sdk -ceq 'STOPPED' -or ($ready -and $fixture.missingReadyIdentity)) {
        @{ source = 'RUNTIME_IDENTITY_EVIDENCE_SOURCE_UNAVAILABLE'; match_state = 'RUNTIME_IDENTITY_MATCH_STATE_UNAVAILABLE' }
    } else {
        @{ version = $package.spatial_analyzer_target; source = 'RUNTIME_IDENTITY_EVIDENCE_SOURCE_RUNTIME_VERIFICATION'; match_state = 'RUNTIME_IDENTITY_MATCH_STATE_EXACT_MATCH' }
    }
    if ($fixture.activationMismatch -and $fixture.sdk -cne 'STOPPED') {
        $activated.version = '2024.1.0508.5'
        $activated.match_state = 'RUNTIME_IDENTITY_MATCH_STATE_MISMATCH'
    }
    if ($fixture.connectedMismatch -and $fixture.changes.Contains('ConnectToSpatialAnalyzer')) {
        $identity = @{ version = '2024.1.0508.5'; source = 'RUNTIME_IDENTITY_EVIDENCE_SOURCE_RUNTIME_VERIFICATION'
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
            server_info_read = if ($rpc) { 'after_request' } else { 'before_request' }
            server_info = @{ ready_for_mp = $ready; connected_spatial_analyzer_identity = $identity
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
                elseif ($fixture.app -ceq 'EXITED') { 'owned-spatial-analyzer-exited' }
                elseif ($fixture.app -ceq 'NOT_RUNNING') { 'spatial-analyzer-not-running' }
                elseif ($fixture.owner -ceq 'EXTERNAL') { 'external-spatial-analyzer-running' }
                else { 'spatial-analyzer-running' }
            }
        }
    }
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
            mp_execution = @{ state = 'MP_EXECUTION_STATE_SUCCEEDED'; mp_result_code = 2 } }
        if ($fixture.unknownMp) {
            $exitCode = 10; $envelope.exit_code = 10; $envelope.outcome = 'completion_evidence_unavailable'
        }
    }
    if ($fixture.missingReply -and $rpc -ceq $fixture.uncertainRpc) { return }
    @{ envelope = $envelope; exit_code = $exitCode }
}

function Test-Scenario($Case) {
    $fixture = @{
        sdk = 'STOPPED'; app = 'NOT_RUNNING'; owner = 'NONE'; changes = [Collections.Generic.List[string]]::new()
    }
    foreach ($key in $Case.setup.Keys) { $fixture[$key] = $Case.setup[$key] }
    if ($fixture.app -ceq 'RUNNING' -and -not $fixture.appGeneration) { $fixture.appGeneration = 70 }
    $evidence = New-CliLifecycleEvidence
    $journal = [Collections.Generic.List[string]]::new()
    $scenario = @{
        Run = $Case.run; Surface = 'CLI'; Endpoint = $endpoint; Package = $package; Evidence = $evidence; Transport = $transport
        RunState = @{ external_generation = $Case.midpointPin }
        Progress = { param($Row) $journal.Add(($Row | ConvertTo-Json -Depth 10 -Compress)) }
        AfterStart = { if ($fixture.rejectProof) { throw 'Offline worker proof unavailable.' } }
    }
    try { Invoke-CliLifecycleScenario @scenario }
    catch { if (-not $evidence.failed_check) { throw } }
    $record = $evidence | ConvertTo-Json -Depth 10 -Compress
    $last = $evidence.calls[$evidence.calls.Count - 1]
    $lastCommand = if ($Case.lastCommand) { $Case.lastCommand } else { 'lifecycle status' }
    if ($evidence.failed_check -cne $Case.check -or ($fixture.changes -join ',') -cne $Case.changes -or
        $last.command -cne $lastCommand -or $journal.Count -ne (2 * $evidence.calls.Count) -or
        [int]$fixture.mpCalls -ne [int]$Case.mpCalls -or
        ($evidence.secondary_cleanup_diagnostic_codes -join ',') -cne $Case.secondary -or
        ($record + ($journal -join '')) -clike "*$unsafe*") {
        throw "Offline case '$($Case.name)' differed. Commands: $($fixture.changes -join ','). Failure: $($evidence.failed_check). Cleanup: $($evidence.secondary_cleanup_diagnostic_codes -join ',')."
    }
    if ($Case.reply) {
        $recorded = $evidence.calls[$evidence.failed_step - 1]
        foreach ($key in $Case.reply.Keys) {
            $actual = if ($key -eq 'completion') { $recorded.request.completion } else { $recorded[$key] }
            if (-not [object]::Equals($actual, $Case.reply[$key])) {
                throw "Offline case '$($Case.name)' recorded a different $key."
            }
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
    @{ name = 'unconfirmed application'; run = 'A'; setup = @{ app = 'RUNNING'; owner = 'EXTERNAL'; unconfirmed = $true }; check = 'external_spatial_analyzer_required' },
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

$cleanups = @(
    @{ name = 'abandoned Connect with reaped client'; setup = @{ abandonedConnect = $true }; check = 'response'; changes = $connect; secondary = '';
        reply = @{ duration_to_abandonment = $true; duration_ms = [long]123 } },
    @{ name = 'abandoned Connect with client exit unconfirmed'; setup = @{ abandonedConnect = $true; clientUnconfirmed = $true };
        check = 'response'; changes = $connect; secondary = ''; lastCommand = 'lifecycle connect-to-spatial-analyzer' },
    @{ name = 'missing Close reply'; setup = @{ uncertainRpc = 'CloseOwnedSpatialAnalyzer'; uncertainCode = 16; missingReply = $true }; check = 'response'; changes = $close; secondary = '' },
    @{ name = 'owned cleanup'; setup = @{ failConnect = $true }; check = 'command_outcome'; changes = $close; secondary = '' },
    @{ name = 'replacement SDK'; setup = @{ failConnect = $true; replaceSdk = $true }; check = 'command_outcome'; changes = $connect; secondary = 'owned_cleanup_sdk_stop_unconfirmed' },
    @{ name = 'external replacement app'; setup = @{ failConnect = $true; externalApp = $true }; check = 'command_outcome'; changes = $connect; secondary = 'owned_cleanup_sdk_stop_unconfirmed' },
    @{ name = 'replacement app generation'; setup = @{ failConnect = $true; replaceApp = $true }; check = 'command_outcome'; changes = $connect; secondary = 'owned_cleanup_sdk_stop_unconfirmed' },
    @{ name = 'failed Stop with confirmed shutdown'; setup = @{ failConnect = $true; failStop = $true }; check = 'command_outcome'; changes = $close; secondary = 'cleanup_stop_failed' },
    @{ name = 'failed Stop still active'; setup = @{ failConnect = $true; failStop = $true; leaveSdk = $true }; check = 'command_outcome'; changes = $stop; secondary = 'cleanup_stop_failed,owned_cleanup_sdk_stop_unconfirmed' },
    @{ name = 'failed cleanup Close still open'; setup = @{ failConnect = $true; failClose = $true; leaveApp = $true }; check = 'command_outcome'; changes = $close; secondary = 'cleanup_close_failed,owned_spatial_analyzer_did_not_close' },
    @{ name = 'failed run Close still open'; setup = @{ failClose = $true; leaveApp = $true }; check = 'command_outcome'; changes = $close; secondary = 'owned_cleanup_application_generation_required' },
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
    @{ name = 'contradictory stopped before Close'; setup = @{ contradictAfterStop = $true }; check = 'command_outcome'; changes = $stop; secondary = 'command_outcome' },
    @{ name = 'contradictory Stop reply'; setup = @{ contradictStopReply = $true }; check = 'command_outcome'; changes = $stop; secondary = '' },
    @{ name = 'contradictory stopped during cleanup'; setup = @{ failConnect = $true; contradictCleanup = $true }; check = 'command_outcome'; changes = $connect; secondary = 'command_outcome' },
    @{ name = 'activated SDK mismatch'; setup = @{ activationMismatch = $true }; check = 'command_outcome'; changes = $start; secondary = 'command_outcome' },
    @{ name = 'connected application mismatch'; setup = @{ connectedMismatch = $true; failConnect = $true }; check = 'command_outcome'; changes = $connect; secondary = 'command_outcome' },
    @{ name = 'missing activated SDK claim at readiness'; setup = @{ missingReadyIdentity = $true }; check = 'command_outcome'; changes = $connect; secondary = 'command_outcome' },
    @{ name = 'Close claims success without its effect'; setup = @{ wrongCloseEffect = $true }; check = 'owned_spatial_analyzer_did_not_close'; changes = $close; secondary = '' },
    @{ name = 'refusal with unknown effect'; setup = @{ failConnect = $true; refusal = $true }; check = 'command_outcome'; changes = $connect; secondary = '' },
    @{ name = 'malformed Start must not arm cleanup'; setup = @{ wrongStart = $true }; check = 'sdk_did_not_start_disconnected'; changes = $start; secondary = '' },
    @{ name = 'unproven worker'; setup = @{ rejectProof = $true }; check = 'after_start'; changes = $start; secondary = '' }
)
foreach ($case in $cleanups) {
    $case.run = 'B'
    Test-Scenario $case
    $count++
}
Test-Scenario @{ name = 'external application left alone'; run = 'A'; setup = @{ app = 'RUNNING'; owner = 'EXTERNAL'; failConnect = $true }
    check = 'command_outcome'; changes = 'StartSpatialAnalyzerSdk,ConnectToSpatialAnalyzer,StopSpatialAnalyzerSdk'; secondary = '' }
$count++
foreach ($case in @(
    @{ name = 'MP unknown despite completed disposition'; setup = @{ unknownMp = $true }; check = 'command_outcome'; mpCalls = 1 },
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
Write-Host "Passed $count offline CLI lifecycle checks."
