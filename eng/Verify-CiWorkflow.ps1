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
# host and names its unfinished tests instead of running to the job limit (#467). Each
# dotnet test invocation in a step of any workflow, or in an eng script, must carry both
# settings itself; another invocation in the same step or script does not count. An
# invocation is a command line, with its continuations joined and a folded YAML block
# folded, from "dotnet test" to the next unquoted ; && || or |, or a PowerShell argument
# array written as @("test", ...), from @( to its closing ). The check does not see an
# invocation whose command or arguments come from a variable or splatting built
# elsewhere (dotnet $command, dotnet @arguments with "test" added later), settings
# appended to an array after it is written (reported as missing), other runners such as
# vstest.console or Start-Process, or composite actions outside .github/workflows.
$hangSettings = [ordered]@{
    '--blame-hang-timeout 3m'     = '--blame-hang-timeout[''"]?[\s,]+[''"]?3m(?![\w.])'
    '--blame-hang-dump-type none' = '--blame-hang-dump-type[''"]?[\s,]+[''"]?none(?![\w.])'
}
$dotnetTestCommand = '\bdotnet(?:\.exe)?\s+test\b'
$dotnetTestArray = '@\(\s*["'']test["'']\s*,'

function Get-MissingHangSettings([string]$Text) {
    @($hangSettings.Keys | Where-Object { $Text -notmatch $hangSettings[$_] })
}

function Remove-CommentLines([string[]]$Lines) {
    ($Lines | Where-Object { $_ -notmatch '^\s*#' }) -join "`n"
}

# The end of a command: the first ; && || or | outside quotes.
function Get-CommandText([string]$Text) {
    $quote = [char]0
    for ($index = 0; $index -lt $Text.Length; $index++) {
        $character = $Text[$index]
        if ($quote -ne [char]0) {
            if ($character -eq $quote) { $quote = [char]0 }
        }
        elseif ($character -eq '"' -or $character -eq "'") {
            $quote = $character
        }
        elseif ($character -eq ';' -or $character -eq '|' -or
            ($character -eq '&' -and $index + 1 -lt $Text.Length -and $Text[$index + 1] -eq '&')) {
            return $Text.Substring(0, $index)
        }
    }
    $Text
}

# The PowerShell array literal whose opening parenthesis is at Open, through its match.
function Get-ArrayText([string]$Text, [int]$Open) {
    $depth = 0
    $quote = [char]0
    for ($index = $Open; $index -lt $Text.Length; $index++) {
        $character = $Text[$index]
        if ($quote -ne [char]0) {
            if ($character -eq $quote) { $quote = [char]0 }
        }
        elseif ($character -eq '"' -or $character -eq "'") { $quote = $character }
        elseif ($character -eq '(') { $depth++ }
        elseif ($character -eq ')') {
            $depth--
            if ($depth -eq 0) { return $Text.Substring($Open, $index - $Open + 1) }
        }
    }
    $Text.Substring($Open)
}

function Get-DotnetTestInvocations([string]$Text) {
    $invocations = [Collections.Generic.List[string]]::new()
    # A PowerShell backtick or a shell backslash at the end of a line continues it.
    $joined = [regex]::Replace($Text, '[`\\][ \t]*\r?\n', ' ')
    foreach ($line in $joined -split '\r?\n') {
        $commands = [regex]::Matches($line, $dotnetTestCommand)
        for ($index = 0; $index -lt $commands.Count; $index++) {
            $from = $commands[$index].Index
            $to = if ($index + 1 -lt $commands.Count) { $commands[$index + 1].Index } else { $line.Length }
            $invocations.Add((Get-CommandText $line.Substring($from, $to - $from)))
        }
    }
    foreach ($array in [regex]::Matches($joined, $dotnetTestArray)) {
        $invocations.Add((Get-ArrayText $joined ($array.Index + 1)))
    }
    , $invocations
}

# The command text of one workflow step: its run value, with a literal block kept line by
# line and a folded block folded. A step without a run key is read whole.
function Get-StepCommandText([string[]]$Step) {
    for ($index = 0; $index -lt $Step.Count; $index++) {
        if ($Step[$index] -notmatch '^(?<indent>\s*)(?:-\s+)?run:\s*(?<value>.*?)\s*$') { continue }
        $value = $Matches.value
        $runIndent = $Matches.indent.Length
        if ($value -notmatch '^(?<style>[|>])[+-]?$') { return $value }
        $folded = $Matches.style -eq '>'
        $block = [Collections.Generic.List[string]]::new()
        for ($line = $index + 1; $line -lt $Step.Count; $line++) {
            $text = $Step[$line]
            if ($text.Trim().Length -gt 0 -and ($text.Length - $text.TrimStart().Length) -le $runIndent) { break }
            if ($text -notmatch '^\s*#') { $block.Add($text.Trim()) }
        }
        if (-not $folded) { return $block -join "`n" }
        # Folding joins neighbouring lines with a space; an empty line ends a folded line.
        return (($block -join "`n") -replace '(?<!\n)\n(?!\n)', ' ') -replace '\n+', "`n"
    }
    Remove-CommentLines $Step
}

function Get-Excerpt([string]$Invocation) {
    $text = ($Invocation -replace '\s+', ' ').Trim()
    if ($text.Length -gt 100) { $text = $text.Substring(0, 100) + '...' }
    $text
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

        $step = @($lines[$start..($end - 1)])
        $stepText = Remove-CommentLines $step
        if ($stepText -notmatch $dotnetTestCommand -and $stepText -notmatch $dotnetTestArray) { continue }
        $name = if ($stepText -match '(?m)^\s*-?\s*name:\s*(?<name>.+?)\s*$') { $Matches.name } else { "at line $($start + 1)" }
        foreach ($invocation in (Get-DotnetTestInvocations (Get-StepCommandText $step))) {
            $missing = @(Get-MissingHangSettings $invocation)
            if ($missing.Count -gt 0) {
                $hangFindings.Add("$(Split-Path -Leaf $workflow) step '$name': ``$(Get-Excerpt $invocation)`` lacks $($missing -join ' and ').")
            }
        }
    }
}

$scriptRoots = @(Join-Path $resolvedRepositoryRoot 'eng') +
    @(Get-ChildItem -LiteralPath (Join-Path $resolvedRepositoryRoot 'targets') -Directory -ErrorAction SilentlyContinue |
        ForEach-Object { Join-Path $_.FullName 'eng' })
# This checker and its mutation test hold "dotnet test" only as fixture text and messages.
$policyScripts = @('Verify-CiWorkflow.ps1', 'Test-CiWorkflowPolicyChecks.ps1') |
    ForEach-Object { [IO.Path]::GetFullPath((Join-Path $resolvedRepositoryRoot "eng/$_")) }
foreach ($script in @($scriptRoots | Where-Object { Test-Path -LiteralPath $_ -PathType Container } |
        ForEach-Object { Get-ChildItem -LiteralPath $_ -Recurse -File -Include '*.ps1', '*.psm1' } |
        Where-Object { $policyScripts -notcontains $_.FullName })) {
    $text = Remove-CommentLines @(Get-Content -LiteralPath $script.FullName)
    foreach ($invocation in (Get-DotnetTestInvocations $text)) {
        $missing = @(Get-MissingHangSettings $invocation)
        if ($missing.Count -gt 0) {
            $relative = [IO.Path]::GetRelativePath($resolvedRepositoryRoot, $script.FullName).Replace('\', '/')
            $hangFindings.Add("'$relative': ``$(Get-Excerpt $invocation)`` lacks $($missing -join ' and ').")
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
