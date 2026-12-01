[CmdletBinding()]
param(
    [string]$WorkflowPath,
    [ValidateSet("2026.1.0529.7", "2024.1.0508.5")]
    [string]$SpatialAnalyzerVersion = "2026.1.0529.7"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

if (-not $WorkflowPath) {
    $workflowName = if ($SpatialAnalyzerVersion -eq "2024.1.0508.5") {
        "licensed-sa-2024.yml"
    } else {
        "licensed-sa.yml"
    }
    $WorkflowPath = Join-Path $PSScriptRoot "../.github/workflows/$workflowName"
}
$targetSlug = $SpatialAnalyzerVersion.Replace('.', '-')

$resolvedWorkflowPath = [IO.Path]::GetFullPath($WorkflowPath)
if (-not (Test-Path -LiteralPath $resolvedWorkflowPath -PathType Leaf)) {
    throw "The licensed SpatialAnalyzer workflow '$resolvedWorkflowPath' is missing."
}

$workflow = Get-Content -LiteralPath $resolvedWorkflowPath -Raw

function Assert-WorkflowPattern {
    param(
        [Parameter(Mandatory)][string]$Pattern,
        [Parameter(Mandatory)][string]$Message
    )

    if ($workflow -notmatch $Pattern) {
        throw $Message
    }
}

Assert-WorkflowPattern '(?m)^  workflow_dispatch:\s*$' `
    "The licensed workflow must be manually dispatched."
$connectedSaRequired = if ($SpatialAnalyzerVersion -eq "2024.1.0508.5") { 'true' } else { 'false' }
foreach ($inputDefinition in @{
        activated_sdk_attested_version = 'true'
        activated_sdk_attestation_reference = 'true'
        connected_sa_attested_version = $connectedSaRequired
        connected_sa_attestation_reference = $connectedSaRequired
    }.GetEnumerator()) {
    $name = $inputDefinition.Key
    $required = $inputDefinition.Value
    Assert-WorkflowPattern "(?m)^ {6}${name}:\r?\n(?: {8}[^\r\n]*\r?\n)*? {8}required: $required[ \t]*\r?$" `
        "The licensed workflow must set required to $required for '$name'."
}
if ($workflow -match
    '(?m)^  (pull_request|pull_request_target|push|workflow_run|repository_dispatch):') {
    throw "The licensed workflow must not accept automatic or untrusted triggers."
}

Assert-WorkflowPattern "github\.repository == 'spatialanalyzer/briosa'" `
    "The licensed workflow must pin the repository identity."
Assert-WorkflowPattern "github\.ref == 'refs/heads/main'" `
    "The licensed workflow must reject non-main refs."
Assert-WorkflowPattern "github\.event_name == 'workflow_dispatch'" `
    "The licensed workflow must reject other event types."
Assert-WorkflowPattern "(?m)^  group: licensed-sa-$targetSlug\s*$" `
    "The licensed workflow must serialize exact-target runs."
Assert-WorkflowPattern ("(?m)^      BRIOSA_TARGET_ROOT: targets/" + [regex]::Escape($SpatialAnalyzerVersion) + "\s*$") `
    "The licensed workflow must build the selected exact-target product."
Assert-WorkflowPattern ("spatial_analyzer_target = '" + [regex]::Escape($SpatialAnalyzerVersion) + "'") `
    "The trusted payload manifest must identify the selected exact target."
Assert-WorkflowPattern '(?m)^  cancel-in-progress: false\s*$' `
    "An in-flight licensed run must never be cancelled by a later dispatch."

$protectedJobMatch = [regex]::Match(
    $workflow,
    '(?ms)^  licensed-sa:\r?\n(?<job>.*)\z')
if (-not $protectedJobMatch.Success) {
    throw "The protected licensed-sa job is missing or is not the final job."
}

$protectedJob = $protectedJobMatch.Groups['job'].Value
$protectedJobSections = [regex]::Match(
    $protectedJob,
    '(?ms)\A(?<preamble>.*?)^    steps:\s*\r?\n(?<steps>.*)\z')
if (-not $protectedJobSections.Success) {
    throw "The protected licensed-sa job is missing its steps boundary."
}

$protectedJobPreamble = $protectedJobSections.Groups['preamble'].Value
if ($protectedJobPreamble -match '\$\{\{\s*runner\.') {
    throw (
        "The runner context is unavailable before protected-job steps begin; " +
        "derive runner paths inside a step instead.")
}

$protectedSteps = $protectedJobSections.Groups['steps'].Value
$runRootInitializer = [regex]::Match(
    $protectedSteps,
    '(?ms)\A      - name: Initialize isolated run directory\r?\n(?<step>.*?)(?=^      - name:|\z)')
if (-not $runRootInitializer.Success) {
    throw "The protected job must initialize its isolated run directory first."
}

$initializerStep = $runRootInitializer.Groups['step'].Value
foreach ($requiredInitializerPattern in @(
        '\$env:RUNNER_TEMP',
        '\$env:GITHUB_ENV',
        'RUN_ROOT=\$runRoot',
        '\$runRoot\.StartsWith\(')) {
    if ($initializerStep -notmatch $requiredInitializerPattern) {
        throw (
            "The protected run-directory initializer is missing required policy " +
            "'$requiredInitializerPattern'.")
    }
}

foreach ($requiredPattern in @(
        "(?m)^    environment: licensed-sa-$targetSlug\s*$",
        '(?m)^      group: briosa-licensed-sa\s*$',
        "(?m)^      labels: \[self-hosted, windows, x64, briosa-licensed, sa-$targetSlug\]\s*$",
        'actions/download-artifact@',
        'Test-LicensedRunnerState\.ps1',
        '-ConfirmLicensedSpatialAnalyzerTest',
        '-LifecycleClientPath',
        'lifecycle-client\\Briosa\.LifecycleClient\.exe',
        '-ActivatedSdkAttestedVersion',
        '-ActivatedSdkAttestationReference',
        '(?m)^        if: always\(\)\s*$')) {
    if ($protectedJob -notmatch $requiredPattern) {
        throw "The protected licensed-sa job is missing required policy '$requiredPattern'."
    }
}

foreach ($parameter in @('ConnectedSpatialAnalyzerAttestedVersion', 'ConnectedSpatialAnalyzerAttestationReference')) {
    $argumentPattern = if ($connectedSaRequired -eq 'true') {
        "-$parameter\b"
    } else {
        '\$connectedSaArguments\.' + $parameter + '\s*='
    }
    if ($protectedJob -notmatch $argumentPattern) {
        throw "The protected licensed-sa job must forward '$parameter'."
    }
}
if ($connectedSaRequired -eq 'false' -and $protectedJob -notmatch '-NoBuild @connectedSaArguments\b') {
    throw "The protected licensed-sa job must pass the optional connected SpatialAnalyzer inputs to the smoke test."
}

if ($protectedJob -match 'actions/checkout@') {
    throw "The licensed runner must not check out repository content."
}

Assert-WorkflowPattern '(?ms)^  prepare:\r?\n.*?^    runs-on: windows-latest\s*$' `
    "The payload must be prepared on a GitHub-hosted Windows runner."
Assert-WorkflowPattern 'persist-credentials: false' `
    "The hosted checkout must not persist Git credentials."
Assert-WorkflowPattern 'payload_sha256' `
    "The protected job must verify the hosted payload hash."

$actionReferences = [regex]::Matches(
    $workflow,
    '(?m)^\s*-?\s*uses:\s+[^@\s]+@(?<reference>[^\s#]+)')
if ($actionReferences.Count -eq 0) {
    throw "The licensed workflow did not declare any action references."
}

foreach ($actionReference in $actionReferences) {
    if ($actionReference.Groups['reference'].Value -notmatch '^[0-9a-f]{40}$') {
        throw "Every action in the licensed workflow must use an immutable commit SHA."
    }
}

Write-Host "Licensed SpatialAnalyzer workflow policy verification passed."
