[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z.-]+)?$')]
    [string]$Version,

    [ValidatePattern('^[0-9a-fA-F]{40}$')]
    [string]$SourceRevision,

    [string]$OutputDirectory = "artifacts",

    [string]$Configuration = "Release",

    [switch]$NoRestore,

    # Only for the conformance soak workflow (#450): a package whose runner repeats this
    # one scenario and never reports a run as compatibility evidence. Release and CI
    # packages never set it.
    [ValidatePattern('^[a-z0-9]+(?:-[a-z0-9]+)*$')]
    [string]$SoakScenario,

    # Returns what this build expects in the package: every file with its digest, and the
    # fake worker's notice index. Test-ClientConformancePackage.ps1 compares the archive of
    # another build with it.
    [switch]$PassNoticeExpectation,

    # The Buf executable the server package build uses for its bundled descriptor set.
    [string]$BufPath = "buf"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$targetRoot = Split-Path -Parent $PSScriptRoot
$monorepoRoot = [IO.Path]::GetFullPath((Join-Path $targetRoot "..\.."))
$noticesModule = Join-Path $monorepoRoot "eng\WindowsPackageNotices.psm1"
$targetVersion = "2024.1.0508.5"
$contractRoot = Join-Path $targetRoot "conformance\client\v1"
$workerProject = Join-Path $targetRoot "tests\Briosa.SmokeWorker\Briosa.SmokeWorker.csproj"
$windowsPackageScript = Join-Path $PSScriptRoot "New-WindowsPackage.ps1"
$zipScript = Join-Path $PSScriptRoot "New-DeterministicZip.ps1"
$temporaryBase = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$temporaryRoot = Join-Path $temporaryBase "briosa-client-conformance-$([Guid]::NewGuid().ToString('N'))"
$outputRoot = [IO.Path]::GetFullPath($OutputDirectory, $targetRoot)

function Invoke-DotNet {
    param([Parameter(Mandatory)][string[]]$Arguments)

    # To the host: this script's output is its notice expectation, when asked for one.
    & dotnet @Arguments | Out-Host
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet $($Arguments -join ' ') failed with exit code $LASTEXITCODE."
    }
}

function Invoke-PublishWithReceipt {
    param([string[]]$Arguments, [string]$Output, [string]$Prefix = '')

    # The same record as New-WindowsPackage.ps1 takes: where publish took each file from.
    Write-Host "Publishing $($Arguments[1]) and resolving shipped components."
    $result = & dotnet @Arguments '-getItem:ResolvedFileToPublish,ResolvedAppHostPack,IntermediateAssembly' '-getProperty:ProjectAssetsFile,AppHostSourcePath,AppHostIntermediatePath,TargetName,MSBuildProjectFullPath,ProjectDepsFilePath,ProjectRuntimeConfigFilePath,StaticWebAssetEndpointsPublishManifestPath,ApplicationIcon'
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet $($Arguments -join ' ') failed with exit code ${LASTEXITCODE}: $($result -join "`n")"
    }
    @{ Output = $Output; Prefix = $Prefix; Receipt = ($result -join "`n" | ConvertFrom-Json -AsHashtable) }
}

function Write-Utf8File {
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][string]$Content
    )

    [IO.File]::WriteAllText($Path, $Content, [Text.UTF8Encoding]::new($false))
}

function Copy-Tree {
    param(
        [Parameter(Mandatory)][string]$Source,
        [Parameter(Mandatory)][string]$Destination
    )

    foreach ($file in Get-ChildItem -LiteralPath $Source -File -Recurse |
        Where-Object Extension -NE ".pdb" |
        Sort-Object FullName) {
        $relativePath = [IO.Path]::GetRelativePath($Source, $file.FullName)
        $destinationPath = Join-Path $Destination $relativePath
        [IO.Directory]::CreateDirectory((Split-Path -Parent $destinationPath)) | Out-Null
        Copy-Item -LiteralPath $file.FullName -Destination $destinationPath
    }
}

if ([string]::IsNullOrWhiteSpace($SourceRevision)) {
    $SourceRevision = (& git -C $targetRoot rev-parse HEAD).Trim()
    if ($LASTEXITCODE -ne 0 -or $SourceRevision -notmatch '^[0-9a-fA-F]{40}$') {
        throw "Could not determine a complete source revision."
    }
}

$artifactBase = "briosa-client-conformance-$Version-sa-$targetVersion-win-x64"
$zipPath = Join-Path $outputRoot "$artifactBase.zip"
$zipChecksumPath = "$zipPath.sha256"
$externalProvenancePath = Join-Path $outputRoot "$artifactBase.provenance.json"

[IO.Directory]::CreateDirectory($temporaryRoot) | Out-Null
[IO.Directory]::CreateDirectory($outputRoot) | Out-Null
try {
    $serverArtifactRoot = Join-Path $temporaryRoot "server-artifact"
    $serverExtractRoot = Join-Path $temporaryRoot "server-extracted"
    $workerOutput = Join-Path $temporaryRoot "fake-worker"
    $packageRoot = Join-Path $temporaryRoot "package"
    $serverRoot = Join-Path $packageRoot "server"
    $packagedWorkerRoot = Join-Path $packageRoot "fake-worker"
    $runnerRoot = Join-Path $packageRoot "runner"
    $packagedContractRoot = Join-Path $packageRoot "contract"
    foreach ($directory in @(
        $serverArtifactRoot,
        $serverExtractRoot,
        $workerOutput,
        $serverRoot,
        $packagedWorkerRoot,
        $runnerRoot,
        $packagedContractRoot)) {
        [IO.Directory]::CreateDirectory($directory) | Out-Null
    }

    $serverPackageArguments = @{
        Version = $Version
        SourceRevision = $SourceRevision
        OutputDirectory = $serverArtifactRoot
        Configuration = $Configuration
        NoRestore = $NoRestore
        BufPath = $BufPath
    }
    & $windowsPackageScript @serverPackageArguments
    $serverZip = Join-Path $serverArtifactRoot "briosa-$Version-sa-$targetVersion-win-x64.zip"
    Expand-Archive -LiteralPath $serverZip -DestinationPath $serverExtractRoot
    $serverPackageDirectories = @(Get-ChildItem -LiteralPath $serverExtractRoot -Directory)
    if ($serverPackageDirectories.Count -ne 1) {
        throw "The server package must contain exactly one top-level directory."
    }
    Copy-Tree -Source $serverPackageDirectories[0].FullName -Destination $serverRoot

    if (-not $NoRestore) {
        Invoke-DotNet @("restore", $workerProject, "--locked-mode", "-r", "win-x64")
    }
    $workerPublishArguments = @(
        "publish", $workerProject,
        "-c", $Configuration,
        "-r", "win-x64",
        "--self-contained", "true",
        "--no-restore",
        "-o", $workerOutput,
        "-p:Version=$Version",
        "-p:FileVersion=$targetVersion",
        "-p:InformationalVersion=$Version",
        "-p:SourceRevisionId=$SourceRevision",
        "-p:IncludeSourceRevisionInInformationalVersion=false",
        "-p:ContinuousIntegrationBuild=true",
        "-p:DebugSymbols=false",
        "-p:DebugType=None",
        "-p:PublishSingleFile=false",
        "-p:PublishTrimmed=false")
    # The publish record says where each fake worker file came from; the notice index
    # below is built from it.
    $workerPublish = Invoke-PublishWithReceipt $workerPublishArguments $workerOutput "fake-worker/"
    Copy-Tree -Source $workerOutput -Destination $packagedWorkerRoot

    # The files this script writes from the repository's own sources, by package path.
    $firstPartyFiles = @(
        "README.md",
        "manifest.json",
        "files.sha256",
        "contract/scenarios.json",
        "contract/scenarios.schema.json",
        "runner/Invoke-BriosaClientConformance.ps1",
        "runner/digest-vocabulary.json")
    Copy-Item -LiteralPath (Join-Path $contractRoot "Invoke-BriosaClientConformance.ps1") `
        -Destination $runnerRoot
    # The server log digest's reviewed closed lists, read beside the runner.
    Copy-Item -LiteralPath (Join-Path $contractRoot "digest-vocabulary.json") `
        -Destination $runnerRoot
    # A soak package's runner reads the one scenario it repeats from here.
    if (-not [string]::IsNullOrEmpty($SoakScenario)) {
        Write-Utf8File -Path (Join-Path $runnerRoot "soak-scenario.json") `
            -Content ((([ordered]@{ schema_version = 1; scenario = $SoakScenario }) | ConvertTo-Json -Compress) + "`n")
        $firstPartyFiles += "runner/soak-scenario.json"
    }
    # A scenario may declare minimum_contract_major. It ships only when this
    # target's compatibility contract has reached that major, and the gate field
    # is removed from the packaged contract. Retained clients for the current
    # major therefore never receive a scenario their fixture cannot know.
    $contractMajor = [int](Get-Content -LiteralPath (Join-Path $targetRoot "compatibility.json") -Raw |
        ConvertFrom-Json).major
    $scenarioContract = Get-Content -LiteralPath (Join-Path $contractRoot "scenarios.json") -Raw |
        ConvertFrom-Json
    $scenarioContract.scenarios = @($scenarioContract.scenarios | Where-Object {
            $_.PSObject.Properties.Name -notcontains "minimum_contract_major" -or
            [int]$_.minimum_contract_major -le $contractMajor
        } | ForEach-Object {
            $_.PSObject.Properties.Remove("minimum_contract_major")
            $_
        })
    # Optional scenarios run only when a fixture asks for them; the same gate
    # applies to them.
    if ($scenarioContract.PSObject.Properties.Name -contains "optional_scenarios") {
        $scenarioContract.optional_scenarios = @($scenarioContract.optional_scenarios | Where-Object {
                $_.PSObject.Properties.Name -notcontains "minimum_contract_major" -or
                [int]$_.minimum_contract_major -le $contractMajor
            } | ForEach-Object {
                $_.PSObject.Properties.Remove("minimum_contract_major")
                $_
            })
    }
    Write-Utf8File (Join-Path $packagedContractRoot "scenarios.json") `
        (($scenarioContract | ConvertTo-Json -Depth 10) + "`n")
    Copy-Item -LiteralPath (Join-Path $contractRoot "scenarios.schema.json") `
        -Destination $packagedContractRoot
    Copy-Item -LiteralPath (Join-Path $targetRoot "conformance\client\README.md") `
        -Destination (Join-Path $packageRoot "README.md")

    # licenses/index.json: the owner, license and notices of every fake worker file. The
    # server package build above wrote the same for server/, which stays as built.
    Import-Module $noticesModule -Force
    $notice = Write-ConformanceWorkerNotices $packageRoot $targetRoot $workerPublish

    $manifest = [ordered]@{
        schemaVersion = 1
        artifactKind = "briosa_client_conformance"
        artifactName = $artifactBase
        briosaVersion = $Version
        sourceRevision = $SourceRevision.ToLowerInvariant()
        runtimeIdentifier = "win-x64"
        spatialAnalyzerTarget = $targetVersion
        scenarioContract = "briosa.first-party-client.v1"
        scenarioContractSchemaVersion = 1
        serverArtifact = "briosa-$Version-sa-$targetVersion-win-x64"
        spatialAnalyzerBundled = $false
        spatialAnalyzerLicenseRequired = $false
        proprietaryDataBundled = $false
    }
    $manifestPath = Join-Path $packageRoot "manifest.json"
    Write-Utf8File $manifestPath (($manifest | ConvertTo-Json -Depth 10) + "`n")

    $fileChecksumPath = Join-Path $packageRoot "files.sha256"
    $checksums = Get-ChildItem -LiteralPath $packageRoot -File -Recurse |
        Where-Object FullName -NE $fileChecksumPath |
        ForEach-Object {
            $relativePath = ([IO.Path]::GetRelativePath($packageRoot, $_.FullName)).Replace('\', '/')
            $hash = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
            "$hash  $relativePath"
        } |
        Sort-Object
    Write-Utf8File $fileChecksumPath (($checksums -join "`n") + "`n")

    foreach ($outputPath in @($zipPath, $zipChecksumPath, $externalProvenancePath)) {
        if (Test-Path -LiteralPath $outputPath) {
            Remove-Item -LiteralPath $outputPath -Force
        }
    }
    # Nothing ships that no owner accounts for: a fake worker file outside the index, a
    # server file outside that package's own list, or any other file this script did not write.
    $noticeExpectation = Get-ConformancePackageNoticeExpectation $packageRoot $notice $firstPartyFiles
    Assert-ConformancePackageNotices $packageRoot $noticeExpectation -Quiet
    & $zipScript -Source $packageRoot -Destination $zipPath -RootName $artifactBase
    $zipHash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash
    Write-Utf8File $zipChecksumPath "$zipHash  $([IO.Path]::GetFileName($zipPath))`n"
    Copy-Item -LiteralPath $manifestPath -Destination $externalProvenancePath

    Write-Host "Created $zipPath"
    Write-Host "Created $zipChecksumPath"
    Write-Host "Created $externalProvenancePath"
    if ($PassNoticeExpectation) { $noticeExpectation }
}
finally {
    $resolvedTemporaryRoot = [IO.Path]::GetFullPath($temporaryRoot)
    if ($resolvedTemporaryRoot.StartsWith($temporaryBase, [StringComparison]::OrdinalIgnoreCase) -and
        (Test-Path -LiteralPath $resolvedTemporaryRoot)) {
        Remove-Item -LiteralPath $resolvedTemporaryRoot -Recurse -Force
    }
}
