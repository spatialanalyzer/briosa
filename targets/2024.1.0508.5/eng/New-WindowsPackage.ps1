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

    [switch]$PassNoticeExpectation,

    [string]$BufPath = "buf"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repositoryRoot = Split-Path -Parent $PSScriptRoot
$monorepoRoot = [IO.Path]::GetFullPath((Join-Path $repositoryRoot "..\.."))
Import-Module (Join-Path $monorepoRoot 'eng/WindowsPackageNotices.psm1') -Force
# The package ships the protocol artifact's descriptor set, built by the same step.
Import-Module (Join-Path $PSScriptRoot 'ProtocolDescriptor.psm1') -Force
# Fails before any publish when Buf is missing; the package never ships without the descriptor.
$bufCommand = Resolve-BufCommand $BufPath
$serverProject = Join-Path $repositoryRoot "src\Briosa.Server\Briosa.Server.csproj"
$workerProject = Join-Path $repositoryRoot "src\Briosa.Worker\Briosa.Worker.csproj"
$desktopProject = Join-Path $repositoryRoot "src\Briosa.ControlCenter\Briosa.ControlCenter.csproj"
$desktopLauncherProject = Join-Path $repositoryRoot "src\Briosa.ControlCenter.Launcher\Briosa.ControlCenter.Launcher.csproj"
$cliProject = Join-Path $repositoryRoot "src\Briosa.Cli\Briosa.Cli.csproj"
# This target's package ships the Briosa CLI and MCP server, Briosa.Cli.exe, at its
# root (#447). Test-WindowsPackage.ps1 holds the same choice and checks it.
$includeCli = $true
$targetVersion = "2024.1.0508.5"
$interopRoot = Join-Path $repositoryRoot "interop\SpatialAnalyzer\2024.1.0508.5"
$interopProvenancePath = Join-Path $interopRoot "Briosa.SpatialAnalyzer.Interop.provenance.json"
$temporaryBase = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$temporaryRoot = Join-Path $temporaryBase "briosa-package-$([Guid]::NewGuid().ToString('N'))"
$outputRoot = [IO.Path]::GetFullPath($OutputDirectory, $repositoryRoot)

function Invoke-DotNet {
    param([Parameter(Mandatory)][string[]]$Arguments)

    & dotnet @Arguments | Out-Host
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet $($Arguments -join ' ') failed with exit code $LASTEXITCODE."
    }
}

function Assert-VisibleTree {
    param(
        [Parameter(Mandatory)][string]$Root,
        [Parameter(Mandatory)][string]$What
    )

    # The package ships no hidden or system file or folder. An enumeration without -Force
    # skips them, so the publish merge, files.sha256 and the ZIP could each see a different
    # set; refusing them keeps the three inventories the same.
    foreach ($item in Get-ChildItem -LiteralPath $Root -Recurse -Force) {
        if ($item.Attributes -band ([IO.FileAttributes]::Hidden -bor [IO.FileAttributes]::System)) {
            throw "$What contains the hidden or system item '$([IO.Path]::GetRelativePath($Root, $item.FullName))'."
        }
    }
}

function Copy-PublishTree {
    param(
        [Parameter(Mandatory)][string]$Source,
        [Parameter(Mandatory)][string]$Destination
    )

    Assert-VisibleTree $Source "The '$(Split-Path -Leaf $Source)' publish"
    foreach ($file in Get-ChildItem -LiteralPath $Source -File -Recurse -Force |
        Where-Object Extension -NE ".pdb" |
        Sort-Object FullName) {
        $relativePath = [IO.Path]::GetRelativePath($Source, $file.FullName)
        $targetPath = Join-Path $Destination $relativePath
        $targetDirectory = Split-Path -Parent $targetPath
        [IO.Directory]::CreateDirectory($targetDirectory) | Out-Null
        if (Test-Path -LiteralPath $targetPath) {
            $sourceHash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
            $targetHash = (Get-FileHash -LiteralPath $targetPath -Algorithm SHA256).Hash
            if ($sourceHash -ne $targetHash) {
                throw "Publish outputs disagree for shared file '$relativePath': the '$(Split-Path -Leaf $Source)' publish differs from the file already in the package."
            }

            continue
        }

        Copy-Item -LiteralPath $file.FullName -Destination $targetPath
    }
}

function Invoke-PublishWithReceipt {
    param([string[]]$Arguments, [string]$Output, [string]$Prefix = '')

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

    [IO.File]::WriteAllText(
        $Path,
        $Content,
        [Text.UTF8Encoding]::new($false))
}

function New-DeterministicZip {
    param(
        [Parameter(Mandatory)][string]$Source,
        [Parameter(Mandatory)][string]$Destination,
        [Parameter(Mandatory)][string]$RootName
    )

    Add-Type -AssemblyName System.IO.Compression
    $stream = [IO.File]::Create($Destination)
    try {
        $archive = [IO.Compression.ZipArchive]::new(
            $stream,
            [IO.Compression.ZipArchiveMode]::Create,
            $false)
        try {
            $fixedTimestamp = [DateTimeOffset]::new(
                1980,
                1,
                1,
                0,
                0,
                0,
                [TimeSpan]::Zero)
            foreach ($file in Get-ChildItem -LiteralPath $Source -File -Recurse -Force |
                Sort-Object { [IO.Path]::GetRelativePath($Source, $_.FullName) }) {
                $relativePath = ([IO.Path]::GetRelativePath($Source, $file.FullName)).Replace('\', '/')
                $entry = $archive.CreateEntry(
                    "$RootName/$relativePath",
                    [IO.Compression.CompressionLevel]::Optimal)
                $entry.LastWriteTime = $fixedTimestamp
                $input = [IO.File]::OpenRead($file.FullName)
                try {
                    $output = $entry.Open()
                    try {
                        $input.CopyTo($output)
                    }
                    finally {
                        $output.Dispose()
                    }
                }
                finally {
                    $input.Dispose()
                }
            }
        }
        finally {
            $archive.Dispose()
        }
    }
    finally {
        $stream.Dispose()
    }
}

if ([string]::IsNullOrWhiteSpace($SourceRevision)) {
    $SourceRevision = (& git -C $repositoryRoot rev-parse HEAD).Trim()
    if ($LASTEXITCODE -ne 0 -or $SourceRevision -notmatch '^[0-9a-fA-F]{40}$') {
        throw "Could not determine a complete source revision."
    }
}

$interopProvenance = Get-Content -LiteralPath $interopProvenancePath -Raw | ConvertFrom-Json
$artifactBase = "briosa-$Version-sa-$targetVersion-win-x64"
$zipPath = Join-Path $outputRoot "$artifactBase.zip"
$zipChecksumPath = "$zipPath.sha256"
$externalProvenancePath = Join-Path $outputRoot "$artifactBase.provenance.json"

[IO.Directory]::CreateDirectory($temporaryRoot) | Out-Null
[IO.Directory]::CreateDirectory($outputRoot) | Out-Null
try {
    $serverOutput = Join-Path $temporaryRoot "server"
    $workerOutput = Join-Path $temporaryRoot "worker"
    $desktopOutput = Join-Path $temporaryRoot "desktop"
    $desktopLauncherOutput = Join-Path $temporaryRoot "desktop-launcher"
    $cliOutput = Join-Path $temporaryRoot "cli"
    $packageRoot = Join-Path $temporaryRoot "package"
    [IO.Directory]::CreateDirectory($serverOutput) | Out-Null
    [IO.Directory]::CreateDirectory($workerOutput) | Out-Null
    [IO.Directory]::CreateDirectory($packageRoot) | Out-Null

    if (-not $NoRestore) {
        Invoke-DotNet @(
            "restore", $serverProject, "--locked-mode", "-r", "win-x64")
        Invoke-DotNet @(
            "restore", $workerProject, "--locked-mode", "-r", "win-x64")
        Invoke-DotNet @(
            "restore", $desktopProject, "--locked-mode", "-r", "win-x64")
        Invoke-DotNet @(
            "restore", $desktopLauncherProject, "--locked-mode", "-r", "win-x64")
        if ($includeCli) {
            Invoke-DotNet @(
                "restore", $cliProject, "--locked-mode", "-r", "win-x64")
        }
    }

    $publishProperties = @(
        "-p:Version=$Version",
        "-p:InformationalVersion=$Version",
        "-p:SourceRevisionId=$SourceRevision",
        "-p:IncludeSourceRevisionInInformationalVersion=false",
        "-p:ContinuousIntegrationBuild=true",
        "-p:DebugSymbols=false",
        "-p:DebugType=None",
        "-p:PublishSingleFile=false",
        "-p:PublishTrimmed=false"
    )
    $serverPublishArguments = @(
        "publish", $serverProject,
        "-c", $Configuration,
        "-r", "win-x64",
        "--self-contained", "true",
        "--no-restore",
        "-o", $serverOutput
    ) + $publishProperties
    $workerPublishArguments = @(
        "publish", $workerProject,
        "-c", $Configuration,
        "-r", "win-x64",
        "--self-contained", "true",
        "--no-restore",
        "-o", $workerOutput
    ) + $publishProperties
    $publishes = @(
        Invoke-PublishWithReceipt $serverPublishArguments $serverOutput
        Invoke-PublishWithReceipt $workerPublishArguments $workerOutput
        Invoke-PublishWithReceipt (@("publish", $desktopProject, "-c", $Configuration, "-r", "win-x64",
            "--self-contained", "true", "--no-restore", "-o", $desktopOutput) + $publishProperties) $desktopOutput 'desktop/'
        Invoke-PublishWithReceipt (@("publish", $desktopLauncherProject, "-c", $Configuration, "-r", "win-x64",
            "--self-contained", "true", "--no-restore", "-o", $desktopLauncherOutput) + $publishProperties) $desktopLauncherOutput
    )
    if ($includeCli) {
        $publishes += Invoke-PublishWithReceipt (@("publish", $cliProject, "-c", $Configuration, "-r", "win-x64",
            "--self-contained", "true", "--no-restore", "-o", $cliOutput) + $publishProperties) $cliOutput
    }

    Copy-PublishTree $serverOutput $packageRoot
    Copy-PublishTree $workerOutput $packageRoot
    Copy-PublishTree $desktopLauncherOutput $packageRoot
    Copy-PublishTree $desktopOutput (Join-Path $packageRoot "desktop")
    if ($includeCli) {
        # The CLI shares the server's runtime files at the package root. A file that
        # both publish but that differs fails the build here, naming the file; the
        # fallback is an isolated folder, a maintainer decision (#445).
        Copy-PublishTree $cliOutput $packageRoot
    }
    Copy-Item -LiteralPath (Join-Path $repositoryRoot "docs\operations\control-center.md") `
        -Destination (Join-Path $packageRoot "CONTROL-CENTER.md")
    $brandMetadata = Join-Path $packageRoot "metadata\desktop-brand"
    [IO.Directory]::CreateDirectory($brandMetadata) | Out-Null
    Copy-Item -LiteralPath (Join-Path $repositoryRoot "src\Briosa.ControlCenter\Assets\Brand\provenance.json") `
        -Destination (Join-Path $brandMetadata "provenance.json")
    Copy-Item -LiteralPath (Join-Path $repositoryRoot "src\Briosa.ControlCenter\Assets\AppIcon\derivation.json") `
        -Destination (Join-Path $brandMetadata "icon-derivation.json")
    $projectLicense = Get-Content -LiteralPath (Join-Path $monorepoRoot "LICENSE") -Raw
    Write-Utf8File -Path (Join-Path $packageRoot "LICENSE.txt") -Content $projectLicense.Replace("`r`n", "`n")
    $notice = Write-WindowsPackageNotices $packageRoot $repositoryRoot $publishes
    Copy-Item -LiteralPath (Join-Path $repositoryRoot "docs\operations\windows-package.md") `
        -Destination (Join-Path $packageRoot "README.md")
    Copy-Item -LiteralPath (Join-Path $repositoryRoot "docs\operations\health-and-discovery.md") `
        -Destination (Join-Path $packageRoot "HEALTH-AND-DISCOVERY.md")
    # Byte-identical to descriptor/briosa.protoset in the protocol artifact built
    # from the same source revision. files.sha256 below lists it.
    New-ProtocolDescriptorSet `
        -TargetRoot $repositoryRoot `
        -SourceRoot (Join-Path $temporaryRoot "protocol-source") `
        -OutputPath (Join-Path $packageRoot "descriptor\briosa.protoset") `
        -BufCommand $bufCommand

    $metadataRoot = Join-Path $packageRoot "metadata"
    [IO.Directory]::CreateDirectory($metadataRoot) | Out-Null
    Copy-Item -LiteralPath $interopProvenancePath `
        -Destination (Join-Path $metadataRoot "interop-provenance.json")

    $manifest = [ordered]@{
        schemaVersion = 3
        compatibility = (Get-Content -LiteralPath (Join-Path $repositoryRoot "compatibility.json") -Raw | ConvertFrom-Json | Select-Object major, revision)
        artifactName = $artifactBase
        briosaVersion = $Version
        sourceRevision = $SourceRevision.ToLowerInvariant()
        runtimeIdentifier = "win-x64"
        selfContained = $true
        trimmed = $false
        spatialAnalyzerTarget = $targetVersion
        protocolPackage = "briosa"
        interopFingerprint = "sha256:$($interopProvenance.artifact.canonicalApiSha256)"
        spatialAnalyzerBundled = $false
        spatialAnalyzerLicenseRequired = $true
    }
    $manifestPath = Join-Path $packageRoot "manifest.json"
    Write-Utf8File $manifestPath (($manifest | ConvertTo-Json -Depth 10) + "`n")

    Assert-VisibleTree $packageRoot "The package"
    $fileChecksumPath = Join-Path $packageRoot "files.sha256"
    $fileChecksums = Get-ChildItem -LiteralPath $packageRoot -File -Recurse -Force |
        Where-Object FullName -NE $fileChecksumPath |
        ForEach-Object {
            $relativePath = ([IO.Path]::GetRelativePath($packageRoot, $_.FullName)).Replace('\', '/')
            $hash = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
            "$hash  $relativePath"
        } |
        Sort-Object
    Write-Utf8File $fileChecksumPath (($fileChecksums -join "`n") + "`n")

    foreach ($outputPath in @($zipPath, $zipChecksumPath, $externalProvenancePath)) {
        if (Test-Path -LiteralPath $outputPath) {
            Remove-Item -LiteralPath $outputPath -Force
        }
    }

    $noticeExpectation = Get-WindowsPackageNoticeExpectation $packageRoot $notice
    Assert-WindowsPackageNotices $packageRoot $noticeExpectation -Quiet
    New-DeterministicZip $packageRoot $zipPath $artifactBase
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
