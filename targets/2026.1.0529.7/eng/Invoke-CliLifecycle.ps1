# The scenario runner takes a transport and a progress sink. Only the reviewed
# licensed entry point creates a licensed record. Fake fixtures use memory.
function Read-CliLifecyclePackage([string]$PackageRoot, [System.Management.Automation.SemanticVersion]$MinimumVersion) {
    Assert-NoReparsePoint $PackageRoot
    $checksumFile = [IO.DirectoryInfo]::new($PackageRoot).EnumerateFiles() |
        Where-Object { Test-CliSmokeEqual $_.Name 'files.sha256' } | Select-Object -First 1
    if (-not $checksumFile -or
        ($checksumFile.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'The package checksum file is unavailable.'
    }
    $checksums = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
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
            if (Test-CliSmokeEqual $file 'files.sha256') { continue }
            $expected = $null
            if (-not $checksums.Remove($file, [ref]$expected)) { throw 'A package file is missing from the checksum list.' }
            $hash = (Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash
            if (-not [string]::Equals($expected, $hash, [StringComparison]::OrdinalIgnoreCase)) {
                throw 'Package file checksum did not match.'
            }
            $requiredName = Get-CliSmokeToken $file $required
            if ($requiredName) { $files[$requiredName] = [ordered]@{ sha256 = $hash } }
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

function Test-CliLifecycleSdkSnapshot($Sdk, $Safe) {
    if (-not $Safe.state_revision -or $Sdk.ready_for_mp -isnot [bool] -or
        -not $Safe.connection_state -or (Test-CliSmokeEqual $Safe.connection_state 'SPATIAL_ANALYZER_CONNECTION_STATE_UNSPECIFIED') -or
        -not $Safe.sdk_state -or (Test-CliSmokeEqual $Safe.sdk_state 'SPATIAL_ANALYZER_SDK_STATE_UNSPECIFIED') -or
        -not (Test-CliSmokeText $Sdk.recovery_state '\ASPATIAL_ANALYZER_SDK_RECOVERY_STATE_(NOT_REQUIRED|RECOVERY_AVAILABLE|OPERATOR_ACTION_REQUIRED|BLOCKED)\z') -or
        -not (Test-CliSmokeText $Sdk.execution_readiness_state '\ASPATIAL_ANALYZER_EXECUTION_READINESS_STATE_(UNVERIFIED|VERIFYING|EXECUTION_READY|COMPETING_CLIENT_SUSPECTED|OPERATOR_RECOVERY_REQUIRED)\z')) {
        return $false
    }
    if ($null -ne $Sdk.last_incident) {
        $incident = $Sdk.last_incident
        $incidentGeneration = Get-CliLifecycleGeneration $incident.sdk_generation
        if ($incident -isnot [Collections.IDictionary] -or -not $incidentGeneration -or
            ($Safe.sdk_generation -and $incidentGeneration -gt $Safe.sdk_generation) -or
            -not (Test-CliSmokeText $incident.termination_kind '\ASPATIAL_ANALYZER_SDK_TERMINATION_KIND_(START_FAILED|SDK_PROCESS_EXITED|SDK_CONNECTION_LOST|WORKER_PROCESS_EXITED|CONTROL_CHANNEL_LOST|WATCHDOG_TERMINATED)\z') -or
            ($incident.Contains('execution_disposition') -and
             -not (Test-CliSmokeText $incident.execution_disposition '\AEXECUTION_DISPOSITION_(UNSPECIFIED|NOT_STARTED|STARTED_OUTCOME_UNKNOWN|COMPLETED)\z'))) {
            return $false
        }
    }
    $stopped = Test-CliSmokeEqual $Safe.sdk_state 'SPATIAL_ANALYZER_SDK_STATE_STOPPED'
    $connected = Test-CliSmokeEqual $Safe.connection_state 'SPATIAL_ANALYZER_CONNECTION_STATE_CONNECTED'
    $ready = Test-CliSmokeEqual $Safe.sdk_state 'SPATIAL_ANALYZER_SDK_STATE_READY'
    if ($Sdk.ready_for_mp -ne $ready -or ($ready -and (-not $connected -or
        -not (Test-CliSmokeEqual $Sdk.execution_readiness_state 'SPATIAL_ANALYZER_EXECUTION_READINESS_STATE_EXECUTION_READY') -or
        -not (Test-CliSmokeEqual $Sdk.recovery_state 'SPATIAL_ANALYZER_SDK_RECOVERY_STATE_NOT_REQUIRED'))) -or
        ($null -ne $Sdk.application_generation -and (-not $connected -or -not $Safe.application_generation -or -not $Safe.sdk_generation))) {
        return $false
    }
    if ($null -ne $Sdk.sdk_generation) { return (-not $stopped -and [bool]$Safe.sdk_generation) }
    $stopped -or ((Test-CliSmokeEqual $Safe.sdk_state 'SPATIAL_ANALYZER_SDK_STATE_STOPPING') -and
        (Test-CliSmokeEqual $Safe.connection_state 'SPATIAL_ANALYZER_CONNECTION_STATE_DISCONNECTED') -and
        (Test-CliSmokeEqual $Sdk.execution_readiness_state 'SPATIAL_ANALYZER_EXECUTION_READINESS_STATE_UNVERIFIED') -and
        (Test-CliSmokeEqual $Sdk.recovery_state 'SPATIAL_ANALYZER_SDK_RECOVERY_STATE_NOT_REQUIRED') -and
        $null -eq $Sdk.last_incident)
}

function Test-CliLifecycleCoherentState($Data, [string]$Target) {
    $sdk = $Data.sdk_state
    $app = $Data.spatial_analyzer_state
    $info = $Data.server_info
    if ($info -isnot [Collections.IDictionary] -or $info.ready_for_mp -isnot [bool] -or
        -not (Test-CliLifecycleIdentityClaim $info.activated_sdk_identity $Target) -or
        -not (Test-CliLifecycleIdentityClaim $info.connected_spatial_analyzer_identity $Target)) { return $false }
    $discoveryReady = Test-CliSmokeEqual $info.spatial_analyzer_execution_readiness_state 'SPATIAL_ANALYZER_EXECUTION_READINESS_STATE_EXECUTION_READY'
    if (($info.ready_for_mp -or $discoveryReady) -and
        ((-not (Test-CliSmokeEqual $info.activated_sdk_identity.version $Target)) -or
         (-not (Test-CliSmokeEqual $info.connected_spatial_analyzer_identity.source 'RUNTIME_IDENTITY_EVIDENCE_SOURCE_RUNTIME_VERIFICATION')))) {
        return $false
    }
    $identity = $info.connected_spatial_analyzer_identity
    $legacyState = $info.connected_spatial_analyzer_version_state
    if ($null -ne $legacyState -or $null -ne $info.connected_spatial_analyzer_version) {
        $expectedLegacy = if (Test-CliSmokeEqual $identity.source 'RUNTIME_IDENTITY_EVIDENCE_SOURCE_RUNTIME_VERIFICATION') {
            'VERIFIED_MATCH'
        } elseif (Test-CliSmokeEqual $identity.source 'RUNTIME_IDENTITY_EVIDENCE_SOURCE_OPERATOR_ATTESTATION') {
            'OPERATOR_ATTESTED_MATCH'
        } else { 'UNAVAILABLE' }
        if (-not (Test-CliSmokeEqual $legacyState "CONNECTED_SPATIAL_ANALYZER_VERSION_STATE_$expectedLegacy") -or
            ($identity.version -and -not (Test-CliSmokeEqual $info.connected_spatial_analyzer_version $identity.version)) -or
            (-not $identity.version -and $info.connected_spatial_analyzer_version)) { return $false }
    }

    if ($null -ne $sdk) {
        $safe = Get-CliLifecycleState $sdk
        $connected = (Test-CliSmokeEqual $safe.connection_state 'SPATIAL_ANALYZER_CONNECTION_STATE_CONNECTED')
        $stopped = (Test-CliSmokeEqual $safe.sdk_state 'SPATIAL_ANALYZER_SDK_STATE_STOPPED')
        if (-not (Test-CliLifecycleSdkSnapshot $sdk $safe) -or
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
                    -not (Test-CliSmokeEqual $info.worker_state 'WORKER_RUNTIME_STATE_STOPPED') -or
                    (-not (Test-CliSmokeEqual $safe.connection_state 'SPATIAL_ANALYZER_CONNECTION_STATE_DISCONNECTED'))) { return $false }
            }
            'SPATIAL_ANALYZER_SDK_STATE_RUNNING' {
                if (-not $safe.sdk_generation -or $safe.ready_for_mp -or -not ($unverified -or ($connected -and $executionReady)) -or
                    -not (Test-CliSmokeEqual $info.worker_state 'WORKER_RUNTIME_STATE_READY') -or
                    (-not (Get-CliSmokeToken $safe.connection_state @('SPATIAL_ANALYZER_CONNECTION_STATE_CONNECTED',
                        'SPATIAL_ANALYZER_CONNECTION_STATE_DISCONNECTED', 'SPATIAL_ANALYZER_CONNECTION_STATE_FAULTED')))) { return $false }
            }
            'SPATIAL_ANALYZER_SDK_STATE_READY' {
                if (-not $safe.sdk_generation -or -not $safe.ready_for_mp -or -not $connected -or -not $executionReady -or
                    -not (Test-CliSmokeEqual $info.worker_state 'WORKER_RUNTIME_STATE_READY')) { return $false }
            }
            default { return $false }
        }
        if ($null -ne $app -and $connected -and
            ((-not (Test-CliSmokeEqual $app.application_state 'SPATIAL_ANALYZER_APPLICATION_STATE_RUNNING')) -or
             ($safe.application_generation -and $safe.application_generation -ne (Get-CliLifecycleGeneration $app.application_generation)))) {
            return $false
        }
    }
    elseif ($null -ne $app) {
        # Launch and Close can only run with a stopped SDK. Their discovery
        # snapshot must corroborate that even without a separate SDK member.
        if ($info.ready_for_mp -or -not (Test-CliSmokeEqual $info.worker_state 'WORKER_RUNTIME_STATE_STOPPED') -or
            -not (Get-CliSmokeToken $info.spatial_analyzer_connection_state @('SPATIAL_ANALYZER_CONNECTION_STATE_DISCONNECTED',
                'SPATIAL_ANALYZER_CONNECTION_STATE_UNSPECIFIED')) -or
            -not (Get-CliSmokeToken $info.spatial_analyzer_execution_readiness_state @('SPATIAL_ANALYZER_EXECUTION_READINESS_STATE_UNVERIFIED',
                'SPATIAL_ANALYZER_EXECUTION_READINESS_STATE_UNSPECIFIED'))) { return $false }
    }
    if ($null -ne $app) { return (Test-CliLifecycleApplicationSnapshot $app) }
    return $true
}

function Test-CliLifecycleApplicationSnapshot($App, [switch]$AllowTransitional, [switch]$AllowUnconfirmed) {
    $safe = Get-CliLifecycleState $app -Application
    if (-not $safe.state_revision -or $app.diagnostic_code -isnot [string]) { return $false }
    switch -CaseSensitive ($safe.application_state) {
        'SPATIAL_ANALYZER_APPLICATION_STATE_NOT_RUNNING' {
            return ((Test-CliSmokeEqual $safe.ownership 'SPATIAL_ANALYZER_OWNERSHIP_NONE') -and
                $null -eq $app.application_generation -and (Test-CliSmokeEqual $app.diagnostic_code 'spatial-analyzer-not-running'))
        }
        'SPATIAL_ANALYZER_APPLICATION_STATE_RUNNING' {
            return ($safe.application_generation -and
                (((Test-CliSmokeEqual $safe.ownership 'SPATIAL_ANALYZER_OWNERSHIP_EXTERNAL') -and
                  ((Test-CliSmokeEqual $app.diagnostic_code 'external-spatial-analyzer-running') -or
                   ($AllowUnconfirmed -and (Test-CliSmokeEqual $app.diagnostic_code 'external-spatial-analyzer-unconfirmed')))) -or
                 ((Test-CliSmokeEqual $safe.ownership 'SPATIAL_ANALYZER_OWNERSHIP_SERVER_LAUNCHED') -and
                  (Get-CliSmokeToken $app.diagnostic_code @('spatial-analyzer-running', 'spatial-analyzer-close-not-accepted')))))
        }
        'SPATIAL_ANALYZER_APPLICATION_STATE_EXITED' {
            return ($safe.application_generation -and (Test-CliSmokeEqual $safe.ownership 'SPATIAL_ANALYZER_OWNERSHIP_NONE') -and
                (Get-CliSmokeToken $app.diagnostic_code @('owned-spatial-analyzer-exited', 'external-spatial-analyzer-exited', 'spatial-analyzer-exited-during-startup')))
        }
        'SPATIAL_ANALYZER_APPLICATION_STATE_FAULTED' {
            return ((Test-CliSmokeEqual $safe.ownership 'SPATIAL_ANALYZER_OWNERSHIP_NONE') -and
                $null -eq $app.application_generation -and (Test-CliSmokeEqual $app.diagnostic_code 'spatial-analyzer-launch-failed'))
        }
        'SPATIAL_ANALYZER_APPLICATION_STATE_AMBIGUOUS' {
            return ($AllowTransitional -and $null -eq $app.application_generation -and
                (Test-CliSmokeEqual $safe.ownership 'SPATIAL_ANALYZER_OWNERSHIP_NONE') -and
                (Test-CliSmokeEqual $app.diagnostic_code 'spatial-analyzer-selection-ambiguous'))
        }
        'SPATIAL_ANALYZER_APPLICATION_STATE_STARTING' {
            return ($AllowTransitional -and $safe.application_generation -and
                (Get-CliSmokeToken $safe.ownership @('SPATIAL_ANALYZER_OWNERSHIP_NONE', 'SPATIAL_ANALYZER_OWNERSHIP_SERVER_LAUNCHED')) -and
                (Test-CliSmokeEqual $app.diagnostic_code 'spatial-analyzer-starting'))
        }
        'SPATIAL_ANALYZER_APPLICATION_STATE_CLOSING' {
            return ($AllowTransitional -and $safe.application_generation -and
                (Test-CliSmokeEqual $safe.ownership 'SPATIAL_ANALYZER_OWNERSHIP_SERVER_LAUNCHED') -and
                (Test-CliSmokeEqual $app.diagnostic_code 'spatial-analyzer-closing'))
        }
        default { return $false }
    }
}

# These terminal failure shapes establish an outcome for the operator.
# The CLI knows more outcomes, but an unrecognized combination stays unresolved.
function Test-CliLifecycleTerminalFailure($Rpc, $Status, $Facts, $Diagnostic) {
    $sdk = 'SPATIAL_ANALYZER_SDK_LIFECYCLE_FAILURE_KIND_'
    $app = 'SPATIAL_ANALYZER_LIFECYCLE_FAILURE_KIND_'
    $guidance = 'LIFECYCLE_RECOVERY_GUIDANCE_'
    $expected = switch -CaseSensitive ($Rpc) {
        'StartSpatialAnalyzerSdk' {
            if (Get-CliSmokeToken $Diagnostic @('worker-startup-failed', 'sdk-client-activation-failed')) {
                @('UNAVAILABLE', ($sdk + 'SDK_START_FAILED'), ($guidance + 'CORRECT_ENVIRONMENT'))
            }
            elseif (Test-CliSmokeEqual $Diagnostic 'worker-startup-timeout') {
                @('DEADLINE_EXCEEDED', ($sdk + 'TIMEOUT'), ($guidance + 'REFRESH_STATE'))
            }
        }
        'ConnectToSpatialAnalyzer' {
            if (Get-CliSmokeToken $Diagnostic @('sdk-connection-not-ready', 'sdk-connection-failed', 'connect-ex-failed', 'connect-ex-unavailable')) {
                @('UNAVAILABLE', ($sdk + 'SDK_CONNECTION_FAILED'), ($guidance + 'RETRY_AFTER_STATE_CHANGE'))
            }
        }
        'StopSpatialAnalyzerSdk' {
            if (Get-CliSmokeToken $Diagnostic @('worker-stop-ack-timeout', 'worker-stop-exit-timeout')) {
                @('DEADLINE_EXCEEDED', ($sdk + 'TIMEOUT'), ($guidance + 'REFRESH_STATE'))
            }
            elseif (Test-CliSmokeEqual $Diagnostic 'worker-termination-unconfirmed') {
                @('UNAVAILABLE', ($sdk + 'SDK_STOP_FAILED'), ($guidance + 'REFRESH_STATE'))
            }
        }
        'CloseOwnedSpatialAnalyzer' {
            if (Test-CliSmokeEqual $Diagnostic 'spatial-analyzer-close-not-accepted') {
                @('FAILED_PRECONDITION', ($app + 'STATE_CONFLICT'), ($guidance + 'REFRESH_STATE'))
            }
            elseif (Test-CliSmokeEqual $Diagnostic 'spatial-analyzer-shutdown-timeout') {
                @('DEADLINE_EXCEEDED', ($app + 'TIMEOUT'), ($guidance + 'REFRESH_STATE'))
            }
        }
        'LaunchSpatialAnalyzer' {
            if (Get-CliSmokeToken $Diagnostic @('spatial-analyzer-launch-failed', 'spatial-analyzer-exited-during-startup')) {
                @('UNAVAILABLE', ($app + 'LAUNCH_FAILED'), ($guidance + 'CORRECT_ENVIRONMENT'))
            }
        }
    }
    $expected -and (Test-CliSmokeEqual $Status $expected[0]) -and
        (Test-CliSmokeEqual $Facts.failure_kind $expected[1]) -and
        (Test-CliSmokeEqual $Facts.recovery_guidance $expected[2])
}

function Test-CliLifecycleServerRefusal($Rpc, $Status, $Facts, $Diagnostic, $Snapshot, $ExpectedApplicationGeneration) {
    # The CLI's typed refusal tuples for the commands and arguments this run
    # uses. The lifecycle result must also establish that it was not accepted.
    $sdk = $Rpc.EndsWith('Sdk', [StringComparison]::Ordinal) -or (Test-CliSmokeEqual $Rpc 'ConnectToSpatialAnalyzer')
    $prefix = if ($sdk) { 'SPATIAL_ANALYZER_SDK_LIFECYCLE_FAILURE_KIND_' } else { 'SPATIAL_ANALYZER_LIFECYCLE_FAILURE_KIND_' }
    $guidance = 'LIFECYCLE_RECOVERY_GUIDANCE_'
    if ($Diagnostic -isnot [string] -or
        $Facts.failure_kind -isnot [string] -or -not $Facts.failure_kind.StartsWith($prefix, [StringComparison]::Ordinal) -or
        $Facts.recovery_guidance -isnot [string] -or -not $Facts.recovery_guidance.StartsWith($guidance, [StringComparison]::Ordinal)) { return $false }
    $tuple = @($Status, $Facts.failure_kind.Substring($prefix.Length), $Facts.recovery_guidance.Substring($guidance.Length), $Diagnostic) -join '|'
    $starting = Test-CliSmokeEqual $Snapshot.application_state 'SPATIAL_ANALYZER_APPLICATION_STATE_STARTING'
    $owned = Test-CliSmokeEqual $Snapshot.ownership 'SPATIAL_ANALYZER_OWNERSHIP_SERVER_LAUNCHED'
    $allowed = @(
        if ($sdk) { 'ABORTED|STATE_CONFLICT|REFRESH_STATE|sdk-lifecycle-transition-in-progress' }
        else { 'ABORTED|STATE_CONFLICT|REFRESH_STATE|application-lifecycle-transition-in-progress' }
        if ($sdk -and -not (Test-CliSmokeEqual $Rpc 'StartSpatialAnalyzerSdk')) {
            'ABORTED|STATE_CONFLICT|REFRESH_STATE|sdk-generation-stale'
        }
        switch -CaseSensitive ($Rpc) {
            'StartSpatialAnalyzerSdk' { 'FAILED_PRECONDITION|SDK_ALREADY_ACTIVE|REFRESH_STATE|sdk-already-active' }
            'ConnectToSpatialAnalyzer' {
                'FAILED_PRECONDITION|SDK_NOT_RUNNING|RETRY_AFTER_STATE_CHANGE|sdk-not-running'
                'FAILED_PRECONDITION|SDK_RECOVERY_REQUIRED|RECOVER_SDK_WITHOUT_REPLAY|sdk-recovery-required'
                'NOT_FOUND|APPLICATION_NOT_FOUND|RETRY_AFTER_STATE_CHANGE|spatial-analyzer-application-not-found'
                'FAILED_PRECONDITION|IDENTITY_MISMATCH|CORRECT_ENVIRONMENT|activated-sdk-version-mismatch'
                'FAILED_PRECONDITION|SDK_ALREADY_CONNECTED|REFRESH_STATE|sdk-already-connected'
            }
            'StopSpatialAnalyzerSdk' { 'FAILED_PRECONDITION|SDK_NOT_RUNNING|NONE|sdk-not-running' }
            'LaunchSpatialAnalyzer' {
                if (-not $starting -or $owned) {
                    'FAILED_PRECONDITION|STATE_CONFLICT|STOP_SDK_FIRST|sdk-state-prevents-spatial-analyzer-launch'
                }
                if (Get-CliSmokeToken $Snapshot.application_state @('SPATIAL_ANALYZER_APPLICATION_STATE_NOT_RUNNING',
                    'SPATIAL_ANALYZER_APPLICATION_STATE_EXITED', 'SPATIAL_ANALYZER_APPLICATION_STATE_FAULTED')) {
                    'NOT_FOUND|LAUNCH_FAILED|CORRECT_ENVIRONMENT|spatial-analyzer-installation-not-found'
                    'FAILED_PRECONDITION|LAUNCH_FAILED|CORRECT_ENVIRONMENT|spatial-analyzer-installation-not-found'
                    'FAILED_PRECONDITION|LAUNCH_FAILED|CORRECT_ENVIRONMENT|spatial-analyzer-installation-ambiguous'
                    'FAILED_PRECONDITION|LAUNCH_FAILED|CORRECT_ENVIRONMENT|spatial-analyzer-executable-invalid'
                    'FAILED_PRECONDITION|LAUNCH_FAILED|CORRECT_ENVIRONMENT|spatial-analyzer-file-version-mismatch'
                }
                if (($starting -and $owned) -or (Get-CliSmokeToken $Snapshot.application_state @(
                    'SPATIAL_ANALYZER_APPLICATION_STATE_RUNNING', 'SPATIAL_ANALYZER_APPLICATION_STATE_CLOSING'))) {
                    'FAILED_PRECONDITION|STATE_CONFLICT|REFRESH_STATE|spatial-analyzer-already-running'
                }
                if (Test-CliSmokeEqual $Snapshot.application_state 'SPATIAL_ANALYZER_APPLICATION_STATE_AMBIGUOUS') {
                    'FAILED_PRECONDITION|APPLICATION_AMBIGUOUS|REFRESH_STATE|spatial-analyzer-already-running'
                }
            }
            'CloseOwnedSpatialAnalyzer' {
                if ((Get-CliLifecycleGeneration $Snapshot.application_generation) -ne $ExpectedApplicationGeneration) {
                    if (-not $starting -or $owned) { 'ABORTED|STATE_CONFLICT|REFRESH_STATE|application-generation-stale' }
                }
                elseif ($owned) {
                    'FAILED_PRECONDITION|SDK_NOT_STOPPED|STOP_SDK_FIRST|sdk-must-be-stopped-first'
                }
                elseif (Get-CliSmokeToken $Snapshot.application_state @('SPATIAL_ANALYZER_APPLICATION_STATE_RUNNING',
                    'SPATIAL_ANALYZER_APPLICATION_STATE_EXITED')) {
                    'FAILED_PRECONDITION|NOT_OWNED|NONE|spatial-analyzer-not-owned'
                }
            }
        }
    )
    [bool](Get-CliSmokeToken $tuple $allowed)
}

function Get-CliLifecycleMpDisposition($Envelope, $Spec, $Row, $SdkGeneration) {
    $execution = $Envelope.execution
    $mp = $execution.mp_execution
    $status = $Row.transport.status
    $failure = $Envelope.failure
    $deliveryFailed = Test-CliSmokeEqual $Row.outcome 'output_write_failed'
    $completed = Test-CliSmokeEqual $execution.disposition 'EXECUTION_DISPOSITION_COMPLETED'
    $notStarted = Test-CliSmokeEqual $execution.disposition 'EXECUTION_DISPOSITION_NOT_STARTED'
    $generation = $execution.worker_generation
    $unassigned = $notStarted -and (Test-CliSmokeInteger $generation) -and $generation -eq 0
    if (-not (Test-CliSmokeEqual $execution.completion_evidence 'available') -or
        ($null -ne $generation -and -not $unassigned -and (Get-CliLifecycleGeneration $generation) -ne $SdkGeneration)) { return }
    if ($notStarted -and [object]::Equals($execution.request_sent, $false) -and
        (Get-CliSmokeToken $Row.outcome @('rejected_locally', 'server_unreachable', 'server_incompatible', 'usage_error', 'internal_error')) -and
        (Test-CliSmokeEqual $execution.disposition_source 'cli') -and $null -eq $execution.caller_restriction -and
        $null -eq $mp -and $null -eq $execution.worker_generation -and
        (Get-CliSmokeToken $failure.source @('cli', 'transport')) -and
        -not (Test-CliSmokeEqual $Envelope.transport.method $Spec.method)) {
        return 'not-started'
    }
    if (-not (Test-CliSmokeEqual $Envelope.data.operation.operation_id $Spec.operation_id) -or
        -not (Test-CliSmokeEqual $Envelope.transport.method $Spec.method) -or
        -not [object]::Equals($execution.request_sent, $true) -or
        -not (Test-CliSmokeEqual $execution.caller_restriction 'profile=read-only; deny=interactive_ui')) { return }
    $terminal = ($Row.mp_code -eq 2 -and (Test-CliSmokeEqual $mp.state 'MP_EXECUTION_STATE_SUCCEEDED')) -or
        ($Row.mp_code -eq 4 -and (Test-CliSmokeEqual $mp.state 'MP_EXECUTION_STATE_PARTIAL_SUCCESS'))
    if ($completed -and $terminal -and (Test-CliSmokeEqual $status 'OK') -and
        (Test-CliSmokeEqual $execution.disposition_source 'grpc_ok')) {
        $expected = if ($Row.mp_code -eq 2) { 'succeeded' } else { 'partial_success' }
        if (($null -eq $failure -and (Test-CliSmokeEqual $Row.outcome $expected)) -or
            ($deliveryFailed -and (Test-CliSmokeEqual $failure.source 'cli') -and
             (Get-CliSmokeToken $failure.diagnostic_code @('result-report-failed', 'result-format-failed',
                'output-write-failed', 'spill-write-failed')))) { return 'completed' }
        return
    }
    if (-not (Test-CliSmokeEqual $execution.disposition_source 'operation_error') -or
        -not (Test-CliSmokeEqual $failure.source 'server') -or -not $status -or (Test-CliSmokeEqual $status 'OK')) { return }

    $kind = Get-CliSmokeToken $failure.kind @(
        'OPERATION_FAILURE_KIND_VALIDATION', 'OPERATION_FAILURE_KIND_UNSUPPORTED', 'OPERATION_FAILURE_KIND_OVERLOADED',
        'OPERATION_FAILURE_KIND_POLICY_DENIED', 'OPERATION_FAILURE_KIND_CALLER_CANCELLED',
        'OPERATION_FAILURE_KIND_CALLER_DEADLINE_EXCEEDED', 'OPERATION_FAILURE_KIND_SPATIAL_ANALYZER_UNAVAILABLE',
        'OPERATION_FAILURE_KIND_WORKER_UNAVAILABLE', 'OPERATION_FAILURE_KIND_SDK_ARGUMENT_REJECTED',
        'OPERATION_FAILURE_KIND_SDK_CALL_FAULTED', 'OPERATION_FAILURE_KIND_MP_FAILURE',
        'OPERATION_FAILURE_KIND_OUTPUT_RETRIEVAL_FAILURE', 'OPERATION_FAILURE_KIND_INTERNAL')
    $notStartedStatus = switch -CaseSensitive ($kind) {
        'OPERATION_FAILURE_KIND_VALIDATION' { 'INVALID_ARGUMENT' }
        'OPERATION_FAILURE_KIND_UNSUPPORTED' { 'UNIMPLEMENTED' }
        'OPERATION_FAILURE_KIND_OVERLOADED' { 'RESOURCE_EXHAUSTED' }
        'OPERATION_FAILURE_KIND_POLICY_DENIED' { 'PERMISSION_DENIED' }
        'OPERATION_FAILURE_KIND_CALLER_CANCELLED' { 'CANCELLED' }
        'OPERATION_FAILURE_KIND_CALLER_DEADLINE_EXCEEDED' { 'DEADLINE_EXCEEDED' }
        'OPERATION_FAILURE_KIND_SPATIAL_ANALYZER_UNAVAILABLE' { 'UNAVAILABLE' }
        'OPERATION_FAILURE_KIND_WORKER_UNAVAILABLE' { 'UNAVAILABLE' }
        'OPERATION_FAILURE_KIND_SDK_ARGUMENT_REJECTED' { 'FAILED_PRECONDITION' }
        'OPERATION_FAILURE_KIND_SDK_CALL_FAULTED' { 'INTERNAL' }
    }
    if ($notStarted -and $notStartedStatus -and (Test-CliSmokeEqual $status $notStartedStatus) -and
        -not (Get-CliSmokeToken $failure.diagnostic_code @('mp-command-failed', 'worker-output-shape-invalid'))) {
        $validation = Test-CliSmokeEqual $kind 'OPERATION_FAILURE_KIND_VALIDATION'
        $expected = if ($validation) { 'invalid_request' } else { 'not_started' }
        $expectedMp = if (Test-CliSmokeEqual $kind 'OPERATION_FAILURE_KIND_SDK_ARGUMENT_REJECTED') {
            $null -eq $Row.mp_code -and (Test-CliSmokeEqual $mp.state 'MP_EXECUTION_STATE_ARGUMENT_REJECTED')
        } else { $null -eq $mp }
        if ($expectedMp -and (Test-CliSmokeEqual $Row.outcome $expected)) { return 'not-started' }
    }
    if (-not $completed) { return }
    if ((Test-CliSmokeEqual $Row.outcome 'mp_failed') -and (Test-CliSmokeEqual $status 'FAILED_PRECONDITION') -and
        (Test-CliSmokeEqual $kind 'OPERATION_FAILURE_KIND_MP_FAILURE') -and
        (Test-CliSmokeEqual $mp.state 'MP_EXECUTION_STATE_FAILED') -and $null -ne $Row.mp_code -and $Row.mp_code -notin @(2, 4)) {
        return 'completed'
    }
    if (($deliveryFailed -or (Test-CliSmokeEqual $Row.outcome 'outputs_incomplete')) -and
        -not (Test-CliSmokeEqual $failure.diagnostic_code 'mp-command-failed') -and
        (((Test-CliSmokeEqual $status 'DATA_LOSS') -and $terminal -and
          (Get-CliSmokeToken $kind @('OPERATION_FAILURE_KIND_OUTPUT_RETRIEVAL_FAILURE', 'OPERATION_FAILURE_KIND_SDK_CALL_FAULTED',
            'OPERATION_FAILURE_KIND_INTERNAL'))) -or
         ((Test-CliSmokeEqual $status 'INTERNAL') -and (Test-CliSmokeEqual $kind 'OPERATION_FAILURE_KIND_INTERNAL') -and
          (Test-CliSmokeEqual $failure.diagnostic_code 'worker-output-shape-invalid') -and $null -eq $mp))) {
        return 'completed'
    }
}

function Test-CliLifecycleWarning($Envelope, [string]$Code) {
    @($Envelope.warnings | Where-Object { Test-CliSmokeEqual $_.code $Code }).Count -gt 0
}

function Get-CliLifecycleGrpcRequests($Envelope, [string[]]$Reads, [string[]]$Statuses,
    [string]$ChangingMethod, [string[]]$Refresh) {
    $requests = $Envelope.data.grpc_requests
    $facts = $Envelope.data.request
    $transport = $Envelope.transport
    if ($requests -isnot [object[]] -or ($ChangingMethod -and $facts.request_sent -isnot [bool])) { return }
    $sent = $ChangingMethod -and $facts.request_sent
    if ($sent -and -not (Test-CliSmokeEqual $transport.method $ChangingMethod)) { return }
    $continuing = Test-CliSmokeEqual $Envelope.outcome 'lifecycle_continuing'
    $methods = if ($sent) {
        $Reads + $ChangingMethod
        if (-not $continuing) { $Refresh }
    } else { $Reads }
    if ($requests.Length -gt $methods.Count -or ($sent -and $requests.Length -le $Reads.Count)) { return }
    $refreshed = Test-CliSmokeEqual $Envelope.data.server_info_read 'after_request'
    $refreshFailed = Test-CliLifecycleWarning $Envelope 'lifecycle-refresh-failed'
    if (($refreshed -and (-not $sent -or $continuing -or $requests.Length -ne $methods.Count -or $refreshFailed)) -or
        ($refreshFailed -and (-not $sent -or $continuing -or
            -not (Test-CliSmokeEqual $Envelope.data.server_info_read 'before_request')))) { return }
    $completeStatus = -not $ChangingMethod -and (Test-CliSmokeEqual $Envelope.outcome 'succeeded')
    if ($completeStatus -and $requests.Length -ne $Reads.Count) { return }

    # A post-send client fault can replace the outer status while retaining the
    # timed response. This is observational evidence only.
    $postSendFallback = $sent -and (Test-CliSmokeEqual $Envelope.outcome 'lifecycle_outcome_unknown') -and
        (Test-CliSmokeEqual $Envelope.failure.source 'cli') -and
        (Get-CliSmokeToken $Envelope.failure.diagnostic_code @('client-fault-after-send', 'result-report-failed')) -and
        (Test-CliSmokeEqual $transport.method $ChangingMethod) -and (Test-CliSmokeEqual $transport.status 'UNKNOWN') -and
        (Test-CliSmokeEqual $facts.acceptance 'unknown') -and (Test-CliSmokeEqual $facts.completion 'unknown') -and
        (Test-CliSmokeEqual $facts.effect 'unknown') -and $null -eq $facts.evidence

    $timings = [Collections.Generic.List[object]]::new()
    $transportObserved = $requests.Length -eq 0 -and $null -eq $transport
    $transportIndex = if ($sent) { $Reads.Count } else { $requests.Length - 1 }
    for ($index = 0; $index -lt $requests.Length; $index++) {
        $entry = $requests[$index]
        if ($entry -isnot [Collections.IDictionary] -or $entry.Count -ne 3) { return }
        foreach ($key in $entry.Keys) {
            if (-not (Get-CliSmokeToken $key @('method', 'status', 'elapsed_milliseconds'))) { return }
        }
        $method = Get-CliSmokeToken $entry.method @($methods[$index])
        $status = Get-CliSmokeToken $entry.status $Statuses
        $elapsed = $entry.elapsed_milliseconds
        if (-not $method -or -not $status -or
            (-not (Test-CliSmokeInteger $elapsed) -and $elapsed -isnot [double]) -or
            -not [double]::IsFinite($elapsed) -or $elapsed -lt 0) { return }
        $ok = Test-CliSmokeEqual $status 'OK'
        if (-not $ok -and ($completeStatus -or
            ($index -lt $Reads.Count -and $index -lt ($requests.Length - 1)) -or
            ($refreshed -and $index -gt $Reads.Count))) { return }
        $timings.Add([ordered]@{ method = $method; status = $status; elapsed_milliseconds = $elapsed })
        if ($index -eq $transportIndex -and (Test-CliSmokeEqual $method $transport.method) -and
            ((Test-CliSmokeEqual $status $transport.status) -or $postSendFallback)) {
            $transportObserved = $true
        }
    }
    if (-not $transportObserved) { return }
    # Keep an observed empty array distinct from absent or unusable timings.
    return ,$timings.ToArray()
}

function Get-CliLifecycleHandoffText($RunState) {
    if ($RunState.refused_before_send) {
        return " Command '$($RunState.refused_before_send)' was refused before it was sent."
    }
    if ($RunState.acknowledged_without_refresh) {
        return " Change '$($RunState.acknowledged_without_refresh)' was acknowledged. Its refresh did not verify the station state."
    }
    if ($RunState.not_sent) { return " Command '$($RunState.not_sent)' was not sent." }
    if ($RunState.refused_by_server) { return " Command '$($RunState.refused_by_server)' was refused by the server." }
}

function New-CliLifecycleHandoff {
    [ordered]@{ changes_sent = 0; step = $null; passed = $false }
}

function Write-CliLifecycleProgress([scriptblock]$Progress, $Row, $RunState) {
    try { & $Progress $Row }
    catch {
        if ($null -ne $RunState) { $RunState.progress_io_failed = $true }
        throw
    }
}

function Complete-CliLifecycleRecord($Evidence, $Record, [string]$TemporaryPath, [string]$Path, $RunState,
    [bool]$Failed, [bool]$IoFailed) {
    $IoFailed = $IoFailed -or $RunState.progress_io_failed
    $Evidence.passed = -not $Failed -and -not $IoFailed
    if (-not $Evidence.passed -and -not $Evidence.handoff) { $Evidence.handoff = New-CliLifecycleHandoff }
    try {
        $json = $Evidence | ConvertTo-Json -Depth 12
        $Record.Write([Text.Encoding]::UTF8.GetBytes($json + [Environment]::NewLine))
        $Record.Flush($true)
    }
    catch { $IoFailed = $true }
    finally {
        try { $Record.Dispose() }
        catch { $IoFailed = $true }
    }
    if (-not $IoFailed) {
        try { [IO.File]::Move($TemporaryPath, $Path) }
        catch { $IoFailed = $true }
    }
    $IoFailed
}

function Get-CliLifecycleStationHandoffText($RunState) {
    $status = $RunState.station_observation
    $text = if ($status -and -not $RunState.client_exit_unconfirmed) {
        " Final status showed SDK $($status.sdk_state) (matches this run's Start generation: $($status.sdk_match)) and SpatialAnalyzer $($status.application_state) (matches this run's Launch generation: $($status.application_match))."
    } else { ' Station state is unconfirmed.' }
    $text + ' Verify current state and ownership before stopping the SDK or closing SpatialAnalyzer by hand.'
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
    $sdkReadMethod = "$sdkService/GetSpatialAnalyzerSdkState"
    $appReadMethod = "$appService/GetSpatialAnalyzerState"
    $infoMethod = '/briosa.DiscoveryService/GetServerInfo'
    $capabilitiesMethod = '/briosa.DiscoveryService/ListCapabilities'
    $operation = 'analysis_operations.get_number_of_collections'
    $status = @{ command = 'lifecycle status'; tool = 'briosa_lifecycle_status'; method = $appReadMethod }
    $start = @{ command = 'lifecycle start-spatial-analyzer-sdk'; tool = 'briosa_start_spatial_analyzer_sdk'; rpc = 'StartSpatialAnalyzerSdk'; method = "$sdkService/StartSpatialAnalyzerSdk" }
    $connect = @{ command = 'lifecycle connect-to-spatial-analyzer'; tool = 'briosa_connect_to_spatial_analyzer'; rpc = 'ConnectToSpatialAnalyzer'; method = "$sdkService/ConnectToSpatialAnalyzer" }
    $stop = @{ command = 'lifecycle stop-spatial-analyzer-sdk'; tool = 'briosa_stop_spatial_analyzer_sdk'; rpc = 'StopSpatialAnalyzerSdk'; method = "$sdkService/StopSpatialAnalyzerSdk" }
    $launch = @{ command = 'lifecycle launch-spatial-analyzer'; tool = 'briosa_launch_spatial_analyzer'; rpc = 'LaunchSpatialAnalyzer'; method = "$appService/LaunchSpatialAnalyzer" }
    $close = @{ command = 'lifecycle close-owned-spatial-analyzer'; tool = 'briosa_close_owned_spatial_analyzer'; rpc = 'CloseOwnedSpatialAnalyzer'; method = "$appService/CloseOwnedSpatialAnalyzer" }
    $describe = @{ command = 'ops describe'; tool = 'briosa_describe_operation'; method = $capabilitiesMethod; operation_id = $operation }
    $call = @{ command = 'call'; tool = 'briosa_query'; method = '/briosa.AnalysisOperations/GetNumberOfCollections'; operation_id = $operation }
    $state = @{ check = 'response'; sent = @{}; attachment = $null; handingOff = $false }
    $sdkPin = $null
    $sdkIdentity = $null
    $appPin = $null

    function Assert-LifecycleCheck([string]$Name, [bool]$Passed) {
        $state.check = $Name
        $Evidence.checks.Add([ordered]@{ step = $Evidence.calls.Count; name = $Name; passed = $Passed })
        if (-not $Passed) { throw 'CLI lifecycle check failed.' }
    }

    function Test-ServerIdentity($Envelope) {
        $server = $Envelope.server
        $discovery = $Envelope.data.server_info
        [object]::Equals($server.verified, $true) -and [object]::Equals($server.execution_supported, $true) -and
            (Test-CliSmokeEqual $Envelope.endpoint $Endpoint) -and
            (Test-Coordinates $server) -and ($null -eq $discovery -or (Test-Coordinates $discovery.version))
    }

    function Test-Coordinates($Version) {
        (Test-CliSmokeEqual $Version.protocol_package 'briosa') -and
            (Test-CliSmokeEqual $Version.spatial_analyzer_target $Package.spatial_analyzer_target) -and
            (Test-CliSmokeEqual $Version.briosa_version $Package.briosa_version) -and
            (Test-CliSmokeEqual $Version.source_revision $Package.source_revision) -and
            (Test-CliSmokeEqual $Version.interop_fingerprint $Package.interop_fingerprint)
    }

    function Test-McpResultFlags($Result, [bool]$IsError, [bool]$DoNotRetry) {
        [object]::Equals($Result.is_error, $IsError) -and
            [object]::Equals($Result.envelope.mcp.is_error, $IsError) -and
            [object]::Equals($Result.envelope.mcp.do_not_retry, $DoNotRetry)
    }

    function Test-LifecycleRevisionOrder($Data, $Row) {
        ($null -eq $Data.sdk_state -or ($Row.sdk_state.state_revision -and
            [uint64]$Row.sdk_state.state_revision -ge [uint64]$RunState.sdk_revision)) -and
        ($null -eq $Data.spatial_analyzer_state -or ($Row.spatial_analyzer_state.state_revision -and
            [uint64]$Row.spatial_analyzer_state.state_revision -ge [uint64]$RunState.application_revision))
    }

    function Save-LifecycleRevisions($Row) {
        if ($Row.sdk_state.state_revision) { $RunState.sdk_revision = [uint64]$Row.sdk_state.state_revision }
        if ($Row.spatial_analyzer_state.state_revision) {
            $RunState.application_revision = [uint64]$Row.spatial_analyzer_state.state_revision
        }
    }

    function Test-LifecyclePrerequisite($Timings, $Reads, [string]$Method) {
        $index = [array]::IndexOf($Reads, $Method)
        $index -ge 0 -and $index -lt $Timings.Count -and (Test-CliSmokeEqual $Timings[$index].status 'OK')
    }

    function Invoke-LifecycleStep($Spec, $Arguments = @{}, [string]$OnSurface = $Surface) {
        $isStatus = Test-CliSmokeEqual $Spec.command $status.command
        $isLifecycle = $isStatus -or $Spec.rpc
        $sdkRequest = $Spec.rpc -and $Spec.method.StartsWith($sdkService + '/', [StringComparison]::Ordinal)
        $state.check = 'progress_write'
        $row = [ordered]@{
            step = $Evidence.calls.Count + 1
            surface = $OnSurface
            command = if ((Test-CliSmokeEqual $OnSurface 'MCP')) { $Spec.tool } else { $Spec.command }
            operation_id = $Spec.operation_id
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
            disposition = if ((Test-CliSmokeEqual $Spec.command 'call')) { 'outcome-unknown' }
        }
        if ($isLifecycle) { $row.grpc_requests = $null }
        if ($Spec.rpc -and $state.sent.ContainsKey($Spec.rpc)) {
            throw 'The changing command was already issued in this phase.'
        }
        $Evidence.calls.Add($row)
        Write-CliLifecycleProgress $Progress $row $RunState
        if ($Spec.rpc) { $state.sent[$Spec.rpc] = $true }
        if ($Spec.rpc -or (Test-CliSmokeEqual $Spec.command 'call')) {
            $state.unresolved = if ((Test-CliSmokeEqual $Spec.command 'call')) { $Spec.operation_id } else { $row.command }
        }
        $state.check = 'response'
        $timer = [Diagnostics.Stopwatch]::StartNew()
        $abandonedAt = $null
        try {
            if ($state.handingOff) { $Evidence.handoff.step = $row.step }
            $result = & $Transport $OnSurface $Spec $Arguments $row.step
        }
        catch {
            $result = $null
            $abandonedAt = $_.Exception.Data['duration_to_abandonment']
            if ($_.Exception.Data['client_exit_unconfirmed']) { $RunState.client_exit_unconfirmed = $true }
        }
        $row.duration_to_abandonment = $null -ne $abandonedAt
        $row.duration_ms = if ($row.duration_to_abandonment) { $abandonedAt } else { $timer.ElapsedMilliseconds }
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
                $Spec.method, $sdkReadMethod, $appReadMethod, $infoMethod, $capabilitiesMethod)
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
        $responseMatches = $envelope -is [Collections.IDictionary] -and
            (Test-CliSmokeInteger $envelope.envelope_version) -and $envelope.envelope_version -eq 1 -and
            (Test-CliSmokeEqual $envelope.command $Spec.command) -and
            $(if (Test-CliSmokeEqual $OnSurface 'MCP') { -not $envelope.Contains('exit_code') }
                else { (Test-CliSmokeInteger $envelope.exit_code) -and $row.exit_code -eq $envelope.exit_code })
        if ($responseMatches -and $isLifecycle) {
            $reads = @($infoMethod, $capabilitiesMethod)
            if (Test-CliSmokeEqual $Spec.rpc $connect.rpc) { $reads += $appReadMethod }
            if ($isStatus -or $sdkRequest) { $reads += $sdkReadMethod }
            if ($isStatus) { $reads += $appReadMethod }
            $changingMethod = if ($Spec.rpc) { $Spec.method }
            $row.grpc_requests = Get-CliLifecycleGrpcRequests $envelope $reads $statuses $changingMethod @($infoMethod, $sdkReadMethod)
            $responseMatches = $null -ne $row.grpc_requests
        }
        $serverMatches = Test-ServerIdentity $envelope
        $revisionsMatch = Test-LifecycleRevisionOrder $envelope.data $row
        $attachment = $envelope.mcp.session.attachment_id
        $isMcp = Test-CliSmokeEqual $OnSurface 'MCP'
        $attachmentMatches = -not $isMcp -or ((Test-CliSmokeEqual $envelope.mcp.tool $Spec.tool) -and
            (Test-CliSmokeEqual $envelope.mcp.session.state 'attached') -and
            (Test-CliSmokeText $attachment '\A[0-9a-f]{16}\z') -and
            ($null -eq $state.attachment -or (Test-CliSmokeEqual $state.attachment $attachment)))
        $identified = $Spec.rpc -and (Test-CliSmokeEqual $facts.rpc $Spec.rpc) -and
            (Test-CliSmokeInteger $envelope.data.lifecycle_version) -and $envelope.data.lifecycle_version -eq 1 -and
            $null -eq $envelope.execution -and ($facts.request_sent -is [bool])
        $data = $envelope.data
        $readSource = Test-CliSmokeEqual $data.state_source 'read'
        $changingWarning = (Test-CliLifecycleWarning $envelope 'application-not-associated') -or
            (Test-CliLifecycleWarning $envelope 'connected-not-ready')
        $sdkPrerequisite = $false
        $appPrerequisite = $false
        $infoPrerequisite = $false
        if ($isLifecycle -and $responseMatches) {
            $sdkPrerequisite = $readSource -and (Test-LifecyclePrerequisite $row.grpc_requests $reads $sdkReadMethod) -and
                (Test-CliLifecycleSdkSnapshot $data.sdk_state $row.sdk_state)
            $connectAppRead = (Test-CliSmokeEqual $Spec.rpc $connect.rpc) -and $identified -and $facts.request_sent -and
                (Get-CliSmokeToken $data.state_source @('response', 'lifecycle_error'))
            $appPrerequisite = ($readSource -or $connectAppRead) -and
                (Test-LifecyclePrerequisite $row.grpc_requests $reads $appReadMethod) -and
                (Test-CliLifecycleApplicationSnapshot $data.spatial_analyzer_state -AllowTransitional -AllowUnconfirmed)
            $infoPrerequisite = (Test-CliSmokeEqual $data.server_info_read 'before_request') -and
                (Test-LifecyclePrerequisite $row.grpc_requests $reads $infoMethod)
        }
        $preSendState = (-not $changingWarning) -and
            $(if ($readSource) {
                ($sdkPrerequisite -or $appPrerequisite) -and
                    ($null -eq $data.sdk_state -or $sdkPrerequisite) -and
                    ($null -eq $data.spatial_analyzer_state -or $appPrerequisite)
            } else { $null -eq $data.state_source -and $null -eq $data.sdk_state -and $null -eq $data.spatial_analyzer_state }) -and
            $(if ($null -ne $info) { $infoPrerequisite } else { $null -eq $data.server_info_read })
        $beforeSendCancellation = (Test-CliSmokeEqual $row.outcome 'rejected_locally') -and
            (Test-CliSmokeEqual $envelope.failure.diagnostic_code 'client-cancelled-before-send')
        $earlyFailure = $row.grpc_requests -is [object[]] -and $row.grpc_requests.Length -eq 0 -and
            $null -eq $info -and $null -eq $envelope.data.sdk_state -and $null -eq $envelope.data.spatial_analyzer_state -and
            $null -eq $envelope.data.state_source -and $null -eq $envelope.data.server_info_read
        $usageBeforeSend = (Test-CliSmokeEqual $row.outcome 'usage_error') -and $earlyFailure -and
            (Test-CliSmokeEqual $envelope.failure.source 'cli') -and
            $(if ($isMcp) { Test-CliSmokeEqual $envelope.failure.diagnostic_code 'tool-arguments-invalid' }
                else { $row.exit_code -eq 2 -and $null -eq $envelope.endpoint -and
                    (Get-CliSmokeToken $envelope.failure.diagnostic_code @('usage-invalid-value', 'usage-missing-argument',
                        'usage-missing-value', 'usage-unexpected-argument', 'usage-unknown-option', 'usage-duplicate-option')) })
        $unsentFacts = $responseMatches -and -not $RunState.client_exit_unconfirmed -and $revisionsMatch -and
            $identified -and -not $facts.request_sent -and $preSendState -and
            $null -eq $envelope.failure.kind -and
            ((Test-CliSmokeEqual $envelope.endpoint $Endpoint) -or (-not $isMcp -and $usageBeforeSend)) -and
            (Test-CliSmokeEqual $facts.evidence 'cli') -and
            (Test-CliSmokeEqual $facts.acceptance 'not_accepted') -and $null -eq $facts.completion -and $null -eq $facts.effect -and
            $null -eq $facts.failure_kind -and $null -eq $facts.recovery_guidance -and
            ($null -eq $facts.deadline_milliseconds -or ($beforeSendCancellation -and
                (Test-CliSmokeInteger $facts.deadline_milliseconds) -and $facts.deadline_milliseconds -gt 0 -and
                $row.grpc_requests.Count -eq $reads.Count -and (Test-CliSmokeEqual $row.transport.status 'OK'))) -and
            (-not $isMcp -or ((Test-CliSmokeEqual $envelope.mcp.tool $Spec.tool) -and (Test-McpResultFlags $result $true $false)))
        $refusedBeforeSend = $unsentFacts -and (Test-CliSmokeEqual $row.outcome 'rejected_locally') -and
            (Test-CliSmokeEqual $envelope.failure.source 'cli') -and ($isMcp -or $row.exit_code -eq 3) -and
            $envelope.failure.diagnostic_code -is [string] -and
            $(switch -CaseSensitive ($envelope.failure.diagnostic_code) {
                'client-cancelled-before-send' { $true }
                'lifecycle-not-allowed' { $earlyFailure }
                'session-invalid' { $isMcp -and $earlyFailure }
                'lifecycle-state-not-understood' {
                    (Test-CliSmokeEqual $row.transport.status 'OK') -and
                        (((Test-CliSmokeEqual $row.transport.method $sdkReadMethod) -and $null -eq $data.sdk_state) -or
                         ((Test-CliSmokeEqual $row.transport.method $appReadMethod) -and $null -eq $data.spatial_analyzer_state))
                }
                'lifecycle-application-not-identified' {
                    (Test-CliSmokeEqual $Spec.rpc $connect.rpc) -and $sdkPrerequisite -and
                        ($null -eq $data.spatial_analyzer_state -or
                         (Test-CliSmokeEqual $data.spatial_analyzer_state.application_state 'SPATIAL_ANALYZER_APPLICATION_STATE_AMBIGUOUS') -or
                         (Test-CliSmokeEqual $data.spatial_analyzer_state.diagnostic_code 'external-spatial-analyzer-unconfirmed'))
                }
                'lifecycle-generation-not-read' {
                    $isMcp -and (Get-CliSmokeToken $Spec.rpc @($connect.rpc, $stop.rpc, $close.rpc)) -and
                        $row.grpc_requests.Count -eq $reads.Count -and (Test-CliSmokeEqual $row.transport.status 'OK')
                }
                'lifecycle-operator-action-required' {
                    (Test-CliSmokeEqual $Spec.rpc $stop.rpc) -and $sdkPrerequisite -and
                        (Test-CliSmokeEqual $data.sdk_state.sdk_state 'SPATIAL_ANALYZER_SDK_STATE_FAULTED')
                }
            })
        $atDiscovery = Get-CliSmokeToken $row.transport.method @($infoMethod, $capabilitiesMethod)
        $unreachableStatus = Get-CliSmokeToken $row.transport.status @('UNAVAILABLE', 'DEADLINE_EXCEEDED', 'INTERNAL', 'UNKNOWN', 'CANCELLED')
        $transportDiagnostic = if ($row.transport.status) { 'transport-' + $row.transport.status.ToLowerInvariant().Replace('_', '-') }
        $transportFailedBeforeSend = $unsentFacts -and (Test-CliSmokeEqual $row.outcome 'server_unreachable') -and
            (Test-CliSmokeEqual $envelope.failure.source 'transport') -and ($isMcp -or $row.exit_code -eq 4) -and
            $row.transport.status -and -not (Test-CliSmokeEqual $row.transport.status 'OK') -and
            $(if ($atDiscovery) { $unreachableStatus -and ((Test-CliSmokeEqual $envelope.failure.diagnostic_code $transportDiagnostic) -or
                (Test-CliSmokeEqual $envelope.failure.diagnostic_code 'server-connection-replaced')) }
                else { Test-CliSmokeEqual $envelope.failure.diagnostic_code 'lifecycle-read-failed' })
        $incompatibleBeforeSend = $unsentFacts -and (Test-CliSmokeEqual $row.outcome 'server_incompatible') -and
            ($isMcp -or $row.exit_code -eq 5) -and $atDiscovery -and
            $(if (Test-CliSmokeEqual $envelope.failure.source 'cli') {
                switch -CaseSensitive ($row.transport.status) {
                    'OK' {
                        if (Test-CliSmokeEqual $row.transport.method $infoMethod) {
                            Get-CliSmokeToken $envelope.failure.diagnostic_code @('server-target-mismatch', 'server-protocol-package-mismatch',
                                'server-compatibility-missing', 'server-compatibility-major-unsupported')
                        } else {
                            Get-CliSmokeToken $envelope.failure.diagnostic_code @('capabilities-target-mismatch', 'capabilities-inconsistent',
                                'lifecycle-server-too-old')
                        }
                    }
                    'RESOURCE_EXHAUSTED' { Test-CliSmokeEqual $envelope.failure.diagnostic_code 'discovery-response-too-large' }
                }
            }
                else { (Test-CliSmokeEqual $envelope.failure.source 'transport') -and
                    -not $unreachableStatus -and -not (Test-CliSmokeEqual $row.transport.status 'OK') -and
                    (Test-CliSmokeEqual $envelope.failure.diagnostic_code $transportDiagnostic) })
        $mcpInternalBeforeSend = $unsentFacts -and $earlyFailure -and $isMcp -and
            (Test-CliSmokeEqual $row.outcome 'internal_error') -and (Test-CliSmokeEqual $envelope.failure.source 'cli') -and
            (Get-CliSmokeToken $envelope.failure.diagnostic_code @('client-internal-error', 'result-report-failed'))
        if ((Test-CliSmokeEqual $Spec.command 'call') -and $responseMatches) {
            $known = Get-CliLifecycleMpDisposition $envelope $Spec $row $sdkPin
            $notStarted = Test-CliSmokeEqual $known 'not-started'
            $locallyNotSent = $notStarted -and [object]::Equals($envelope.execution.request_sent, $false)
            $success = Test-CliSmokeEqual $row.outcome 'succeeded'
            $correctExit = switch -CaseSensitive ($row.outcome) {
                'succeeded' { 0 }
                'internal_error' { 1 }
                'usage_error' { 2 }
                'rejected_locally' { 3 }
                'server_unreachable' { 4 }
                'server_incompatible' { 5 }
                'not_started' { 6 }
                'invalid_request' { 7 }
                'mp_failed' { 8 }
                'partial_success' { 9 }
                'outputs_incomplete' { 9 }
                'output_write_failed' { 12 }
            }
            if ($known -and (($serverMatches -and $attachmentMatches) -or $locallyNotSent) -and
                $(if ($isMcp) { (Test-CliSmokeEqual $envelope.mcp.tool $Spec.tool) -and
                    (Test-McpResultFlags $result $notStarted (-not ($success -or $notStarted))) }
                else { $null -ne $correctExit -and $row.exit_code -eq $correctExit })) {
                $row.disposition = $known
            }
        }
        if ($serverMatches) { $Evidence.server = Get-CliLifecyclePublishedPackage $Package }

        # Write only projected values, including for failures and malformed replies.
        $state.check = 'progress_write'
        Write-CliLifecycleProgress $Progress $row $RunState
        if ($responseMatches -and $serverMatches -and $attachmentMatches -and $null -ne $info -and -not $RunState.client_exit_unconfirmed -and
            ($infoPrerequisite -or ($connectAppRead -and (Test-CliSmokeEqual $data.server_info_read 'after_request'))) -and
            ($identified -or ($isStatus -and $null -eq $facts -and $null -eq $envelope.execution -and $infoPrerequisite -and
                (Test-CliSmokeInteger $data.lifecycle_version) -and $data.lifecycle_version -eq 1))) {
            # A completed read can establish its own revision even if a later
            # prerequisite or the changing request itself fails.
            if ($sdkPrerequisite -and [uint64]$row.sdk_state.state_revision -ge [uint64]$RunState.sdk_revision) {
                $RunState.sdk_revision = [uint64]$row.sdk_state.state_revision
            }
            if ($appPrerequisite -and [uint64]$row.spatial_analyzer_state.state_revision -ge [uint64]$RunState.application_revision -and
                -not (Test-CliSmokeEqual $data.spatial_analyzer_state.diagnostic_code 'external-spatial-analyzer-unconfirmed')) {
                $RunState.application_revision = [uint64]$row.spatial_analyzer_state.state_revision
            }
        }
        if (Get-CliSmokeToken $row.disposition @('completed', 'not-started')) { $state.unresolved = $null }
        if ($refusedBeforeSend) {
            # A refusal before dispatch does not require server verification.
            $RunState.refused_before_send = $row.command
            $state.unresolved = $null
        }
        elseif ($transportFailedBeforeSend -or $incompatibleBeforeSend -or ($unsentFacts -and $usageBeforeSend) -or $mcpInternalBeforeSend) {
            $RunState.not_sent = $row.command
            $state.unresolved = $null
        }
        Assert-LifecycleCheck 'response' ($responseMatches -and -not $RunState.client_exit_unconfirmed)
        Assert-LifecycleCheck 'server_identity' $serverMatches
        if ($isMcp) {
            Assert-LifecycleCheck 'mcp_session_attached' $attachmentMatches
            $state.attachment = $attachment
        }
        if ($isLifecycle -and -not $revisionsMatch) { Assert-LifecycleCheck 'command_outcome' $false }
        if ((Test-CliSmokeEqual $info.connected_spatial_analyzer_identity.source 'RUNTIME_IDENTITY_EVIDENCE_SOURCE_OPERATOR_ATTESTATION') -or
            (Get-CliSmokeToken $info.connected_spatial_analyzer_version_state @('CONNECTED_SPATIAL_ANALYZER_VERSION_STATE_OPERATOR_ATTESTED_MATCH',
                'CONNECTED_SPATIAL_ANALYZER_VERSION_STATE_OPERATOR_ATTESTED_MISMATCH'))) {
            if (-not $state.handingOff) {
                Assert-LifecycleCheck 'connected_spatial_analyzer_attestation_not_absent' $false
            }
        }
        $successful = ((Test-CliSmokeEqual $OnSurface 'MCP') -or $row.exit_code -eq 0) -and (Test-CliSmokeEqual $row.outcome 'succeeded') -and
            (Test-CliSmokeEqual $row.transport.method $Spec.method) -and (Test-CliSmokeEqual $row.transport.status 'OK') -and $null -eq $envelope.failure
        if ((Test-CliSmokeEqual $OnSurface 'MCP')) {
            $successful = $successful -and (Test-McpResultFlags $result $false $false)
        }
        if ($Spec.rpc) {
            $snapshot = if ($sdkRequest) { $envelope.data.sdk_state } else { $envelope.data.spatial_analyzer_state }
            $relatedApp = $envelope.data.spatial_analyzer_state
            # Connect also reports the application seen before the request.
            $expectedShape = if ($sdkRequest) {
                (Test-CliSmokeEqual $Spec.rpc $connect.rpc) -or $null -eq $relatedApp
            } else { $null -eq $envelope.data.sdk_state }
            $coherent = $expectedShape -and $null -ne $snapshot -and
                (Test-CliSmokeEqual $envelope.data.server_info_read 'after_request') -and
                (Test-CliLifecycleCoherentState $envelope.data $Package.spatial_analyzer_target) -and
                (-not $sdkRequest -or $null -eq $relatedApp -or (Test-AppPinned $relatedApp)) -and
                (-not (Test-CliSmokeEqual $Spec.rpc $connect.rpc) -or (Test-AppPinned $relatedApp)) -and
                (-not $sdkRequest -or -not $Arguments.expected_sdk_generation -or (Test-SdkStopped $snapshot) -or
                 ((Get-CliLifecycleGeneration $snapshot.sdk_generation) -eq $Arguments.expected_sdk_generation -and
                  (Test-ActivatedSdkPinned $info)))
            $ended = $identified -and $facts.request_sent -and (Test-CliSmokeEqual $row.transport.method $Spec.method) -and
                (Test-CliSmokeEqual $row.request.acceptance 'accepted') -and (Test-CliSmokeEqual $row.request.completion 'ended')
            $acknowledged = $successful -and $expectedShape -and $ended -and (Test-CliSmokeEqual $row.request.effect 'reached') -and
                $null -eq $facts.failure_kind -and $null -eq $facts.recovery_guidance -and
                (Test-CliSmokeEqual $row.request.evidence 'response') -and (Test-CliSmokeEqual $envelope.data.state_source 'response')
            $successful = $acknowledged -and $coherent
            $effectReached = switch -CaseSensitive ($Spec.rpc) {
                'StartSpatialAnalyzerSdk' { (Get-CliSmokeToken $snapshot.sdk_state @('SPATIAL_ANALYZER_SDK_STATE_RUNNING', 'SPATIAL_ANALYZER_SDK_STATE_READY')) }
                'ConnectToSpatialAnalyzer' { $snapshot.ready_for_mp -eq $true -and $snapshot.sdk_generation -eq $Arguments.expected_sdk_generation }
                'StopSpatialAnalyzerSdk' { Test-SdkStopped $snapshot }
                'LaunchSpatialAnalyzer' { (Test-AppRunning $snapshot 'SERVER_LAUNCHED') -and
                    (Test-CliSmokeEqual $snapshot.diagnostic_code 'spatial-analyzer-running') }
                'CloseOwnedSpatialAnalyzer' { Test-AppClosed $snapshot }
            }
            if ((Test-CliSmokeEqual $Spec.rpc $connect.rpc) -and $snapshot.application_generation -and
                (Test-CliLifecycleWarning $envelope 'application-not-associated')) {
                Assert-LifecycleCheck 'command_outcome' $false
            }
            if ($acknowledged -and $effectReached -and (Test-CliSmokeEqual $envelope.data.server_info_read 'before_request') -and
                (Test-CliLifecycleWarning $envelope 'lifecycle-refresh-failed') -and
                (Test-LifecycleAcknowledgementSnapshot $Spec $envelope.data)) {
                # The changing reply establishes its effect. A stale discovery
                # snapshot cannot authorize the next step.
                $RunState.acknowledged_without_refresh = $row.command
                $state.unresolved = $null
                Save-LifecycleRevisions $row
            }
            $effect = if ($effectReached) { 'reached' } else { 'not_reached' }
            $refusalSnapshot = if ($sdkRequest) { Test-CliLifecycleSdkSnapshot $snapshot $row.sdk_state }
                else { Test-CliLifecycleApplicationSnapshot $snapshot -AllowTransitional }
            $refusedByServer = $identified -and $facts.request_sent -and $expectedShape -and -not $changingWarning -and
                $refusalSnapshot -and (Test-CliSmokeEqual $row.outcome 'lifecycle_refused') -and
                (Test-CliSmokeEqual $row.request.acceptance 'not_accepted') -and $null -eq $facts.completion -and
                (Test-CliSmokeEqual $row.request.effect (Get-LifecycleRefusalEffect $Spec $snapshot $Arguments ([bool]$effectReached))) -and
                (Test-CliSmokeInteger $facts.deadline_milliseconds) -and $facts.deadline_milliseconds -gt 0 -and
                ((Test-CliSmokeEqual $data.server_info_read 'after_request') -or ($infoPrerequisite -and
                    (Test-CliLifecycleWarning $envelope 'lifecycle-refresh-failed'))) -and
                (-not (Test-CliSmokeEqual $Spec.rpc $connect.rpc) -or ($appPrerequisite -and
                    -not (Test-CliSmokeEqual $relatedApp.application_state 'SPATIAL_ANALYZER_APPLICATION_STATE_AMBIGUOUS') -and
                    -not (Test-CliSmokeEqual $relatedApp.diagnostic_code 'external-spatial-analyzer-unconfirmed'))) -and
                (Test-CliSmokeEqual $envelope.failure.source 'server') -and $null -eq $envelope.failure.kind -and
                (Test-CliSmokeEqual $row.request.evidence 'lifecycle_error') -and
                (Test-CliSmokeEqual $envelope.data.state_source 'lifecycle_error') -and
                $(if ($isMcp) { Test-McpResultFlags $result $true $false } else { $row.exit_code -eq 13 }) -and
                (Test-CliLifecycleServerRefusal $Spec.rpc $row.transport.status $facts $envelope.failure.diagnostic_code $snapshot $Arguments.expected_application_generation)
            if ($refusedByServer) {
                Save-LifecycleRevisions $row
                $RunState.refused_by_server = $row.command
                $state.unresolved = $null
            }
            $typedFailure = $coherent -and (Test-CliSmokeEqual $row.request.effect $effect) -and
                $row.transport.status -and (-not (Test-CliSmokeEqual $row.transport.status 'OK')) -and
                (Test-CliSmokeEqual $envelope.failure.source 'server') -and
                (Test-CliLifecycleTerminalFailure $Spec.rpc $row.transport.status $facts $row.diagnostic_code) -and
                (Test-CliSmokeEqual $row.request.evidence 'lifecycle_error') -and (Test-CliSmokeEqual $envelope.data.state_source 'lifecycle_error') -and
                (-not (Test-CliSmokeEqual $Spec.rpc $connect.rpc) -or (-not $effectReached -and -not (Test-SdkStopped $snapshot))) -and
                (-not (Test-CliSmokeEqual $Spec.rpc $launch.rpc) -or (Test-CliSmokeEqual $row.diagnostic_code $snapshot.diagnostic_code)) -and
                (-not (Test-CliSmokeEqual $Spec.rpc $close.rpc) -or
                    ((Test-CliSmokeEqual $row.diagnostic_code $snapshot.diagnostic_code) -and (Test-AppPinned $snapshot)) -or
                    ((Test-CliSmokeEqual $row.diagnostic_code 'spatial-analyzer-shutdown-timeout') -and
                     (Test-CliSmokeEqual $snapshot.application_state 'SPATIAL_ANALYZER_APPLICATION_STATE_EXITED') -and $effectReached))
            $failed = $ended -and $typedFailure -and (Test-CliSmokeEqual $row.outcome 'lifecycle_failed') -and
                (Get-CliSmokeToken $row.request.effect @('reached', 'not_reached')) -and
                $(if ((Test-CliSmokeEqual $OnSurface 'MCP')) { Test-McpResultFlags $result $false $true } else { $row.exit_code -eq 14 })
            # A successful envelope still needs the command-specific effect
            # check before its generation can be used.
            if ($failed) { Save-LifecycleRevisions $row; Confirm-LifecycleResult }
            if ($successful -and $effectReached) { Save-LifecycleRevisions $row }
        }
        elseif ((Test-CliSmokeEqual $Spec.command 'call')) {
            $successful = $successful -and (Test-CliSmokeEqual $row.disposition 'completed')
            if (-not (Test-CliSmokeEqual $row.disposition 'outcome-unknown')) { Confirm-LifecycleResult }
        }
        elseif ((Test-CliSmokeEqual $Spec.command 'lifecycle status')) {
            $successful = $successful -and (Test-CliSmokeInteger $envelope.data.lifecycle_version) -and
                $envelope.data.lifecycle_version -eq 1 -and $null -eq $facts -and $null -eq $envelope.execution -and
                (Test-CliSmokeEqual $envelope.data.state_source 'read') -and
                (Test-CliSmokeEqual $envelope.data.server_info_read 'before_request') -and
                -not (Test-CliLifecycleWarning $envelope 'sdk-connected-application-not-running') -and
                $null -ne $row.sdk_state -and $null -ne $row.spatial_analyzer_state -and
                (Test-CliLifecycleCoherentState $envelope.data $Package.spatial_analyzer_target)
        }
        Assert-LifecycleCheck 'command_outcome' $successful
        if ($isStatus) { Save-LifecycleRevisions $row }
        $envelope.data
    }

    function Get-LifecycleRefusalEffect($Spec, $Snapshot, $Arguments, [bool]$EffectReached) {
        # A refusal can observe an effect already present before this request.
        # Match the CLI's error classification for these snapshots.
        switch -CaseSensitive ($Spec.rpc) {
            'StartSpatialAnalyzerSdk' {
                if (Test-CliSmokeEqual $Snapshot.sdk_state 'SPATIAL_ANALYZER_SDK_STATE_RUNNING') {
                    $unverified = Test-CliSmokeEqual $Snapshot.execution_readiness_state 'SPATIAL_ANALYZER_EXECUTION_READINESS_STATE_UNVERIFIED'
                    $EffectReached = (Test-CliSmokeEqual $Snapshot.recovery_state 'SPATIAL_ANALYZER_SDK_RECOVERY_STATE_NOT_REQUIRED') -and
                        $(if (Test-CliSmokeEqual $Snapshot.connection_state 'SPATIAL_ANALYZER_CONNECTION_STATE_CONNECTED') {
                            $unverified -or (Test-CliSmokeEqual $Snapshot.execution_readiness_state 'SPATIAL_ANALYZER_EXECUTION_READINESS_STATE_EXECUTION_READY')
                        } else { $unverified -and $null -eq $Snapshot.application_generation -and
                            (Get-CliSmokeToken $Snapshot.connection_state @('SPATIAL_ANALYZER_CONNECTION_STATE_DISCONNECTED',
                                'SPATIAL_ANALYZER_CONNECTION_STATE_FAULTED')) })
                }
            }
            'StopSpatialAnalyzerSdk' {
                $EffectReached = $EffectReached -and $null -eq $Snapshot.application_generation -and
                    (Test-CliSmokeEqual $Snapshot.connection_state 'SPATIAL_ANALYZER_CONNECTION_STATE_DISCONNECTED') -and
                    (Test-CliSmokeEqual $Snapshot.execution_readiness_state 'SPATIAL_ANALYZER_EXECUTION_READINESS_STATE_UNVERIFIED') -and
                    (Test-CliSmokeEqual $Snapshot.recovery_state 'SPATIAL_ANALYZER_SDK_RECOVERY_STATE_NOT_REQUIRED')
            }
            'CloseOwnedSpatialAnalyzer' {
                $EffectReached = $EffectReached -or ((Test-CliSmokeEqual $Snapshot.application_state 'SPATIAL_ANALYZER_APPLICATION_STATE_EXITED') -and
                    (Get-CliLifecycleGeneration $Snapshot.application_generation) -eq $Arguments.expected_application_generation)
            }
        }
        if ($EffectReached) { 'reached' } else { 'not_reached' }
    }

    function Test-LifecycleAcknowledgementSnapshot($Spec, $Data) {
        if (-not $Spec.method.StartsWith($sdkService + '/', [StringComparison]::Ordinal)) {
            return (Test-CliLifecycleCoherentState $Data $Package.spatial_analyzer_target)
        }
        $sdk = Get-CliLifecycleState $Data.sdk_state
        if (-not (Test-CliLifecycleSdkSnapshot $Data.sdk_state $sdk) -or
            -not (Test-CliSmokeEqual $Data.sdk_state.recovery_state 'SPATIAL_ANALYZER_SDK_RECOVERY_STATE_NOT_REQUIRED')) {
            return $false
        }
        if (Test-CliSmokeEqual $Spec.rpc $connect.rpc) {
            return (Test-PinnedReady $Data) -and (Test-CliSmokeEqual $sdk.connection_state 'SPATIAL_ANALYZER_CONNECTION_STATE_CONNECTED') -and
                (Test-CliSmokeEqual $Data.sdk_state.execution_readiness_state 'SPATIAL_ANALYZER_EXECUTION_READINESS_STATE_EXECUTION_READY')
        }
        (Test-CliSmokeEqual $sdk.connection_state 'SPATIAL_ANALYZER_CONNECTION_STATE_DISCONNECTED') -and
            (Test-CliSmokeEqual $Data.sdk_state.execution_readiness_state 'SPATIAL_ANALYZER_EXECUTION_READINESS_STATE_UNVERIFIED') -and
            [object]::Equals($sdk.ready_for_mp, $false) -and $null -eq $Data.sdk_state.application_generation -and
            ((Test-CliSmokeEqual $Spec.rpc $stop.rpc) -or $sdk.sdk_generation)
    }

    function Confirm-LifecycleResult {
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
        $external = Test-CliSmokeEqual $Run 'A'
        $ownership = if ($external) { 'EXTERNAL' } else { 'SERVER_LAUNCHED' }
        $diagnostic = if ($external) { 'external-spatial-analyzer-running' } else { 'spatial-analyzer-running' }
        $appPin -and (Test-AppRunning $App $ownership) -and
            (Get-CliLifecycleGeneration $App.application_generation) -eq $appPin -and
            ((Test-CliSmokeEqual $App.diagnostic_code $diagnostic) -or
             ($state.sent.ContainsKey($close.rpc) -and (Test-CliSmokeEqual $App.diagnostic_code 'spatial-analyzer-close-not-accepted')))
    }

    function Test-PinnedReady($Data) {
        (Test-CliSmokeEqual $Data.sdk_state.sdk_state 'SPATIAL_ANALYZER_SDK_STATE_READY') -and
            (Get-CliLifecycleGeneration $Data.sdk_state.sdk_generation) -eq $sdkPin -and
            (Get-CliLifecycleGeneration $Data.sdk_state.application_generation) -eq $appPin -and
            (Test-AppPinned $Data.spatial_analyzer_state) -and (Test-ActivatedSdkPinned $Data.server_info)
    }

    function Test-ActivatedSdkPinned($Info) {
        $claim = $Info.activated_sdk_identity
        $sdkIdentity -and (Test-CliSmokeEqual $claim.source $sdkIdentity.source) -and
            (Test-CliSmokeEqual $claim.match_state $sdkIdentity.match_state) -and
            (($null -eq $claim.version -and $null -eq $sdkIdentity.version) -or (Test-CliSmokeEqual $claim.version $sdkIdentity.version))
    }

    function Test-AppAbsent($App) {
        (Test-CliSmokeEqual $App.application_state 'SPATIAL_ANALYZER_APPLICATION_STATE_NOT_RUNNING') -and
            (Test-CliSmokeEqual $App.ownership 'SPATIAL_ANALYZER_OWNERSHIP_NONE') -and $null -eq $App.application_generation
    }

    function Test-AppLaunchable($App) {
        # The shared coherence check has already verified the ownership,
        # diagnostic and generation appropriate to each of these states.
        [bool](Get-CliSmokeToken $App.application_state @('SPATIAL_ANALYZER_APPLICATION_STATE_NOT_RUNNING',
            'SPATIAL_ANALYZER_APPLICATION_STATE_EXITED', 'SPATIAL_ANALYZER_APPLICATION_STATE_FAULTED'))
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

    function Observe-LifecycleHandoff {
        $state.handingOff = $true
        try {
            $observed = Invoke-LifecycleStep $status -OnSurface CLI
            $sdk = Get-CliLifecycleState $observed.sdk_state
            $app = Get-CliLifecycleState $observed.spatial_analyzer_state -Application
            $sdkMatch = if (-not $sdk.sdk_generation -or -not $state.sent.ContainsKey($start.rpc)) { 'no' }
                elseif (-not $sdkPin) { 'unconfirmed' }
                elseif ($sdk.sdk_generation -ne $sdkPin) { 'no' }
                elseif (Test-ActivatedSdkPinned $observed.server_info) { 'yes' }
                else { 'unconfirmed' }
            $appMatch = if (-not $app.application_generation -or -not $state.sent.ContainsKey($launch.rpc) -or
                (Test-CliSmokeEqual $app.ownership 'SPATIAL_ANALYZER_OWNERSHIP_EXTERNAL') -or
                (Test-CliSmokeEqual $observed.spatial_analyzer_state.diagnostic_code 'external-spatial-analyzer-exited')) { 'no' }
                elseif (-not $appPin) { 'unconfirmed' }
                elseif ($app.application_generation -eq $appPin) { 'yes' }
                else { 'no' }
            $RunState.station_observation = @{
                sdk_state = $sdk.sdk_state.Substring('SPATIAL_ANALYZER_SDK_STATE_'.Length)
                application_state = $app.application_state.Substring('SPATIAL_ANALYZER_APPLICATION_STATE_'.Length)
                sdk_match = $sdkMatch
                application_match = $appMatch
            }
            $Evidence.handoff.passed = $true
        }
        catch {
            # Keep the original failure. A failed or unverified observation is
            # represented by handoff.passed and the unsuccessful call's checks.
        }
    }

    function Stop-PhaseClient {
        if ((-not (Test-CliSmokeEqual $Surface 'MCP')) -or $state.mcpEnded) { return }
        $state.mcpEnded = $true
        & $EndMcp
    }

    try {
        $before = Invoke-LifecycleStep $status
        Assert-LifecycleCheck 'sdk_stopped' ((Test-SdkStopped $before.sdk_state) -and
            [object]::Equals($before.server_info.ready_for_mp, $false))
        if ((Test-CliSmokeEqual $Run 'A')) {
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
            Assert-LifecycleCheck 'owned_scenario_requires_no_spatial_analyzer' (Test-AppLaunchable $before.spatial_analyzer_state)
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
        $identity = $started.server_info.connected_spatial_analyzer_identity
        Assert-LifecycleCheck 'connected_spatial_analyzer_attestation_not_absent' (
            (Test-CliSmokeEqual $identity.source 'RUNTIME_IDENTITY_EVIDENCE_SOURCE_UNAVAILABLE') -and
            (Test-CliSmokeEqual $identity.match_state 'RUNTIME_IDENTITY_MATCH_STATE_UNAVAILABLE') -and $null -eq $identity.version)
        $state.check = 'after_start'
        # The packaged fixture proves the worker image before it can Connect.
        # If that proof fails, leave the state to the harness that owns the server.
        & $AfterStart
        $sdkPin = $candidate
        $sdkIdentity = $started.server_info.activated_sdk_identity
        Confirm-LifecycleResult
        Assert-LifecycleCheck 'sdk_did_not_become_execution_ready' (
            Test-CliSmokeEqual $started.server_info.activated_sdk_identity.match_state 'RUNTIME_IDENTITY_MATCH_STATE_EXACT_MATCH')
        $pin = @{ expected_sdk_generation = $sdkPin }
        $ready = Invoke-LifecycleStep $connect $pin
        Assert-LifecycleCheck 'sdk_did_not_become_execution_ready' (
            (Test-PinnedReady $ready) -and (Test-CliSmokeEqual $ready.server_info_read 'after_request'))
        Confirm-LifecycleResult
        if ((Test-CliSmokeEqual $Run 'A')) {
            $beforeCall = Invoke-LifecycleStep $status
            Assert-LifecycleCheck 'sdk_did_not_become_execution_ready' (
                (Test-PinnedReady $beforeCall))
            $null = Invoke-LifecycleStep $call
        }
        Invoke-CheckedStop
        if ((Test-CliSmokeEqual $Run 'B')) {
            $beforeClose = Invoke-LifecycleStep $status
            Assert-LifecycleCheck 'sdk_stopped' (Test-SdkStopped $beforeClose.sdk_state)
            $app = $beforeClose.spatial_analyzer_state
            Assert-LifecycleCheck 'spatial_analyzer_was_not_launched_owned' (Test-AppPinned $app)
            Invoke-CheckedClose
        }
        $after = Invoke-LifecycleStep $status
        Assert-LifecycleCheck 'sdk_stopped' (Test-SdkStopped $after.sdk_state)
        $expectedApplication = if ((Test-CliSmokeEqual $Run 'B')) {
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
        $Evidence.handoff = New-CliLifecycleHandoff
        $RunState.handoff = $Evidence.handoff
        $RunState.handoff_dispatch_start = [int]$RunState.changing_dispatches
        $RunState.station_observation = $null
        try { Stop-PhaseClient }
        catch {
            $Evidence.secondary_cleanup_diagnostic_codes.Add('mcp_cleanup')
        }
        if ($state.sent.Count -gt 0 -and -not $RunState.client_exit_unconfirmed -and -not $RunState.progress_io_failed) {
            Observe-LifecycleHandoff
        }
        $Evidence.handoff.changes_sent = [int]$RunState.changing_dispatches - $RunState.handoff_dispatch_start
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

function Register-CliLifecycleDispatch($ClientState, [bool]$ChangesStation, [bool]$IsHandoffStatus) {
    if ($null -eq $ClientState) { return }
    if ($ClientState['client_exit_unconfirmed'] -or ($ClientState['handoff'] -and -not $IsHandoffStatus)) {
        throw 'CLI lifecycle check failed.'
    }
    if ($ChangesStation) { $ClientState.changing_dispatches = [int]$ClientState['changing_dispatches'] + 1 }
}

function Invoke-CliLifecycleProcess($Info, [int]$TimeoutSeconds, $ClientState = (Get-Variable RunState -ValueOnly -ErrorAction SilentlyContinue),
    [scriptblock]$StartProcess = { param($StartInfo) [Diagnostics.Process]::Start($StartInfo) }) {
    $arguments = $Info.ArgumentList
    $lifecycle = (Test-CliSmokeEqual $arguments[0] 'lifecycle')
    $status = $lifecycle -and (Test-CliSmokeEqual $arguments[1] 'status')
    $grantFreeStatus = $status -and $arguments.Count -eq 4 -and (Test-CliSmokeEqual $arguments[2] '--endpoint')
    $timer = [Diagnostics.Stopwatch]::StartNew()
    Register-CliLifecycleDispatch $ClientState ($lifecycle -and -not $status) $grantFreeStatus
    if ($null -ne $ClientState) { $ClientState.client_exit_unconfirmed = $true }
    $failure = $null
    $child = & $StartProcess $Info
    try {
        $output = $child.StandardOutput.ReadToEndAsync()
        $errors = $child.StandardError.BaseStream.CopyToAsync([IO.Stream]::Null)
        if (-not $child.WaitForExit($TimeoutSeconds * 1000)) { throw [TimeoutException]::new('CLI child timed out.') }
        if ($null -ne $ClientState) { $ClientState.client_exit_unconfirmed = $false }
        $drain = [TimeSpan]::FromSeconds(2)
        $null = $errors.WaitAsync($drain).GetAwaiter().GetResult()
        @{
            text = $output.WaitAsync($drain).GetAwaiter().GetResult()
            exit_code = $child.ExitCode
        }
    }
    catch {
        $failure = $_.Exception
        $stillRunning = $true
        try { $stillRunning = -not $child.HasExited } catch {}
        if ($stillRunning -or $failure.GetBaseException() -is [TimeoutException]) {
            $failure.Data['duration_to_abandonment'] = $timer.ElapsedMilliseconds
        }
        $reaped = Stop-OwnedCliLifecycleProcess $child
        if ($null -ne $ClientState) { $ClientState.client_exit_unconfirmed = -not $reaped }
        if (-not $reaped) { $failure.Data['client_exit_unconfirmed'] = $true }
        throw $failure
    }
    finally {
        try { $child.Dispose() }
        catch { if (-not $failure) { throw } }
    }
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
    $toolCall = Test-CliSmokeEqual $Method 'tools/call'
    $changingTool = $toolCall -and (Get-CliSmokeToken $Parameters.name @(
        'briosa_start_spatial_analyzer_sdk', 'briosa_connect_to_spatial_analyzer', 'briosa_reconnect_to_spatial_analyzer',
        'briosa_stop_spatial_analyzer_sdk', 'briosa_recover_spatial_analyzer_sdk', 'briosa_launch_spatial_analyzer',
        'briosa_close_owned_spatial_analyzer'))
    Register-CliLifecycleDispatch (Get-Variable RunState -ValueOnly -ErrorAction SilentlyContinue) $changingTool $false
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
    if ((Test-CliSmokeEqual $Surface 'MCP')) {
        if ($Spec['operation_id']) { $Arguments = @{ operation_id = $Spec.operation_id } }
        if ((Test-CliSmokeEqual $Spec.command 'call')) { $Arguments.request = @{} }
        $timer = [Diagnostics.Stopwatch]::StartNew()
        try {
            $result = Invoke-CliLifecycleMcpMessage $Wire 'tools/call' @{ name = $Spec.tool; arguments = $Arguments } $Id
        }
        catch {
            $failure = $_.Exception
            $failure.Data['duration_to_abandonment'] = $timer.ElapsedMilliseconds
            try { Stop-CliLifecycleMcp $Wire -Abandon }
            finally {
                if ($Wire.client_exit_unconfirmed) {
                    $failure.Data['client_exit_unconfirmed'] = $true
                    if ($null -ne $RunState) { $RunState.client_exit_unconfirmed = $true }
                }
            }
            throw
        }
        return @{ envelope = $result.structuredContent; is_error = $result.isError; exit_code = $null }
    }
    $cliArguments = @($Spec.command.Split(' ')) + @('--endpoint', $Wire.endpoint)
    if ($Spec['operation_id']) { $cliArguments += $Spec.operation_id }
    if ((Test-CliSmokeEqual $Spec.command 'call')) { $cliArguments += @('--json', '{}') }
    if ($Spec['rpc']) {
        $cliArguments += @('--allow', 'sdk-lifecycle')
        if ((Test-CliSmokeEqual $Wire.run 'B')) { $cliArguments += @('--allow', 'application-lifecycle') }
    }
    if ($Arguments['start_minimized']) { $cliArguments += '--start-minimized' }
    if ($Arguments['expected_sdk_generation']) { $cliArguments += @('--expected-sdk-generation', [string]$Arguments.expected_sdk_generation) }
    if ($Arguments['expected_application_generation']) {
        $cliArguments += @('--expected-application-generation', [string]$Arguments.expected_application_generation)
    }
    $startInfo = New-CliLifecycleStartInfo $Wire.exe $cliArguments $Wire.local_app_data
    $result = Invoke-CliLifecycleProcess $startInfo 645
    $envelope = $null
    try { $envelope = ConvertFrom-CliSmokeJson $result.text }
    catch { } # Keep the process exit code, including when the envelope is absent.
    @{ envelope = $envelope; exit_code = $result.exit_code }
}

function Start-CliLifecycleMcp($Wire, $Evidence, [scriptblock]$Progress,
    $ClientState = (Get-Variable RunState -ValueOnly -ErrorAction SilentlyContinue)) {
    # Each of these is part of MCP setup rather than a lifecycle RPC.
    foreach ($command in @('mcp', 'initialize', 'notifications/initialized')) {
        $row = [ordered]@{
            step = $Evidence.calls.Count + 1; surface = 'MCP'; command = $command
            outcome = 'response_unavailable'; exit_code = $null; duration_ms = $null; duration_to_abandonment = $false
        }
        $Evidence.calls.Add($row)
        Write-CliLifecycleProgress $Progress $row $ClientState
        $timer = [Diagnostics.Stopwatch]::StartNew()
        try {
            switch -CaseSensitive ($command) {
                'mcp' {
                    $startInfo = New-CliLifecycleStartInfo $Wire.exe @('mcp', '--allow', 'sdk-lifecycle',
                        '--endpoint', $Wire.endpoint) $Wire.local_app_data
                    $startInfo.RedirectStandardInput = $true
                    $startInfo.StandardInputEncoding = [Text.UTF8Encoding]::new($false, $true)
                    Register-CliLifecycleDispatch $ClientState $false $false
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
            Write-CliLifecycleProgress $Progress $row $ClientState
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
        $Wire.mcp = $null
        $clientState = Get-Variable RunState -ValueOnly -ErrorAction SilentlyContinue
        if ($Wire['client_exit_unconfirmed'] -and $null -ne $clientState) { $clientState.client_exit_unconfirmed = $true }
        try { $child.Dispose() }
        catch { if (-not $Wire['client_exit_unconfirmed']) { throw } }
    }
}

function New-CliLifecycleEvidence {
    [ordered]@{
        server = $null
        calls = [Collections.Generic.List[object]]::new()
        checks = [Collections.Generic.List[object]]::new()
        secondary_cleanup_diagnostic_codes = [Collections.Generic.List[string]]::new()
        handoff = $null
        mcp_process_exit_code = $null
        failed_check = $null
        failed_step = $null
        passed = $false
    }
}
