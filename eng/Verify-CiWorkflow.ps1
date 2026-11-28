[CmdletBinding()]
param(
    [string]$WorkflowPath = (Join-Path $PSScriptRoot "../.github/workflows/ci.yml"),

    # The repository whose release workflow, .github actions and eng scripts are checked.
    [string]$RepositoryRoot = (Join-Path $PSScriptRoot "..")
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$resolvedWorkflowPath = [IO.Path]::GetFullPath($WorkflowPath)
if (-not (Test-Path -LiteralPath $resolvedWorkflowPath -PathType Leaf)) {
    throw "Ordinary CI workflow '$resolvedWorkflowPath' does not exist."
}

$expectedPrefix = @(
    "name: CI",
    "",
    "on:",
    "  push:",
    "    branches:",
    "      - main",
    "  pull_request:",
    "    branches:",
    "      - main",
    "",
    "concurrency:",
    '  group: ci-${{ github.workflow }}-${{ github.event.pull_request.number || github.ref }}',
    "  cancel-in-progress: true",
    "",
    "permissions:",
    "  contents: read"
)

$actualLines = @(Get-Content -LiteralPath $resolvedWorkflowPath)
if ($actualLines.Count -lt $expectedPrefix.Count) {
    throw "Ordinary CI workflow is missing the reviewed trigger, concurrency, or permission policy."
}

for ($index = 0; $index -lt $expectedPrefix.Count; $index++) {
    if ($actualLines[$index] -cne $expectedPrefix[$index]) {
        throw (
            "Ordinary CI workflow policy differs at line {0}. Expected '{1}', found '{2}'." -f
            ($index + 1),
            $expectedPrefix[$index],
            $actualLines[$index])
    }
}

# The reviewed tables that govern admission and request mapping (#293, #243) and the
# release-trust workflow policy (#249) are CI gates, not review aids.
$workflowText = Get-Content -LiteralPath $resolvedWorkflowPath -Raw
foreach ($gate in @(
        './eng/Test-OperationClassificationTwins.ps1 -Strict',
        './eng/Test-OperationConditionalOptions.ps1',
        './eng/Test-ArgumentDefaults.ps1',
        'python eng/classification/audit_scalar_presence.py --check',
        './eng/Verify-ReleaseWorkflowPolicy.ps1',
        './eng/Test-CiWorkflowPolicyChecks.ps1')) {
    if (-not [regex]::IsMatch($workflowText, '(?m)^\s+run: ' + [regex]::Escape($gate) + '\s*$')) {
        throw "Ordinary CI workflow must run the reviewed table gate '$gate'."
    }
}

$resolvedRepositoryRoot = [IO.Path]::GetFullPath($RepositoryRoot)

# Every dotnet test that ordinary CI or the release workflow can reach reports a hung test
# host and names its unfinished tests instead of running to the job limit (#467): each
# step of any workflow, and each eng script, that runs dotnet test passes both settings.
$hangSettings = [ordered]@{
    '--blame-hang-timeout 3m'     = '--blame-hang-timeout[''"]?[\s,]+[''"]?3m(?![\w.])'
    '--blame-hang-dump-type none' = '--blame-hang-dump-type[''"]?[\s,]+[''"]?none(?![\w.])'
}
$dotnetTestCommand = '\bdotnet(?:\.exe)?\s+test\b'
# An eng script builds its own argument list, for example @("test", $project, ...).
$dotnetTestArgument = '(?m)^\s*(?:\$\w+\s*=\s*@\(\s*)?["'']test["'']\s*,'

function Get-MissingHangSettings([string]$Text) {
    @($hangSettings.Keys | Where-Object { $Text -notmatch $hangSettings[$_] })
}

function Remove-CommentLines([string[]]$Lines) {
    ($Lines | Where-Object { $_ -notmatch '^\s*#' }) -join "`n"
}

$hangFindings = [Collections.Generic.List[string]]::new()
$releaseWorkflowPath = Join-Path $resolvedRepositoryRoot '.github/workflows/release.yml'
if (-not (Test-Path -LiteralPath $releaseWorkflowPath -PathType Leaf)) {
    throw "Release workflow '$releaseWorkflowPath' does not exist."
}
$workflowsToCheck = @($resolvedWorkflowPath) + @(
    Get-ChildItem -LiteralPath (Join-Path $resolvedRepositoryRoot '.github/workflows') -File -Include '*.yml', '*.yaml' -Recurse |
        ForEach-Object FullName | Where-Object { $_ -ne $resolvedWorkflowPath })
foreach ($workflow in $workflowsToCheck) {

    # A step runs from its list item to the next line indented no deeper than that item.
    $lines = @(Get-Content -LiteralPath $workflow)
    for ($start = 0; $start -lt $lines.Count; $start++) {
        if ($lines[$start] -notmatch '^(?<indent> +)- ') { continue }
        $indent = $Matches.indent.Length
        $end = $start + 1
        while ($end -lt $lines.Count -and
            ($lines[$end].Trim().Length -eq 0 -or ($lines[$end].Length - $lines[$end].TrimStart().Length) -gt $indent)) {
            $end++
        }

        $step = Remove-CommentLines $lines[$start..($end - 1)]
        if ($step -match $dotnetTestCommand) {
            $missing = @(Get-MissingHangSettings $step)
            if ($missing.Count -gt 0) {
                $name = if ($step -match '(?m)^\s*-?\s*name:\s*(?<name>.+?)\s*$') { $Matches.name } else { "at line $($start + 1)" }
                $hangFindings.Add("$(Split-Path -Leaf $workflow) step '$name' runs dotnet test without $($missing -join ' and ').")
            }
        }
    }
}

$scriptRoots = @(Join-Path $resolvedRepositoryRoot 'eng') +
    @(Get-ChildItem -LiteralPath (Join-Path $resolvedRepositoryRoot 'targets') -Directory -ErrorAction SilentlyContinue |
        ForEach-Object { Join-Path $_.FullName 'eng' })
foreach ($script in @($scriptRoots | Where-Object { Test-Path -LiteralPath $_ -PathType Container } |
        ForEach-Object { Get-ChildItem -LiteralPath $_ -Recurse -File -Include '*.ps1', '*.psm1' })) {
    $text = Remove-CommentLines @(Get-Content -LiteralPath $script.FullName)
    if ($text -match $dotnetTestCommand -or $text -match $dotnetTestArgument) {
        $missing = @(Get-MissingHangSettings $text)
        if ($missing.Count -gt 0) {
            $relative = [IO.Path]::GetRelativePath($resolvedRepositoryRoot, $script.FullName).Replace('\', '/')
            $hangFindings.Add("'$relative' runs dotnet test without $($missing -join ' and ').")
        }
    }
}

if ($hangFindings.Count -gt 0) {
    throw ("Every dotnet test that CI or the release workflow runs must pass --blame-hang-timeout 3m and " +
        "--blame-hang-dump-type none: " + ($hangFindings -join ' '))
}

$githubDirectory = Join-Path $resolvedRepositoryRoot '.github'
foreach ($file in Get-ChildItem -LiteralPath $githubDirectory -Recurse -File -Include '*.yml', '*.yaml') {
    $actionReferences = [regex]::Matches(
        (Get-Content -LiteralPath $file.FullName -Raw),
        '(?m)^\s*-?\s*uses:\s+[^@\s]+@(?<reference>[^\s#]+)')
    foreach ($actionReference in $actionReferences) {
        if ($actionReference.Groups['reference'].Value -notmatch '^[0-9a-f]{40}$') {
            throw "External actions in '$($file.Name)' must use immutable commit SHAs."
        }
    }
}

Write-Host (
    "Ordinary CI workflow runs pull-request validation once, limits push validation to main, " +
    "cancels superseded runs, retains read-only contents permission, and runs the reviewed table gates. " +
    "Every dotnet test in CI, the release workflow and the eng scripts reports a hung test host. " +
    "External workflow and composite actions use immutable commit SHAs.")
