[CmdletBinding()]
param(
    [string]$Configuration = "Release",
    [string]$OutputDirectory = "artifacts/ci-metrics/observability",
    [switch]$NoBuild,
    [string]$ResultsDirectory
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"
$targetRoot = Split-Path -Parent $PSScriptRoot
$outputRoot = [IO.Path]::GetFullPath($OutputDirectory, $targetRoot)
[IO.Directory]::CreateDirectory($outputRoot) | Out-Null
$variable = "BRIOSA_OBSERVABILITY_EVIDENCE_DIRECTORY"
$previous = [Environment]::GetEnvironmentVariable($variable)
# A test host with no test starting or finishing for 3 minutes is reported as hung and
# ended, so a hang fails this step with its unfinished tests named in the log and in the
# results directory's sequence file, instead of running to the job limit. No dump is written.
$arguments = @("test", (Join-Path $targetRoot "tests/Briosa.Server.Tests/Briosa.Server.Tests.csproj"),
    "-c", $Configuration, "--no-restore", "--filter", "FullyQualifiedName~ObservabilityPerformanceTests",
    "--blame-hang-timeout", "3m", "--blame-hang-dump-type", "none")
if ($NoBuild) { $arguments += "--no-build" }
if ($ResultsDirectory) { $arguments += @("--results-directory", [IO.Path]::GetFullPath($ResultsDirectory, $targetRoot)) }
try {
    [Environment]::SetEnvironmentVariable($variable, $outputRoot)
    & dotnet @arguments
    if ($LASTEXITCODE -ne 0) { throw "The portable observability benchmark failed." }
    foreach ($mode in @("disabled", "normal", "slow", "failed")) {
        $result = Get-Content -LiteralPath (Join-Path $outputRoot "$mode.json") -Raw | ConvertFrom-Json
        if ($result.schema_version -ne 1 -or $result.mode -cne $mode -or $result.requests -ne 512) {
            throw "The observability benchmark produced incomplete evidence."
        }
    }
}
finally {
    # SetEnvironmentVariable would restore $null as a defined-but-empty variable.
    if ($null -eq $previous) {
        Remove-Item -LiteralPath "Env:$variable" -ErrorAction SilentlyContinue
    } else {
        [Environment]::SetEnvironmentVariable($variable, $previous)
    }
}
Write-Host "Portable logging-pipeline evidence complete. SpatialAnalyzer was not used."
