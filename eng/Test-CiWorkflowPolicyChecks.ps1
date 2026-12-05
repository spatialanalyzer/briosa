[CmdletBinding()]
param()

# Proves that Verify-CiWorkflow.ps1 rejects a dotnet test invocation that CI or the
# release workflow would run without hang diagnostics (#467), using mutated copies of
# this repository's workflows and eng scripts, and that it reads each invocation on its
# own: another invocation's settings do not count, and a continued command keeps its own.

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$checker = Join-Path $PSScriptRoot 'Verify-CiWorkflow.ps1'
$repository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$temporaryBase = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$root = Join-Path $temporaryBase "briosa-ci-workflow-policy-$([Guid]::NewGuid().ToString('N'))"
$targets = @(Get-ChildItem -LiteralPath (Join-Path $repository 'targets') -Directory | ForEach-Object Name)

# The workflows, the root eng scripts and each target's eng scripts: what the checker reads.
function New-RepositoryCopy([string]$Name) {
    $copy = Join-Path $root ($Name -replace '[^A-Za-z0-9]+', '-')
    $null = New-Item -ItemType Directory -Path (Join-Path $copy 'eng')
    Copy-Item -LiteralPath (Join-Path $repository '.github') -Destination (Join-Path $copy '.github') -Recurse
    Get-ChildItem -LiteralPath (Join-Path $repository 'eng') -File -Filter '*.ps1' |
        Copy-Item -Destination (Join-Path $copy 'eng')
    foreach ($target in $targets) {
        $destination = Join-Path $copy "targets/$target/eng"
        $null = New-Item -ItemType Directory -Path $destination
        Get-ChildItem -LiteralPath (Join-Path $repository "targets/$target/eng") -File -Filter '*.ps1' |
            Copy-Item -Destination $destination
    }
    $copy
}

function Set-Text([string]$Path, [string]$Old, [string]$New) {
    $text = [IO.File]::ReadAllText($Path)
    if (-not $text.Contains($Old, [StringComparison]::Ordinal)) { throw "Fixture text was not found in ${Path}: $Old" }
    [IO.File]::WriteAllText($Path, $text.Replace($Old, $New))
}

# Inserts a step before ci.yml's "Build solution" step.
function Add-CiStep([string]$Copy, [string[]]$Lines) {
    Set-Text "$Copy/.github/workflows/ci.yml" "      - name: Build solution`n" (($Lines -join "`n") + "`n`n      - name: Build solution`n")
}

# Removes one target leg from the package-smoke job's matrix alone: only that job's text
# is edited, whatever else it or another job sets.
function Remove-PackageLeg([string]$Copy, [string]$Leg) {
    $path = "$Copy/.github/workflows/ci.yml"
    $text = [IO.File]::ReadAllText($path)
    $job = [regex]::Match($text, '(?ms)^  package-smoke:\n.*?(?=^  [A-Za-z0-9_-]+:\n|\z)')
    if (-not $job.Success) { throw "Fixture text was not found in ${path}: the package-smoke job" }
    $entry = "          - sa_version: $Leg`n            path: targets/$Leg`n"
    if (-not $job.Value.Contains($entry, [StringComparison]::Ordinal)) { throw "Fixture text was not found in ${path}: $entry" }
    [IO.File]::WriteAllText($path, $text.Remove($job.Index, $job.Length).Insert($job.Index, $job.Value.Replace($entry, '')))
}

function Invoke-Checker([string]$Copy) {
    & $checker -WorkflowPath (Join-Path $Copy '.github/workflows/ci.yml') -RepositoryRoot $Copy 6>$null | Out-Null
}

function Assert-Rejected([string]$Name, [scriptblock]$Mutate, [string]$Pattern) {
    $copy = New-RepositoryCopy $Name
    & $Mutate $copy
    $failure = $null
    try { Invoke-Checker $copy } catch { $failure = $_.Exception.Message }
    if ($null -eq $failure) { throw "$Name was accepted; expected rejection matching '$Pattern'." }
    if ($failure -notmatch $Pattern) { throw "$Name failed with '$failure', expected '$Pattern'." }
}

function Assert-Accepted([string]$Name, [scriptblock]$Mutate) {
    $copy = New-RepositoryCopy $Name
    & $Mutate $copy
    try { Invoke-Checker $copy } catch { throw "$Name was rejected: $($_.Exception.Message)" }
}

# A finding names the invocation between backticks; "." stands for each backtick here.
$both = 'lacks --blame-hang-timeout 3m and --blame-hang-dump-type none\.'
try {
    $null = New-Item -ItemType Directory -Path $root
    Invoke-Checker (New-RepositoryCopy 'unchanged')

    Assert-Rejected 'CI solution tests without the timeout' {
        param($c) Set-Text "$c/.github/workflows/ci.yml" `
            "--results-directory artifacts/test-results/solution`n          --logger trx`n          --blame-hang-timeout 3m`n" `
            "--results-directory artifacts/test-results/solution`n          --logger trx`n"
    } "ci\.yml step 'Run tests': .dotnet test Briosa\.slnx .*? lacks --blame-hang-timeout 3m\."
    Assert-Rejected 'CI Debug tests taking a dump' {
        param($c) Set-Text "$c/.github/workflows/ci.yml" `
            "artifacts/test-results/debug-startup`n          --blame-hang-timeout 3m`n          --blame-hang-dump-type none" `
            "artifacts/test-results/debug-startup`n          --blame-hang-timeout 3m`n          --blame-hang-dump-type full"
    } "ci\.yml step 'Verify development-only gRPC reflection and manual startup': .dotnet test tests/Briosa\.Server\.Tests/.*? lacks --blame-hang-dump-type none\."
    Assert-Rejected 'release tests without hang settings' {
        param($c) Set-Text "$c/.github/workflows/release.yml" `
            "--filter Category!=Performance`n          --blame-hang-timeout 3m`n          --blame-hang-dump-type none`n" `
            "--filter Category!=Performance`n"
    } "release\.yml step 'Run tests': .dotnet test Briosa\.slnx .*? $both"
    Assert-Rejected 'a new CI step' {
        param($c) Add-CiStep $c @('      - name: Extra tests', '        run: dotnet test Briosa.slnx -c Release')
    } "ci\.yml step 'Extra tests': .dotnet test Briosa\.slnx -c Release. $both"
    Assert-Rejected 'two commands in one step, settings on the first only' {
        param($c) Add-CiStep $c @('      - name: Mixed tests', '        shell: pwsh', '        run: |',
            '          dotnet test Briosa.slnx -c Release --blame-hang-timeout 3m --blame-hang-dump-type none',
            '          dotnet test tests/Briosa.Server.Tests/Briosa.Server.Tests.csproj -c Debug')
    } "ci\.yml step 'Mixed tests': .dotnet test tests/Briosa\.Server\.Tests/Briosa\.Server\.Tests\.csproj -c Debug. $both"
    Assert-Rejected 'settings on another command' {
        param($c) Add-CiStep $c @('      - name: Borrowed settings', '        shell: pwsh',
            '        run: dotnet test Briosa.slnx -c Release; Write-Host --blame-hang-timeout 3m --blame-hang-dump-type none')
    } "ci\.yml step 'Borrowed settings': .dotnet test Briosa\.slnx -c Release. $both"
    Assert-Accepted 'a command continued over lines' {
        param($c) Add-CiStep $c @('      - name: Continued tests', '        shell: pwsh', '        run: |',
            '          dotnet test Briosa.slnx -c Release `', '            --blame-hang-timeout 3m `',
            '            --blame-hang-dump-type none')
    }
    Assert-Rejected 'a new workflow' {
        param($c) [IO.File]::WriteAllText("$c/.github/workflows/extra.yml", "name: Extra`non:`n  workflow_dispatch:`n" +
            "jobs:`n  extra:`n    runs-on: windows-latest`n    steps:`n      - name: Extra tests`n        run: dotnet test Briosa.slnx`n")
    } "extra\.yml step 'Extra tests': .dotnet test Briosa\.slnx. $both"
    foreach ($target in $targets) {
        $escaped = [regex]::Escape($target)
        Assert-Rejected "$target runtime performance script without the timeout" {
            param($c) Set-Text "$c/targets/$target/eng/Test-RuntimePerformance.ps1" "    `"--blame-hang-timeout`",`n    `"3m`",`n" ''
        } "'targets/$escaped/eng/Test-RuntimePerformance\.ps1': .\( ?`"test`", .*? lacks --blame-hang-timeout 3m\."
        Assert-Rejected "$target observability script without hang settings" {
            param($c) Set-Text "$c/targets/$target/eng/Test-ObservabilityPerformance.ps1" `
                ",`n    `"--blame-hang-timeout`", `"3m`", `"--blame-hang-dump-type`", `"none`")" ')'
        } "'targets/$escaped/eng/Test-ObservabilityPerformance\.ps1': .\( ?`"test`", .*? $both"
        Assert-Rejected "$target source-host script without hang settings" {
            param($c) Set-Text "$c/targets/$target/eng/Test-LocalSpatialAnalyzerHost.ps1" `
                ",`n        `"--blame-hang-timeout`", `"3m`",`n        `"--blame-hang-dump-type`", `"none`")" ')'
        } "'targets/$escaped/eng/Test-LocalSpatialAnalyzerHost\.ps1': .\( ?`"test`", .*? $both"
    }
    Assert-Rejected 'a second argument array in a covered script' {
        param($c) $path = "$c/targets/$($targets[0])/eng/Test-ObservabilityPerformance.ps1"
        [IO.File]::AppendAllText($path, "`n`$more = @(`"test`", `"Extra.Tests.csproj`")`n")
    } "'targets/$([regex]::Escape($targets[0]))/eng/Test-ObservabilityPerformance\.ps1': .\( ?`"test`", `"Extra\.Tests\.csproj`"\). $both"
    Assert-Rejected 'a new eng script' {
        param($c) [IO.File]::WriteAllText("$c/eng/Test-Extra.ps1", "& dotnet test Briosa.slnx -c Release`n")
    } "'eng/Test-Extra\.ps1': .dotnet test Briosa\.slnx -c Release. $both"

    # Every package leg, SA 2026.1.0529.7 and 2024.1.0508.5, runs the packaged CLI and MCP
    # scenarios (#445, #447).
    $cliRule = 'must run the packaged CLI and MCP scenarios once'
    $cliStep = "      - name: Run packaged CLI and MCP scenarios`n" +
        "        shell: pwsh`n        run: >`n          ./eng/Test-CliScenarios.ps1`n" +
        "          -PackagePath artifacts/package-smoke/briosa-0.1.0-ci-sa-`${{ matrix.target.sa_version }}-win-x64.zip`n`n"
    Assert-Rejected 'CI without the CLI scenarios' {
        param($c) Set-Text "$c/.github/workflows/ci.yml" $cliStep ''
    } "$cliRule.*the package job runs them 0 times"
    foreach ($leg in @('2026.1.0529.7', '2024.1.0508.5')) {
        Assert-Rejected "CLI scenarios on the $leg leg only" {
            param($c) Set-Text "$c/.github/workflows/ci.yml" "      - name: Run packaged CLI and MCP scenarios`n        shell: pwsh`n" `
                "      - name: Run packaged CLI and MCP scenarios`n        if: matrix.target.sa_version == '$leg'`n        shell: pwsh`n"
        } "$cliRule.*their step has the keys name, if, shell, run, not name, shell and run"
        Assert-Rejected "a package job without the $leg leg" {
            param($c) Remove-PackageLeg $c $leg
        } "$cliRule.*the package job has no $([regex]::Escape($leg)) leg"
    }
    Assert-Rejected 'CLI scenarios after the diagnostics upload' {
        param($c) $path = "$c/.github/workflows/ci.yml"
        Set-Text $path $cliStep ''
        Set-Text $path "`n  retained-client-compatibility:`n" ("`n" + $cliStep.TrimEnd("`n") + "`n`n  retained-client-compatibility:`n")
    } "$cliRule.*the client scenario diagnostics upload does not follow them"
    # A failure of the step must fail the job (#473 review).
    Assert-Rejected 'CLI scenarios that continue on error' {
        param($c) Set-Text "$c/.github/workflows/ci.yml" "      - name: Run packaged CLI and MCP scenarios`n" `
            "      - name: Run packaged CLI and MCP scenarios`n        continue-on-error: true`n"
    } "$cliRule.*their step has the keys name, continue-on-error, shell, run"
    Assert-Rejected 'a package job that continues on error' {
        param($c) Set-Text "$c/.github/workflows/ci.yml" "    name: SA `${{ matrix.target.sa_version }} package and protocol smoke`n    runs-on: windows-latest`n" `
            "    name: SA `${{ matrix.target.sa_version }} package and protocol smoke`n    runs-on: windows-latest`n    continue-on-error: true`n"
    } "$cliRule.*the package job continues on error"
    Assert-Rejected 'CLI scenarios whose failure is swallowed' {
        param($c) Set-Text "$c/.github/workflows/ci.yml" `
            "          -PackagePath artifacts/package-smoke/briosa-0.1.0-ci-sa-`${{ matrix.target.sa_version }}-win-x64.zip`n`n      - name: Upload client scenario diagnostics" `
            "          -PackagePath artifacts/package-smoke/briosa-0.1.0-ci-sa-`${{ matrix.target.sa_version }}-win-x64.zip`n          || exit 0`n`n      - name: Upload client scenario diagnostics"
    } "$cliRule.*their step does not run"
    Assert-Rejected 'CLI scenarios in another job' {
        param($c) Add-CiStep $c @('      - name: CLI scenarios', '        shell: pwsh',
            '        run: ./eng/Test-CliScenarios.ps1 -PackagePath x.zip')
    } "$cliRule.*job 'build-and-test' runs them"

    Write-Host ("Verify-CiWorkflow.ps1 read each dotnet test invocation on its own: it rejected one without hang " +
        "diagnostics in a CI step, a release step, a new CI step, a step whose other command had them, a step " +
        "whose other command was given them, a new workflow, each target's three test scripts, a second argument " +
        "array in a covered script and a new eng script, and accepted a command continued over lines. It rejected " +
        "a CI workflow that does not run the packaged CLI and MCP scenarios once, unconditionally, on a package job " +
        "with both the SA 2026.1.0529.7 and 2024.1.0508.5 legs, before the diagnostics upload.")
}
finally {
    Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
}
