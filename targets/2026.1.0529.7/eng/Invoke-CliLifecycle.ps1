# The scenario runner takes a transport and a progress sink. Only the reviewed
# licensed entry point creates a licensed record. Fake fixtures use memory.
function Read-CliLifecyclePackage([string]$PackageRoot, [System.Management.Automation.SemanticVersion]$MinimumVersion) {
    Assert-NoReparsePoint $PackageRoot
    $checksumFile = Get-Item -LiteralPath (Join-Path $PackageRoot 'files.sha256') -Force
    if ($checksumFile -isnot [IO.FileInfo] -or ($checksumFile.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'The package checksum file is unavailable.'
    }
    $checksums = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($line in [IO.File]::ReadAllLines($checksumFile.FullName)) {
        if ($line -cnotmatch '\A([0-9A-Fa-f]{64})  ([^\x00-\x1f\\:]+)\z' -or
            -not $checksums.TryAdd($Matches[2], $Matches[1])) {
            throw 'The package checksum list is invalid.'
        }
    }
    # Verify a bijection with the actual tree. Walk directories individually so
    # that no reparse point or checksum-supplied path is followed.
    $files = [ordered]@{}
    $required = @('Briosa.Cli.exe', 'Briosa.Server.exe', 'manifest.json')
    $directories = [Collections.Generic.Stack[IO.DirectoryInfo]]::new()
    $directories.Push([IO.DirectoryInfo]::new($PackageRoot))
    while ($directories.Count -gt 0) {
        foreach ($item in $directories.Pop().EnumerateFileSystemInfos()) {
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'The package contains a reparse point.' }
            if ($item -is [IO.DirectoryInfo]) { $directories.Push($item); continue }
            $file = [IO.Path]::GetRelativePath($PackageRoot, $item.FullName).Replace('\', '/')
            if ($file -ceq 'files.sha256') { continue }
            $expected = $null
            if (-not $checksums.Remove($file, [ref]$expected)) { throw 'A package file is missing from the checksum list.' }
            $hash = (Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash
            if (-not [string]::Equals($expected, $hash, [StringComparison]::OrdinalIgnoreCase)) {
                throw 'Package file checksum did not match.'
            }
            if ($file -cin $required) { $files[$file] = [ordered]@{ sha256 = $hash } }
        }
    }
    if ($checksums.Count -ne 0 -or $files.Count -ne $required.Count) { throw 'A required package file is unavailable.' }
    $files['files.sha256'] = [ordered]@{ sha256 = (Get-FileHash -LiteralPath $checksumFile.FullName -Algorithm SHA256).Hash }
    $manifest = ConvertFrom-CliSmokeJson ([IO.File]::ReadAllText((Join-Path $PackageRoot 'manifest.json')))
    $version = $null
    $versionPattern = '\A(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})(?:-(?:0|[1-9][0-9]*|[0-9]*[A-Za-z-][0-9A-Za-z-]*)(?:\.(?:0|[1-9][0-9]*|[0-9]*[A-Za-z-][0-9A-Za-z-]*))*)?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?\z'
    if (-not (Test-CliSmokeEqual $manifest.spatialAnalyzerTarget '2026.1.0529.7') -or
        -not (Test-CliSmokeEqual $manifest.runtimeIdentifier 'win-x64') -or
        -not (Test-CliSmokeEqual $manifest.protocolPackage 'briosa') -or
        $manifest.briosaVersion -isnot [string] -or $manifest.briosaVersion.Length -gt 128 -or
        -not (Test-CliSmokeText $manifest.briosaVersion $versionPattern) -or
        -not [System.Management.Automation.SemanticVersion]::TryParse($manifest.briosaVersion, [ref]$version) -or
        -not (Test-CliSmokeText $manifest.sourceRevision '\A[0-9a-f]{40}\z') -or
        -not (Test-CliSmokeText $manifest.interopFingerprint '\Asha256:[0-9A-Fa-f]{64}\z')) {
        throw 'The package manifest is invalid.'
    }
    if ($MinimumVersion -and $version.CompareTo($MinimumVersion) -lt 0) { throw 'Package predates the connected version probe.' }
    @{
        files = $files
        identity = [ordered]@{
            briosa_version = $manifest.briosaVersion
            source_revision = $manifest.sourceRevision
            interop_fingerprint = $manifest.interopFingerprint
            spatial_analyzer_target = '2026.1.0529.7'
        }
    }
}

function Get-CliLifecyclePublishedPackage($Identity) {
    # The full version is used for the wire comparison. Only its numeric
    # release is publishable. The source revision and hashes identify the build.
    [ordered]@{
        briosa_version = if (Test-CliSmokeText $Identity.briosa_version '\A[0-9]{1,9}\.[0-9]{1,9}\.[0-9]{1,9}(?:[-+]|\z)') {
            ($Identity.briosa_version -split '[-+]', 2)[0]
        }
        source_revision = $Identity.source_revision
        interop_fingerprint = $Identity.interop_fingerprint
        spatial_analyzer_target = $Identity.spatial_analyzer_target
    }
}

function Get-CliLifecycleGeneration($Value) {
    if ((Test-CliSmokeInteger $Value) -and $Value -gt 0 -and $Value -le [int]::MaxValue) {
        [int]$Value
    }
}

function Get-CliLifecycleDiagnostic($Value) {
    # Exact, reviewed literals for the requests in this check. Never publish
    # a server diagnostic verbatim just because it has a low-entropy shape.
    Get-CliSmokeToken $Value @(
        'activated-sdk-version-mismatch', 'application-generation-stale',
        'application-lifecycle-caller-stopped-waiting', 'application-lifecycle-request-withdrawn',
        'application-lifecycle-transition-in-progress', 'connect-ex-failed', 'connect-ex-timeout',
        'connect-ex-unavailable', 'execution-readiness-probe-failed', 'execution-readiness-probe-mp-failed',
        'execution-readiness-probe-output-invalid', 'execution-readiness-probe-rejected',
        'execution-readiness-probe-timeout', 'external-spatial-analyzer-unconfirmed',
        'lifecycle-application-not-identified', 'lifecycle-evidence-conflict', 'lifecycle-generation-not-read',
        'lifecycle-not-allowed', 'lifecycle-operator-action-required', 'lifecycle-read-failed',
        'lifecycle-server-too-old', 'lifecycle-state-not-understood', 'mp-command-failed',
        'operation-policy-denied', 'runtime-identity-not-ready', 'sa-modal-dialog-open',
        'sdk-already-active', 'sdk-already-connected', 'sdk-client-activation-failed',
        'sdk-connection-failed', 'sdk-connection-not-ready', 'sdk-generation-stale',
        'sdk-lifecycle-caller-stopped-waiting', 'sdk-lifecycle-request-withdrawn',
        'sdk-lifecycle-transition-in-progress', 'sdk-must-be-stopped-first', 'sdk-not-running',
        'sdk-operator-action-required', 'sdk-state-prevents-spatial-analyzer-launch',
        'spatial-analyzer-already-running', 'spatial-analyzer-application-not-found',
        'spatial-analyzer-close-not-accepted', 'spatial-analyzer-executable-invalid',
        'spatial-analyzer-exited-during-startup', 'spatial-analyzer-file-version-mismatch',
        'spatial-analyzer-installation-ambiguous', 'spatial-analyzer-installation-not-found',
        'spatial-analyzer-launch-failed', 'spatial-analyzer-not-owned', 'spatial-analyzer-shutdown-timeout',
        'spatial-analyzer-startup-timeout', 'worker-startup-failed', 'worker-startup-timeout',
        'worker-stop-ack-timeout', 'worker-stop-exit-timeout', 'worker-termination-unconfirmed',
        'worker-watchdog-timeout')
}

function Get-CliLifecycleIdentity($Identity) {
    if ($Identity -isnot [Collections.IDictionary]) { return }
    [ordered]@{
        version = if (Test-CliSmokeText $Identity.version '\A[0-9]{4}(\.[0-9]{1,10}){3}\z') { $Identity.version }
        source = if (Test-CliSmokeText $Identity.source '\ARUNTIME_IDENTITY_EVIDENCE_SOURCE_(UNSPECIFIED|UNAVAILABLE|OPERATOR_ATTESTATION|RUNTIME_VERIFICATION)\z') { $Identity.source }
        match_state = if (Test-CliSmokeText $Identity.match_state '\ARUNTIME_IDENTITY_MATCH_STATE_(UNSPECIFIED|UNAVAILABLE|EXACT_MATCH|MISMATCH)\z') { $Identity.match_state }
    }
}

function Get-CliLifecycleState($Snapshot, [switch]$Application) {
    if ($Snapshot -isnot [Collections.IDictionary]) { return }
    $safe = [ordered]@{
        state_revision = if ((Test-CliSmokeText $Snapshot.state_revision '\A[1-9][0-9]{0,19}\z') -and
            [uint64]::TryParse($Snapshot.state_revision, [ref]([uint64]0))) { $Snapshot.state_revision }
        diagnostic_code = Get-CliLifecycleDiagnostic $Snapshot.diagnostic_code
    }
    if ($Application) {
        $safe.application_state = if (Test-CliSmokeText $Snapshot.application_state '\ASPATIAL_ANALYZER_APPLICATION_STATE_(UNSPECIFIED|NOT_RUNNING|STARTING|RUNNING|CLOSING|EXITED|AMBIGUOUS|FAULTED)\z') { $Snapshot.application_state }
        $safe.ownership = if (Test-CliSmokeText $Snapshot.ownership '\ASPATIAL_ANALYZER_OWNERSHIP_(UNSPECIFIED|NONE|EXTERNAL|SERVER_LAUNCHED)\z') { $Snapshot.ownership }
        $safe.application_generation = Get-CliLifecycleGeneration $Snapshot.application_generation
    }
    else {
        $safe.sdk_state = if (Test-CliSmokeText $Snapshot.sdk_state '\ASPATIAL_ANALYZER_SDK_STATE_(UNSPECIFIED|STOPPED|STARTING|RUNNING|CONNECTING|VERIFYING|READY|STOPPING|RECOVERING|FAULTED)\z') { $Snapshot.sdk_state }
        $safe.sdk_generation = Get-CliLifecycleGeneration $Snapshot.sdk_generation
        $safe.application_generation = Get-CliLifecycleGeneration $Snapshot.application_generation
        $safe.connection_state = if (Test-CliSmokeText $Snapshot.connection_state '\ASPATIAL_ANALYZER_CONNECTION_STATE_(UNSPECIFIED|DISCONNECTED|CONNECTING|CONNECTED|FAULTED|STOPPING)\z') { $Snapshot.connection_state }
        $safe.ready_for_mp = if ($Snapshot.ready_for_mp -is [bool]) { $Snapshot.ready_for_mp }
    }
    $safe
}

function Test-CliLifecycleIdentityClaim($Identity, [string]$Target) {
    if ($Identity -isnot [Collections.IDictionary]) { return $false }
    if (Test-CliSmokeEqual $Identity.source 'RUNTIME_IDENTITY_EVIDENCE_SOURCE_UNAVAILABLE') {
        return ($null -eq $Identity.version -and (Test-CliSmokeEqual $Identity.match_state 'RUNTIME_IDENTITY_MATCH_STATE_UNAVAILABLE'))
    }
    (Get-CliSmokeToken $Identity.source @('RUNTIME_IDENTITY_EVIDENCE_SOURCE_RUNTIME_VERIFICATION',
        'RUNTIME_IDENTITY_EVIDENCE_SOURCE_OPERATOR_ATTESTATION')) -and
        (Test-CliSmokeEqual $Identity.match_state 'RUNTIME_IDENTITY_MATCH_STATE_EXACT_MATCH') -and
        (Test-CliSmokeEqual $Identity.version $Target)
}

function Test-CliLifecycleCoherentState($Data, [string]$Target) {
    $sdk = $Data.sdk_state
    $app = $Data.spatial_analyzer_state
    $info = $Data.server_info
    if ($info -isnot [Collections.IDictionary] -or $info.ready_for_mp -isnot [bool] -or
        -not (Test-CliLifecycleIdentityClaim $info.activated_sdk_identity $Target) -or
        -not (Test-CliLifecycleIdentityClaim $info.connected_spatial_analyzer_identity $Target)) { return $false }
    if ($info.ready_for_mp -and
        ((-not (Test-CliSmokeEqual $info.activated_sdk_identity.version $Target)) -or
         (-not (Test-CliSmokeEqual $info.connected_spatial_analyzer_identity.source 'RUNTIME_IDENTITY_EVIDENCE_SOURCE_RUNTIME_VERIFICATION')))) {
        return $false
    }

    if ($null -ne $sdk) {
        $safe = Get-CliLifecycleState $sdk
        $connected = $safe.connection_state -ceq 'SPATIAL_ANALYZER_CONNECTION_STATE_CONNECTED'
        $stopped = $safe.sdk_state -ceq 'SPATIAL_ANALYZER_SDK_STATE_STOPPED'
        if (-not $safe.state_revision -or $null -eq $safe.ready_for_mp -or
            -not [object]::Equals($safe.ready_for_mp, $info.ready_for_mp) -or
            ((-not (Test-CliSmokeEqual $info.spatial_analyzer_connection_state $safe.connection_state)) -and
             -not ($stopped -and
                   (Test-CliSmokeEqual $info.spatial_analyzer_connection_state 'SPATIAL_ANALYZER_CONNECTION_STATE_UNSPECIFIED'))) -or
            ((-not (Test-CliSmokeEqual $info.spatial_analyzer_execution_readiness_state $sdk.execution_readiness_state)) -and
             -not ($stopped -and
                   (Test-CliSmokeEqual $info.spatial_analyzer_execution_readiness_state 'SPATIAL_ANALYZER_EXECUTION_READINESS_STATE_UNSPECIFIED'))) -or
            ($null -ne $sdk.application_generation -and (-not $connected -or -not $safe.application_generation)) -or
            -not (Test-CliSmokeEqual $sdk.recovery_state 'SPATIAL_ANALYZER_SDK_RECOVERY_STATE_NOT_REQUIRED')) { return $false }
        $unverified = Test-CliSmokeEqual $sdk.execution_readiness_state 'SPATIAL_ANALYZER_EXECUTION_READINESS_STATE_UNVERIFIED'
        $executionReady = Test-CliSmokeEqual $sdk.execution_readiness_state 'SPATIAL_ANALYZER_EXECUTION_READINESS_STATE_EXECUTION_READY'
        switch -CaseSensitive ($safe.sdk_state) {
            'SPATIAL_ANALYZER_SDK_STATE_STOPPED' {
                if ($null -ne $sdk.sdk_generation -or $null -ne $sdk.application_generation -or
                    $safe.ready_for_mp -or -not $unverified -or
                    $safe.connection_state -cne 'SPATIAL_ANALYZER_CONNECTION_STATE_DISCONNECTED') { return $false }
            }
            'SPATIAL_ANALYZER_SDK_STATE_RUNNING' {
                if (-not $safe.sdk_generation -or $safe.ready_for_mp -or -not ($unverified -or ($connected -and $executionReady)) -or
                    $safe.connection_state -cnotin @('SPATIAL_ANALYZER_CONNECTION_STATE_CONNECTED',
                        'SPATIAL_ANALYZER_CONNECTION_STATE_DISCONNECTED', 'SPATIAL_ANALYZER_CONNECTION_STATE_FAULTED')) { return $false }
            }
            'SPATIAL_ANALYZER_SDK_STATE_READY' {
                if (-not $safe.sdk_generation -or -not $safe.ready_for_mp -or -not $connected -or -not $executionReady) { return $false }
            }
            default { return $false }
        }
        if ($null -ne $app -and $connected -and
            ((-not (Test-CliSmokeEqual $app.application_state 'SPATIAL_ANALYZER_APPLICATION_STATE_RUNNING')) -or
             ($safe.application_generation -and $safe.application_generation -ne (Get-CliLifecycleGeneration $app.application_generation)))) {
            return $false
        }
    }
    if ($null -ne $app) {
        $safe = Get-CliLifecycleState $app -Application
        if (-not $safe.state_revision -or $app.diagnostic_code -isnot [string]) { return $false }
        switch -CaseSensitive ($safe.application_state) {
            'SPATIAL_ANALYZER_APPLICATION_STATE_NOT_RUNNING' {
                return ($safe.ownership -ceq 'SPATIAL_ANALYZER_OWNERSHIP_NONE' -and
                    $null -eq $app.application_generation -and $app.diagnostic_code -ceq 'spatial-analyzer-not-running')
            }
            'SPATIAL_ANALYZER_APPLICATION_STATE_RUNNING' {
                return ($safe.application_generation -and
                    (($safe.ownership -ceq 'SPATIAL_ANALYZER_OWNERSHIP_EXTERNAL' -and
                      $app.diagnostic_code -cin @('external-spatial-analyzer-running', 'external-spatial-analyzer-unconfirmed')) -or
                     ($safe.ownership -ceq 'SPATIAL_ANALYZER_OWNERSHIP_SERVER_LAUNCHED' -and
                      $app.diagnostic_code -cin @('spatial-analyzer-running', 'spatial-analyzer-close-not-accepted'))))
            }
            'SPATIAL_ANALYZER_APPLICATION_STATE_EXITED' {
                return ($safe.application_generation -and $safe.ownership -ceq 'SPATIAL_ANALYZER_OWNERSHIP_NONE' -and
                    $app.diagnostic_code -cin @('owned-spatial-analyzer-exited', 'external-spatial-analyzer-exited', 'spatial-analyzer-exited-during-startup'))
            }
            default { return $false }
        }
    }
    return $true
}

function Invoke-CliLifecycleScenario {
    param(
        [string]$Run,
        [string]$Surface,
        [string]$Endpoint,
        [Collections.IDictionary]$Package,
        [Collections.IDictionary]$Evidence,
        [scriptblock]$Transport,
        [scriptblock]$Progress = {},
        [scriptblock]$AfterStart = {},
        [scriptblock]$EndMcp = {},
        [hashtable]$RunState = @{},
        [switch]$ObserveOnly
    )

    Set-StrictMode -Off
    $ErrorActionPreference = 'Stop'
    $sdkService = '/briosa.SpatialAnalyzerSdkLifecycle'
    $appService = '/briosa.SpatialAnalyzerLifecycle'
    $operation = 'analysis_operations.get_number_of_collections'
    $status = @{ command = 'lifecycle status'; tool = 'briosa_lifecycle_status'; method = "$appService/GetSpatialAnalyzerState" }
    $start = @{ command = 'lifecycle start-spatial-analyzer-sdk'; tool = 'briosa_start_spatial_analyzer_sdk'; rpc = 'StartSpatialAnalyzerSdk'; method = "$sdkService/StartSpatialAnalyzerSdk" }
    $connect = @{ command = 'lifecycle connect-to-spatial-analyzer'; tool = 'briosa_connect_to_spatial_analyzer'; rpc = 'ConnectToSpatialAnalyzer'; method = "$sdkService/ConnectToSpatialAnalyzer" }
    $stop = @{ command = 'lifecycle stop-spatial-analyzer-sdk'; tool = 'briosa_stop_spatial_analyzer_sdk'; rpc = 'StopSpatialAnalyzerSdk'; method = "$sdkService/StopSpatialAnalyzerSdk" }
    $launch = @{ command = 'lifecycle launch-spatial-analyzer'; rpc = 'LaunchSpatialAnalyzer'; method = "$appService/LaunchSpatialAnalyzer" }
    $close = @{ command = 'lifecycle close-owned-spatial-analyzer'; rpc = 'CloseOwnedSpatialAnalyzer'; method = "$appService/CloseOwnedSpatialAnalyzer" }
    $describe = @{ command = 'ops describe'; tool = 'briosa_describe_operation'; method = '/briosa.DiscoveryService/ListCapabilities'; operation_id = $operation }
    $call = @{ command = 'call'; tool = 'briosa_query'; method = '/briosa.AnalysisOperations/GetNumberOfCollections'; operation_id = $operation }
    $state = @{ check = 'response'; uncertain = $false; sent = @{}; attachment = $null; cleanup = $false }
    $sdkPin = $null
    $appPin = $null

    function Assert-LifecycleCheck([string]$Name, [bool]$Passed) {
        $state.check = $Name
        $Evidence.checks.Add([ordered]@{ step = $Evidence.calls.Count; name = $Name; passed = $Passed })
        if (-not $Passed) { throw 'CLI lifecycle check failed.' }
    }

    function Test-ServerIdentity($Envelope) {
        $server = $Envelope.server
        [object]::Equals($server.verified, $true) -and [object]::Equals($server.execution_supported, $true) -and
            (Test-CliSmokeEqual $Envelope.endpoint $Endpoint) -and
            (Test-CliSmokeEqual $server.protocol_package 'briosa') -and
            (Test-CliSmokeEqual $server.spatial_analyzer_target $Package.spatial_analyzer_target) -and
            (Test-CliSmokeEqual $server.briosa_version $Package.briosa_version) -and
            (Test-CliSmokeEqual $server.source_revision $Package.source_revision) -and
            (Test-CliSmokeEqual $server.interop_fingerprint $Package.interop_fingerprint)
    }

    function Test-McpResultFlags($Result, [bool]$IsError, [bool]$DoNotRetry) {
        [object]::Equals($Result.is_error, $IsError) -and
            [object]::Equals($Result.envelope.mcp.is_error, $IsError) -and
            [object]::Equals($Result.envelope.mcp.do_not_retry, $DoNotRetry)
    }

    function Invoke-LifecycleStep($Spec, $Arguments = @{}, [string]$OnSurface = $Surface) {
        $previouslyUncertain = $state.uncertain
        $state.check = 'progress_write'
        $row = [ordered]@{
            step = $Evidence.calls.Count + 1
            surface = $OnSurface
            command = if ($OnSurface -ceq 'MCP') { $Spec.tool } else { $Spec.command }
            operation_id = $Spec.operation_id
            cleanup = $state.cleanup
            expected_sdk_generation = $Arguments.expected_sdk_generation
            expected_application_generation = $Arguments.expected_application_generation
            outcome = 'response_unavailable'
            exit_code = $null
            duration_ms = $null
            duration_to_abandonment = $false
            transport = $null
            diagnostic_code = $null
            request = $null
            sdk_state = $null
            spatial_analyzer_state = $null
            server_info = $null
            mp_code = $null
            disposition = if ($Spec.command -ceq 'call') { 'outcome-unknown' }
        }
        if ($Spec.rpc -and $state.sent.ContainsKey($Spec.rpc)) {
            throw 'The changing command was already issued in this phase.'
        }
        $Evidence.calls.Add($row)
        & $Progress $row
        if ($Spec.rpc) { $state.sent[$Spec.rpc] = $true }
        if ($Spec.rpc -or $Spec.command -ceq 'call') {
            $state.unresolved = if ($Spec.command -ceq 'call') { $Spec.operation_id } else { $row.command }
        }
        $state.uncertain = $true
        $state.check = 'response'
        $timer = [Diagnostics.Stopwatch]::StartNew()
        $abandonedAt = $null
        try { $result = & $Transport $OnSurface $Spec $Arguments $row.step }
        catch {
            $result = $null
            $abandonedAt = $_.Exception.Data['duration_to_abandonment']
            if ($_.Exception.Data['client_exit_unconfirmed']) { $RunState.client_exit_unconfirmed = $true }
        }
        $row.duration_to_abandonment = $null -ne $abandonedAt
        $row.duration_ms = if ($row.duration_to_abandonment) { $abandonedAt } else { $timer.ElapsedMilliseconds }
        # Project any future per-request measurements from this reply here.
        $envelope = $result.envelope
        $facts = $envelope.data.request
        $info = $envelope.data.server_info
        $row.outcome = Get-CliSmokeToken $envelope.outcome @('succeeded', 'rejected_locally', 'usage_error', 'server_unreachable',
            'server_incompatible', 'lifecycle_refused', 'lifecycle_failed', 'lifecycle_continuing', 'lifecycle_outcome_unknown',
            'not_started', 'invalid_request', 'started_outcome_unknown', 'completion_evidence_unavailable',
            'mp_failed', 'partial_success', 'outputs_incomplete', 'output_write_failed', 'internal_error')
        if (-not $row.outcome) { $row.outcome = 'response_unavailable' }
        $row.exit_code = if ((Test-CliSmokeInteger $result.exit_code) -and $result.exit_code -ge 0 -and $result.exit_code -le [int]::MaxValue) {
            $result.exit_code
        }
        $statuses = @('OK','CANCELLED','UNKNOWN','INVALID_ARGUMENT','DEADLINE_EXCEEDED','NOT_FOUND','ALREADY_EXISTS',
            'PERMISSION_DENIED','RESOURCE_EXHAUSTED','FAILED_PRECONDITION','ABORTED','OUT_OF_RANGE','UNIMPLEMENTED',
            'INTERNAL','UNAVAILABLE','DATA_LOSS','UNAUTHENTICATED')
        $row.transport = [ordered]@{
            method = Get-CliSmokeToken $envelope.transport.method @(
                $Spec.method, "$sdkService/GetSpatialAnalyzerSdkState", "$appService/GetSpatialAnalyzerState",
                '/briosa.DiscoveryService/GetServerInfo', '/briosa.DiscoveryService/ListCapabilities')
            status = Get-CliSmokeToken $envelope.transport.status $statuses
        }
        $row.diagnostic_code = Get-CliLifecycleDiagnostic $envelope.failure.diagnostic_code
        if ($Spec.rpc) {
            $row.request = [ordered]@{
                rpc = $Spec.rpc
                request_sent = if ($facts.request_sent -is [bool]) { $facts.request_sent }
                acceptance = Get-CliSmokeToken $facts.acceptance @('accepted','not_accepted','unknown')
                completion = Get-CliSmokeToken $facts.completion @('ended','continuing','server_stopped_waiting','unknown')
                effect = Get-CliSmokeToken $facts.effect @('reached','not_reached','unknown')
                evidence = Get-CliSmokeToken $facts.evidence @('response','lifecycle_error','cli')
                deadline_milliseconds = if ((Test-CliSmokeInteger $facts.deadline_milliseconds) -and
                    $facts.deadline_milliseconds -gt 0 -and $facts.deadline_milliseconds -le [uint32]::MaxValue) { $facts.deadline_milliseconds }
            }
        }
        $row.sdk_state = Get-CliLifecycleState $envelope.data.sdk_state
        $row.spatial_analyzer_state = Get-CliLifecycleState $envelope.data.spatial_analyzer_state -Application
        if ($info -is [Collections.IDictionary]) {
            $row.server_info = [ordered]@{
                ready_for_mp = if ($info.ready_for_mp -is [bool]) { $info.ready_for_mp }
                activated_sdk_identity = Get-CliLifecycleIdentity $info.activated_sdk_identity
                connected_spatial_analyzer_identity = Get-CliLifecycleIdentity $info.connected_spatial_analyzer_identity
            }
        }
        $mp = $envelope.execution.mp_execution
        $code = $mp.mp_result_code
        if ((Test-CliSmokeInteger $code) -and $code -ge [int]::MinValue -and $code -le [int]::MaxValue) { $row.mp_code = $code }
        if ($Spec.command -ceq 'call') {
            if (Test-CliSmokeEqual $envelope.execution.disposition 'EXECUTION_DISPOSITION_NOT_STARTED') { $row.disposition = 'not-started' }
            if (Test-CliSmokeEqual $envelope.execution.disposition 'EXECUTION_DISPOSITION_COMPLETED') { $row.disposition = 'completed' }
        }
        if (Test-ServerIdentity $envelope) { $Evidence.server = Get-CliLifecyclePublishedPackage $Package }

        # Write only projected values, including for failures and malformed replies.
        $state.check = 'progress_write'
        & $Progress $row
        Assert-LifecycleCheck 'response' ($envelope -is [Collections.IDictionary] -and
            (Test-CliSmokeInteger $envelope.envelope_version) -and $envelope.envelope_version -eq 1 -and
            (Test-CliSmokeEqual $envelope.command $Spec.command) -and
            $(if ($OnSurface -ceq 'MCP') { -not $envelope.Contains('exit_code') }
                else { (Test-CliSmokeInteger $envelope.exit_code) -and $row.exit_code -eq $envelope.exit_code }))
        Assert-LifecycleCheck 'server_identity' (Test-ServerIdentity $envelope)
        if ($OnSurface -ceq 'MCP') {
            $attachment = $envelope.mcp.session.attachment_id
            Assert-LifecycleCheck 'mcp_session_attached' ((Test-CliSmokeEqual $envelope.mcp.tool $Spec.tool) -and
                (Test-CliSmokeEqual $envelope.mcp.session.state 'attached') -and
                (Test-CliSmokeText $attachment '\A[0-9a-f]{16}\z') -and
                ($null -eq $state.attachment -or (Test-CliSmokeEqual $state.attachment $attachment)))
            $state.attachment = $attachment
        }
        $successful = ($OnSurface -ceq 'MCP' -or $row.exit_code -eq 0) -and $row.outcome -ceq 'succeeded' -and
            $row.transport.method -ceq $Spec.method -and $row.transport.status -ceq 'OK' -and $null -eq $envelope.failure
        if ($OnSurface -ceq 'MCP') {
            $successful = $successful -and (Test-McpResultFlags $result $false $false)
        }
        if ($Spec.rpc) {
            $sdkRequest = $Spec.method.StartsWith($sdkService + '/', [StringComparison]::Ordinal)
            $snapshot = if ($sdkRequest) { $envelope.data.sdk_state } else { $envelope.data.spatial_analyzer_state }
            $coherent = $null -ne $snapshot -and (Test-CliLifecycleCoherentState $envelope.data $Package.spatial_analyzer_target)
            $identified = (Test-CliSmokeEqual $facts.rpc $Spec.rpc) -and
                (Test-CliSmokeInteger $envelope.data.lifecycle_version) -and $envelope.data.lifecycle_version -eq 1 -and
                $null -eq $envelope.execution -and ($facts.request_sent -is [bool])
            $ended = $identified -and $facts.request_sent -and $row.transport.method -ceq $Spec.method -and
                $row.request.acceptance -ceq 'accepted' -and $row.request.completion -ceq 'ended'
            $successful = $successful -and $coherent -and $ended -and $row.request.effect -ceq 'reached' -and
                $row.request.evidence -ceq 'response' -and (Test-CliSmokeEqual $envelope.data.state_source 'response')
            $effectReached = switch -CaseSensitive ($Spec.rpc) {
                'StartSpatialAnalyzerSdk' { $snapshot.sdk_state -cin @('SPATIAL_ANALYZER_SDK_STATE_RUNNING', 'SPATIAL_ANALYZER_SDK_STATE_READY') }
                'ConnectToSpatialAnalyzer' { $snapshot.ready_for_mp -eq $true -and $snapshot.sdk_generation -eq $Arguments.expected_sdk_generation }
                'StopSpatialAnalyzerSdk' { Test-SdkStopped $snapshot }
                'LaunchSpatialAnalyzer' { Test-AppRunning $snapshot 'SERVER_LAUNCHED' }
                'CloseOwnedSpatialAnalyzer' { Test-AppClosed $snapshot }
            }
            $effect = if ($effectReached) { 'reached' } else { 'not_reached' }
            $typedFailure = $coherent -and $row.request.effect -ceq $effect -and
                $row.transport.status -and $row.transport.status -cne 'OK' -and
                (Test-CliSmokeEqual $envelope.failure.source 'server') -and
                $row.request.evidence -ceq 'lifecycle_error' -and (Test-CliSmokeEqual $envelope.data.state_source 'lifecycle_error')
            $refused = $identified -and $typedFailure -and $row.outcome -ceq 'lifecycle_refused' -and
                $facts.request_sent -and $row.transport.method -ceq $Spec.method -and
                $row.request.acceptance -ceq 'not_accepted' -and $null -eq $facts.completion -and
                $(if ($OnSurface -ceq 'MCP') { Test-McpResultFlags $result $true $false } else { $row.exit_code -eq 13 })
            $notSent = $identified -and -not $facts.request_sent -and $row.request.acceptance -ceq 'not_accepted' -and
                $row.request.evidence -ceq 'cli' -and $null -eq $facts.completion -and $null -eq $facts.effect -and
                (Test-CliLifecycleCoherentState $envelope.data $Package.spatial_analyzer_target) -and
                $(if ($OnSurface -ceq 'MCP') {
                    $row.outcome -cin @('rejected_locally', 'server_unreachable') -and (Test-McpResultFlags $result $true $false)
                } else {
                    ($row.outcome -ceq 'rejected_locally' -and $row.exit_code -eq 3) -or
                        ($row.outcome -ceq 'server_unreachable' -and $row.exit_code -eq 4)
                })
            $failed = $ended -and $typedFailure -and $row.outcome -ceq 'lifecycle_failed' -and
                $row.request.effect -cin @('reached', 'not_reached') -and
                $(if ($OnSurface -ceq 'MCP') { Test-McpResultFlags $result $false $true } else { $row.exit_code -eq 14 })
            # A successful envelope still needs the command-specific effect
            # check before its generation can be used or cleanup can proceed.
            if ($row.exit_code -cnotin @(15, 16) -and ($refused -or $notSent -or $failed)) { Confirm-LifecycleResult }
        }
        elseif ($Spec.command -ceq 'call') {
            $successful = $successful -and
                (Test-CliSmokeEqual $envelope.data.operation.operation_id $Spec.operation_id) -and
                [object]::Equals($envelope.execution.request_sent, $true) -and
                (Test-CliSmokeEqual $envelope.execution.disposition_source 'grpc_ok') -and
                (Test-CliSmokeEqual $envelope.execution.completion_evidence 'available') -and
                $row.disposition -ceq 'completed' -and $row.mp_code -eq 2 -and
                (Test-CliSmokeEqual $mp.state 'MP_EXECUTION_STATE_SUCCEEDED')
            if ($successful) { Confirm-LifecycleResult }
        }
        elseif ($Spec.command -ceq 'lifecycle status') {
            $successful = $successful -and (Test-CliSmokeInteger $envelope.data.lifecycle_version) -and
                $envelope.data.lifecycle_version -eq 1 -and $null -eq $facts -and $null -eq $envelope.execution -and
                (Test-CliSmokeEqual $envelope.data.state_source 'read') -and
                (Test-CliSmokeEqual $envelope.data.server_info_read 'before_request') -and
                $null -ne $row.sdk_state -and $null -ne $row.spatial_analyzer_state -and
                (Test-CliLifecycleCoherentState $envelope.data $Package.spatial_analyzer_target)
        }
        Assert-LifecycleCheck 'command_outcome' $successful
        if (-not $Spec.rpc -and $Spec.command -cne 'call') { $state.uncertain = $previouslyUncertain }
        $envelope.data
    }

    function Confirm-LifecycleResult {
        $state.uncertain = $false
        $state.unresolved = $null
    }

    function Test-SdkStopped($Sdk) {
        (Test-CliSmokeEqual $Sdk.sdk_state 'SPATIAL_ANALYZER_SDK_STATE_STOPPED') -and
            $null -eq $Sdk.sdk_generation -and [object]::Equals($Sdk.ready_for_mp, $false)
    }

    function Test-AppRunning($App, [string]$Ownership) {
        (Test-CliSmokeEqual $App.application_state 'SPATIAL_ANALYZER_APPLICATION_STATE_RUNNING') -and
            (Test-CliSmokeEqual $App.ownership "SPATIAL_ANALYZER_OWNERSHIP_$Ownership") -and
            -not (Test-CliSmokeEqual $App.diagnostic_code 'external-spatial-analyzer-unconfirmed')
    }

    function Test-AppPinned($App) {
        $ownership = if ($Run -ceq 'A') { 'EXTERNAL' } else { 'SERVER_LAUNCHED' }
        $appPin -and (Test-AppRunning $App $ownership) -and
            (Get-CliLifecycleGeneration $App.application_generation) -eq $appPin
    }

    function Test-PinnedReady($Data) {
        (Test-CliSmokeEqual $Data.sdk_state.sdk_state 'SPATIAL_ANALYZER_SDK_STATE_READY') -and
            (Get-CliLifecycleGeneration $Data.sdk_state.sdk_generation) -eq $sdkPin -and
            (Get-CliLifecycleGeneration $Data.sdk_state.application_generation) -eq $appPin
    }

    function Test-AppAbsent($App) {
        (Test-CliSmokeEqual $App.application_state 'SPATIAL_ANALYZER_APPLICATION_STATE_NOT_RUNNING') -and
            (Test-CliSmokeEqual $App.ownership 'SPATIAL_ANALYZER_OWNERSHIP_NONE') -and $null -eq $App.application_generation
    }

    function Test-AppClosed($App) {
        (Test-AppAbsent $App) -or ($appPin -and
            (Test-CliSmokeEqual $App.application_state 'SPATIAL_ANALYZER_APPLICATION_STATE_EXITED') -and
            (Test-CliSmokeEqual $App.ownership 'SPATIAL_ANALYZER_OWNERSHIP_NONE') -and
            (Test-CliSmokeEqual $App.diagnostic_code 'owned-spatial-analyzer-exited') -and
            (Get-CliLifecycleGeneration $App.application_generation) -eq $appPin)
    }

    function Invoke-CheckedStop([string]$OnSurface = $Surface) {
        $stopped = Invoke-LifecycleStep $stop @{ expected_sdk_generation = $sdkPin } -OnSurface $OnSurface
        Assert-LifecycleCheck 'sdk_stopped' (Test-SdkStopped $stopped.sdk_state)
        Confirm-LifecycleResult
    }

    function Invoke-CheckedClose([string]$OnSurface = $Surface) {
        $closed = Invoke-LifecycleStep $close @{ expected_application_generation = $appPin } -OnSurface $OnSurface
        Assert-LifecycleCheck 'owned_spatial_analyzer_did_not_close' (Test-AppClosed $closed.spatial_analyzer_state)
        Confirm-LifecycleResult
    }

    function Invoke-LifecycleCleanup {
        $state.cleanup = $true
        $RunState.station_state_unconfirmed = $true
        if ($RunState.client_exit_unconfirmed) { return }
        try {
            $observed = Invoke-LifecycleStep $status -OnSurface CLI
            $RunState.station_state_unconfirmed = $false
            if ($state.uncertain) { return } # A read is for the operator's handoff only.
            $sdk = $observed.sdk_state
            if (-not (Test-SdkStopped $sdk)) {
                $canStop = $sdkPin -and (Get-CliLifecycleGeneration $sdk.sdk_generation) -eq $sdkPin -and
                    $sdk.sdk_state -is [string] -and $sdk.sdk_state -cin @('SPATIAL_ANALYZER_SDK_STATE_RUNNING', 'SPATIAL_ANALYZER_SDK_STATE_READY') -and
                    (Test-AppPinned $observed.spatial_analyzer_state) -and
                    ((-not (Test-CliSmokeEqual $sdk.connection_state 'SPATIAL_ANALYZER_CONNECTION_STATE_CONNECTED')) -or
                     (Get-CliLifecycleGeneration $sdk.application_generation) -eq $appPin) -and
                    -not $state.sent.ContainsKey($stop.rpc)
                Assert-LifecycleCheck 'owned_cleanup_sdk_stop_unconfirmed' $canStop
                $RunState.station_state_unconfirmed = $true
                try { Invoke-CheckedStop CLI }
                catch { $Evidence.secondary_cleanup_diagnostic_codes.Add('cleanup_stop_failed') }
                if ($RunState.client_exit_unconfirmed) { return }
                $observed = Invoke-LifecycleStep $status -OnSurface CLI
                $RunState.station_state_unconfirmed = $false
                if ($state.uncertain) { return }
                Assert-LifecycleCheck 'owned_cleanup_sdk_stop_unconfirmed' (Test-SdkStopped $observed.sdk_state)
            }
            if ($Run -ceq 'B' -and -not (Test-AppClosed $observed.spatial_analyzer_state)) {
                $app = $observed.spatial_analyzer_state
                $canClose = (Test-AppPinned $app) -and -not $state.sent.ContainsKey($close.rpc)
                Assert-LifecycleCheck 'owned_cleanup_application_generation_required' $canClose
                $RunState.station_state_unconfirmed = $true
                try {
                    Invoke-CheckedClose CLI
                }
                catch { $Evidence.secondary_cleanup_diagnostic_codes.Add('cleanup_close_failed') }
                if ($RunState.client_exit_unconfirmed) { return }
                $observed = Invoke-LifecycleStep $status -OnSurface CLI
                $RunState.station_state_unconfirmed = $false
                Assert-LifecycleCheck 'owned_spatial_analyzer_did_not_close' (Test-AppClosed $observed.spatial_analyzer_state)
            }
        }
        catch { $Evidence.secondary_cleanup_diagnostic_codes.Add($state.check) }
    }

    function Stop-PhaseClient {
        if ($Surface -cne 'MCP' -or $state.mcpEnded) { return }
        $state.mcpEnded = $true
        & $EndMcp
    }

    try {
        $before = Invoke-LifecycleStep $status
        Assert-LifecycleCheck 'sdk_stopped' ((Test-SdkStopped $before.sdk_state) -and
            [object]::Equals($before.server_info.ready_for_mp, $false))
        Assert-LifecycleCheck 'connected_spatial_analyzer_attestation_not_absent' (
            -not (Test-CliSmokeEqual $before.server_info.connected_spatial_analyzer_identity.source 'RUNTIME_IDENTITY_EVIDENCE_SOURCE_OPERATOR_ATTESTATION'))
        if ($Run -ceq 'A') {
            $appPin = Get-CliLifecycleGeneration $before.spatial_analyzer_state.application_generation
            Assert-LifecycleCheck 'external_spatial_analyzer_required' ((Test-AppPinned $before.spatial_analyzer_state) -and
                (-not $RunState.external_generation -or $RunState.external_generation -eq $appPin))
            $RunState.external_generation = $appPin
            if ($ObserveOnly) { return }
            $description = Invoke-LifecycleStep $describe
            Assert-LifecycleCheck 'read_only_operation_admitted' (
                (Test-CliSmokeEqual $description.operation.operation_id $operation) -and
                (Test-CliSmokeEqual $description.operation.tier 'read_only') -and
                (Test-CliSmokeEqual $description.operation.admission 'OPERATION_ADMISSION_ADMITTED') -and
                [object]::Equals($description.operation.served_by_call, $true))
        }
        else {
            Assert-LifecycleCheck 'owned_scenario_requires_no_spatial_analyzer' (Test-AppAbsent $before.spatial_analyzer_state)
            $launched = Invoke-LifecycleStep $launch @{ start_minimized = $true }
            $app = $launched.spatial_analyzer_state
            $candidate = Get-CliLifecycleGeneration $app.application_generation
            Assert-LifecycleCheck 'spatial_analyzer_was_not_launched_owned' ($candidate -and
                (Test-AppRunning $app 'SERVER_LAUNCHED') -and (Test-CliSmokeEqual $app.diagnostic_code 'spatial-analyzer-running'))
            $appPin = $candidate
            Confirm-LifecycleResult
        }
        $started = Invoke-LifecycleStep $start
        $candidate = Get-CliLifecycleGeneration $started.sdk_state.sdk_generation
        Assert-LifecycleCheck 'sdk_did_not_start_disconnected' ($candidate -and
            (Test-CliSmokeEqual $started.sdk_state.sdk_state 'SPATIAL_ANALYZER_SDK_STATE_RUNNING') -and
            (Test-CliSmokeEqual $started.sdk_state.connection_state 'SPATIAL_ANALYZER_CONNECTION_STATE_DISCONNECTED') -and
            [object]::Equals($started.sdk_state.ready_for_mp, $false) -and [object]::Equals($started.server_info.ready_for_mp, $false) -and
            (Test-CliSmokeEqual $started.server_info_read 'after_request'))
        $state.check = 'after_start'
        # The packaged fixture proves the worker image before it can Connect.
        # If that proof fails, leave the state to the harness that owns the server.
        & $AfterStart
        $sdkPin = $candidate
        Confirm-LifecycleResult
        $identity = $started.server_info.connected_spatial_analyzer_identity
        Assert-LifecycleCheck 'connected_spatial_analyzer_attestation_not_absent' (
            (Test-CliSmokeEqual $identity.source 'RUNTIME_IDENTITY_EVIDENCE_SOURCE_UNAVAILABLE') -and
            (Test-CliSmokeEqual $identity.match_state 'RUNTIME_IDENTITY_MATCH_STATE_UNAVAILABLE') -and $null -eq $identity.version)
        $pin = @{ expected_sdk_generation = $sdkPin }
        $ready = Invoke-LifecycleStep $connect $pin
        Assert-LifecycleCheck 'sdk_did_not_become_execution_ready' (
            (Test-PinnedReady $ready) -and (Test-CliSmokeEqual $ready.server_info_read 'after_request'))
        Confirm-LifecycleResult
        if ($Run -ceq 'A') {
            $state.uncertain = $true
            $beforeCall = Invoke-LifecycleStep $status
            Assert-LifecycleCheck 'sdk_did_not_become_execution_ready' (
                (Test-PinnedReady $beforeCall) -and (Test-AppPinned $beforeCall.spatial_analyzer_state))
            $null = Invoke-LifecycleStep $call
        }
        Invoke-CheckedStop
        if ($Run -ceq 'B') {
            $state.uncertain = $true
            $beforeClose = Invoke-LifecycleStep $status
            Assert-LifecycleCheck 'sdk_stopped' (Test-SdkStopped $beforeClose.sdk_state)
            $app = $beforeClose.spatial_analyzer_state
            Assert-LifecycleCheck 'spatial_analyzer_was_not_launched_owned' (Test-AppPinned $app)
            Invoke-CheckedClose
        }
        $after = Invoke-LifecycleStep $status
        Assert-LifecycleCheck 'sdk_stopped' (Test-SdkStopped $after.sdk_state)
        $expectedApplication = if ($Run -ceq 'B') {
            Test-AppAbsent $after.spatial_analyzer_state
        } else {
            Test-AppPinned $after.spatial_analyzer_state
        }
        Assert-LifecycleCheck 'final_application_state' $expectedApplication
        $state.check = 'mcp_cleanup'
        Stop-PhaseClient
    }
    catch {
        $Evidence.failed_check = $state.check
        $Evidence.failed_step = $Evidence.calls.Count
        try { Stop-PhaseClient }
        catch {
            $state.uncertain = $true
            $Evidence.secondary_cleanup_diagnostic_codes.Add('mcp_cleanup')
        }
        if ($Evidence.failed_check -ceq 'mcp_cleanup') { $state.uncertain = $true }
        if ($state.sent.Count -gt 0) { Invoke-LifecycleCleanup }
        $RunState.unresolved = $state.unresolved
        throw "CLI lifecycle check failed at '$($Evidence.failed_check)'."
    }
}

function New-CliLifecycleStartInfo([string]$Exe, [string[]]$Arguments, [string]$LocalAppData) {
    $info = [Diagnostics.ProcessStartInfo]::new($Exe)
    $info.WorkingDirectory = [IO.Path]::GetDirectoryName($Exe)
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.StandardOutputEncoding = [Text.UTF8Encoding]::new($false, $true)
    $info.Environment['LOCALAPPDATA'] = $LocalAppData
    $info.Environment['USERPROFILE'] = [IO.Directory]::GetParent($LocalAppData).Parent.FullName
    foreach ($name in @('DOTNET_ROOT', 'DOTNET_ROOT_X64', 'DOTNET_ROOT(x86)')) {
        $null = $info.Environment.Remove($name)
    }
    foreach ($argument in $Arguments) { $info.ArgumentList.Add($argument) }
    $info
}

function Invoke-CliLifecycleProcess($Info, [int]$TimeoutSeconds) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $child = [Diagnostics.Process]::Start($Info)
    try {
        $output = $child.StandardOutput.ReadToEndAsync()
        $errors = $child.StandardError.BaseStream.CopyToAsync([IO.Stream]::Null)
        if (-not $child.WaitForExit($TimeoutSeconds * 1000)) { throw [TimeoutException]::new('CLI child timed out.') }
        $drain = [TimeSpan]::FromSeconds(2)
        $null = $errors.WaitAsync($drain).GetAwaiter().GetResult()
        @{
            text = $output.WaitAsync($drain).GetAwaiter().GetResult()
            exit_code = $child.ExitCode
        }
    }
    catch {
        if (-not $child.HasExited -or $_.Exception.GetBaseException() -is [TimeoutException]) {
            $_.Exception.Data['duration_to_abandonment'] = $timer.ElapsedMilliseconds
        }
        if (-not (Stop-OwnedCliLifecycleProcess $child)) { $_.Exception.Data['client_exit_unconfirmed'] = $true }
        throw
    }
    finally { $child.Dispose() }
}

function Stop-OwnedCliLifecycleProcess([Diagnostics.Process]$Child) {
    # The handle comes from this script's Process.Start, never a PID lookup.
    try {
        if (-not $Child.HasExited) { $Child.Kill() }
        return $Child.WaitForExit(5000)
    }
    catch {
        try { return $Child.WaitForExit(5000) }
        catch { return $false }
    }
}

function Assert-CliLifecycleProfile([string]$LocalAppData) {
    $probe = New-CliLifecycleStartInfo (Join-Path $PSHOME 'pwsh.exe') @('-NoProfile', '-NonInteractive', '-Command',
        '[Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)') $LocalAppData
    $probe.WorkingDirectory = $LocalAppData
    $probe.Environment['POWERSHELL_TELEMETRY_OPTOUT'] = '1'
    $cacheBlocker = [IO.FileStream]::new((Join-Path $LocalAppData 'Microsoft'), [IO.FileMode]::CreateNew,
        [IO.FileAccess]::ReadWrite, [IO.FileShare]::None, 4096, [IO.FileOptions]::DeleteOnClose)
    try {
        $result = Invoke-CliLifecycleProcess $probe 10
        if ($result.exit_code -ne 0 -or -not [string]::Equals($result.text.Trim(), $LocalAppData, [StringComparison]::OrdinalIgnoreCase)) {
            throw 'Windows did not resolve Local AppData to the disposable CLI profile.'
        }
    }
    finally { $cacheBlocker.Dispose() }
}

function Invoke-CliLifecycleMcpMessage($Wire, [string]$Method, $Parameters, [int]$Id) {
    $request = [ordered]@{ jsonrpc = '2.0'; method = $Method }
    if ($Id -gt 0) {
        $request.id = $Id
        $request.params = $Parameters
    }
    $writeBudget = [TimeSpan]::FromSeconds(10)
    $null = $Wire.mcp.StandardInput.WriteLineAsync(($request | ConvertTo-Json -Compress -Depth 8)).
        WaitAsync($writeBudget).GetAwaiter().GetResult()
    $null = $Wire.mcp.StandardInput.FlushAsync().WaitAsync($writeBudget).GetAwaiter().GetResult()
    if ($Id -eq 0) { return }
    $line = $Wire.mcp.StandardOutput.ReadLineAsync().WaitAsync([TimeSpan]::FromSeconds(645)).GetAwaiter().GetResult()
    $reply = ConvertFrom-CliSmokeJson $line
    if ($reply -isnot [Collections.IDictionary] -or -not (Test-CliSmokeEqual $reply.jsonrpc '2.0') -or
        -not (Test-CliSmokeInteger $reply.id) -or $reply.id -ne $Id -or $reply.Contains('error') -or
        $reply.result -isnot [Collections.IDictionary]) {
        throw 'MCP response was unavailable or invalid.'
    }
    $reply.result
}

function Invoke-CliLifecycleWire($Wire, [string]$Surface, $Spec, $Arguments, [int]$Id) {
    if ($Surface -ceq 'MCP') {
        if ($Spec.operation_id) { $Arguments = @{ operation_id = $Spec.operation_id } }
        if ($Spec.command -ceq 'call') { $Arguments.request = @{} }
        $timer = [Diagnostics.Stopwatch]::StartNew()
        try {
            $result = Invoke-CliLifecycleMcpMessage $Wire 'tools/call' @{ name = $Spec.tool; arguments = $Arguments } $Id
        }
        catch {
            $failure = $_.Exception
            $failure.Data['duration_to_abandonment'] = $timer.ElapsedMilliseconds
            Stop-CliLifecycleMcp $Wire -Abandon
            if ($Wire.client_exit_unconfirmed) { $failure.Data['client_exit_unconfirmed'] = $true }
            throw
        }
        return @{ envelope = $result.structuredContent; is_error = $result.isError; exit_code = $null }
    }
    $cliArguments = @($Spec.command.Split(' ')) + @('--endpoint', $Wire.endpoint)
    if ($Spec.operation_id) { $cliArguments += $Spec.operation_id }
    if ($Spec.command -ceq 'call') { $cliArguments += @('--json', '{}') }
    if ($Spec.rpc) {
        $cliArguments += @('--allow', 'sdk-lifecycle')
        if ($Wire.run -ceq 'B') { $cliArguments += @('--allow', 'application-lifecycle') }
    }
    if ($Arguments.start_minimized) { $cliArguments += '--start-minimized' }
    if ($Arguments.expected_sdk_generation) { $cliArguments += @('--expected-sdk-generation', [string]$Arguments.expected_sdk_generation) }
    if ($Arguments.expected_application_generation) {
        $cliArguments += @('--expected-application-generation', [string]$Arguments.expected_application_generation)
    }
    $startInfo = New-CliLifecycleStartInfo $Wire.exe $cliArguments $Wire.local_app_data
    $result = Invoke-CliLifecycleProcess $startInfo 645
    $envelope = $null
    try { $envelope = ConvertFrom-CliSmokeJson $result.text }
    catch { } # Keep the process exit code, including when the envelope is absent.
    @{ envelope = $envelope; exit_code = $result.exit_code }
}

function Start-CliLifecycleMcp($Wire, $Evidence, [scriptblock]$Progress) {
    # Each of these is part of MCP setup rather than a lifecycle RPC.
    foreach ($command in @('mcp', 'initialize', 'notifications/initialized')) {
        $row = [ordered]@{
            step = $Evidence.calls.Count + 1; surface = 'MCP'; command = $command
            outcome = 'response_unavailable'; exit_code = $null; duration_ms = $null; duration_to_abandonment = $false
        }
        $Evidence.calls.Add($row)
        & $Progress $row
        $timer = [Diagnostics.Stopwatch]::StartNew()
        try {
            switch -CaseSensitive ($command) {
                'mcp' {
                    $startInfo = New-CliLifecycleStartInfo $Wire.exe @('mcp', '--allow', 'sdk-lifecycle',
                        '--endpoint', $Wire.endpoint) $Wire.local_app_data
                    $startInfo.RedirectStandardInput = $true
                    $startInfo.StandardInputEncoding = [Text.UTF8Encoding]::new($false, $true)
                    $Wire.mcp = [Diagnostics.Process]::Start($startInfo)
                    $Wire.mcp_errors = $Wire.mcp.StandardError.BaseStream.CopyToAsync([IO.Stream]::Null)
                    $row.outcome = 'launched'
                }
                'initialize' {
                    $initialized = Invoke-CliLifecycleMcpMessage $Wire 'initialize' @{
                        protocolVersion = '2025-11-25'; capabilities = @{}
                        clientInfo = @{ name = 'briosa-cli-lifecycle'; version = '1.0.0' }
                    } $row.step
                    if (-not (Test-CliSmokeEqual $initialized.protocolVersion '2025-11-25') -or
                        $initialized.capabilities.tools -isnot [Collections.IDictionary]) { throw 'MCP did not initialize.' }
                    $row.outcome = 'succeeded'
                }
                'notifications/initialized' {
                    Invoke-CliLifecycleMcpMessage $Wire $command $null 0
                    $row.outcome = 'sent'
                }
            }
        }
        catch {
            if ($Wire.mcp) {
                $row.duration_ms = $timer.ElapsedMilliseconds
                $row.duration_to_abandonment = $true
                $failure = $_.Exception
                Stop-CliLifecycleMcp $Wire -Abandon
                if ($Wire.client_exit_unconfirmed) { $failure.Data['client_exit_unconfirmed'] = $true }
            }
            throw
        }
        finally {
            if (-not $row.duration_to_abandonment) { $row.duration_ms = $timer.ElapsedMilliseconds }
            & $Progress $row
        }
    }
}

function Stop-CliLifecycleMcp($Wire, [int]$TimeoutSeconds = 10, [switch]$Abandon) {
    $child = $Wire.mcp
    try {
        if ($Abandon) {
            $Wire.client_exit_unconfirmed = -not (Stop-OwnedCliLifecycleProcess $child)
            if (-not $Wire.client_exit_unconfirmed) { $Wire.mcp_exit_code = $child.ExitCode }
            return
        }
        $child.StandardInput.Close()
        if (-not $child.WaitForExit($TimeoutSeconds * 1000)) { throw 'MCP did not exit after stdin closed.' }
        $Wire.mcp_exit_code = $child.ExitCode
        $null = $Wire.mcp_errors.WaitAsync([TimeSpan]::FromSeconds(2)).GetAwaiter().GetResult()
        if ($child.ExitCode -ne 0) { throw 'MCP exited with an error.' }
    }
    catch {
        $Wire.client_exit_unconfirmed = -not (Stop-OwnedCliLifecycleProcess $child)
        if (-not $Wire.client_exit_unconfirmed) { $Wire.mcp_exit_code = $child.ExitCode }
        else { $_.Exception.Data['client_exit_unconfirmed'] = $true }
        throw
    }
    finally {
        $child.Dispose()
        $Wire.mcp = $null
    }
}

function New-CliLifecycleEvidence {
    [ordered]@{
        server = $null
        calls = [Collections.Generic.List[object]]::new()
        checks = [Collections.Generic.List[object]]::new()
        secondary_cleanup_diagnostic_codes = [Collections.Generic.List[string]]::new()
        mcp_process_exit_code = $null
        failed_check = $null
        failed_step = $null
        passed = $false
    }
}
