[CmdletBinding()]
param(
    [ValidatePattern('^[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z.-]+)?$')]
    [string]$Version = "0.1.0-ci",

    [string]$OutputDirectory = "artifacts\package-smoke",

    [string]$BufPath = "buf"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repositoryRoot = Split-Path -Parent $PSScriptRoot
Import-Module (Join-Path $repositoryRoot '../../eng/WindowsPackageNotices.psm1') -Force
$packageScript = Join-Path $PSScriptRoot "New-WindowsPackage.ps1"
$protocolScript = Join-Path $PSScriptRoot "New-ProtocolArtifact.ps1"
$descriptorEntry = "descriptor/briosa.protoset"
$workerTestHostProject = Join-Path $repositoryRoot "tests\Briosa.Worker.TestHost\Briosa.Worker.TestHost.csproj"
$temporaryBase = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$temporaryRoot = Join-Path $temporaryBase "briosa-package-test-$([Guid]::NewGuid().ToString('N'))"
$firstOutput = [IO.Path]::GetFullPath($OutputDirectory, $repositoryRoot)
$secondOutput = Join-Path $temporaryRoot "second"
$protocolOutput = Join-Path $temporaryRoot "protocol"
$extractRoot = Join-Path $temporaryRoot "extracted"
$workerTestHostOutput = Join-Path $temporaryRoot "worker-test-host"
$serverProcess = $null
# The same choice as New-WindowsPackage.ps1: this target's package ships the Briosa
# CLI and MCP server at its root (#445).
$includeCli = $true
# Every file the CLI adds to the server's. The rest of its publish is the server's own.
$cliFiles = @(
    "Briosa.Cli.exe",
    "Briosa.Cli.dll",
    "Briosa.Cli.deps.json",
    "Briosa.Cli.runtimeconfig.json",
    "ModelContextProtocol.Core.dll",
    "Microsoft.Extensions.AI.Abstractions.dll")
# The assemblies among them that the server's deps.json does not list.
$cliOnlyAssemblies = @("Briosa.Cli.dll", "ModelContextProtocol.Core.dll", "Microsoft.Extensions.AI.Abstractions.dll")
# Exactly the files Briosa signs in this package (eng/ReleasePackageSigning.psm1). Third-
# party files keep their publishers' signatures, if any.
$expectedSignedFiles = @(
    "Briosa.ControlCenter.dll",
    "Briosa.ControlCenter.exe",
    "Briosa.Desktop.dll",
    "Briosa.Protocol.dll",
    "Briosa.Server.dll",
    "Briosa.Server.exe",
    "Briosa.SpatialAnalyzer.Interop.dll",
    "Briosa.Worker.Control.dll",
    "Briosa.Worker.dll",
    "Briosa.Worker.exe",
    "desktop/Briosa.ControlCenter.App.dll",
    "desktop/Briosa.ControlCenter.App.exe",
    "desktop/Briosa.Desktop.dll",
    "desktop/Briosa.Protocol.dll") + $(if ($includeCli) { @("Briosa.Cli.dll", "Briosa.Cli.exe") } else { @() })

function Assert-Condition {
    param(
        [Parameter(Mandatory)][bool]$Condition,
        [Parameter(Mandatory)][string]$Message
    )

    if (-not $Condition) {
        throw $Message
    }
}

function Remove-TemporaryTree {
    param([Parameter(Mandatory)][string]$Path)

    for ($attempt = 1; $attempt -le 60; $attempt++) {
        try {
            Remove-Item -LiteralPath $Path -Recurse -Force -ErrorAction Stop
            return
        }
        catch {
            if ($attempt -eq 60) {
                throw
            }
            Start-Sleep -Milliseconds 250
        }
    }
}

function Invoke-DotNet {
    param([Parameter(Mandatory)][string[]]$Arguments)

    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet $($Arguments -join ' ') failed with exit code $LASTEXITCODE."
    }
}

function Invoke-PackagedCli {
    param(
        [Parameter(Mandatory)][string]$Executable,
        [Parameter(Mandatory)][string[]]$Arguments,
        [Parameter(Mandatory)][string]$WorkingDirectory
    )

    # No server runs: the command must finish on its own within the bound.
    $startInfo = [Diagnostics.ProcessStartInfo]::new($Executable)
    foreach ($argument in $Arguments) { $startInfo.ArgumentList.Add($argument) }
    $startInfo.WorkingDirectory = $WorkingDirectory
    $startInfo.UseShellExecute = $false
    $startInfo.RedirectStandardInput = $true
    $startInfo.RedirectStandardOutput = $true
    $startInfo.RedirectStandardError = $true
    $startInfo.StandardOutputEncoding = [Text.UTF8Encoding]::new($false)
    $startInfo.StandardErrorEncoding = [Text.UTF8Encoding]::new($false)
    # The package's own runtime starts it, whatever .NET this machine has.
    foreach ($variable in @("DOTNET_ROOT", "DOTNET_ROOT_X64", "DOTNET_ROOT(x86)")) {
        [void]$startInfo.Environment.Remove($variable)
    }
    $process = [Diagnostics.Process]::Start($startInfo)
    try {
        $process.StandardInput.Close()
        $output = $process.StandardOutput.ReadToEndAsync()
        $errors = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit(30000)) {
            $process.Kill($true)
            throw "The packaged CLI did not finish '$($Arguments -join ' ')' within 30 seconds."
        }
        $process.WaitForExit()
        [pscustomobject]@{
            ExitCode = $process.ExitCode
            Output = $output.GetAwaiter().GetResult()
            Error = $errors.GetAwaiter().GetResult()
        }
    }
    finally {
        $process.Dispose()
    }
}

function Get-DepsAssets {
    param([Parameter(Mandatory)][string]$Path)

    # The runtime and native assets of a self-contained deps.json, by file name.
    $deps = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json -AsHashtable
    $libraries = $deps.targets[$deps.runtimeTarget.name]
    $assets = @{}
    foreach ($library in $libraries.Keys) {
        foreach ($kind in @("runtime", "native")) {
            if (-not $libraries[$library].ContainsKey($kind)) { continue }
            foreach ($asset in $libraries[$library][$kind].Keys) {
                $assets[[IO.Path]::GetFileName($asset)] = [pscustomobject]@{
                    Library = $library
                    AssemblyVersion = $libraries[$library][$kind][$asset]["assemblyVersion"]
                    FileVersion = $libraries[$library][$kind][$asset]["fileVersion"]
                }
            }
        }
    }
    $assets
}

function Get-ZipEntrySha256 {
    param(
        [Parameter(Mandatory)][string]$ZipPath,
        [Parameter(Mandatory)][string]$EntryName
    )

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead($ZipPath)
    try {
        $entries = @($archive.Entries | Where-Object { $_.FullName -ceq $EntryName })
        Assert-Condition -Condition ($entries.Count -eq 1) -Message "'$([IO.Path]::GetFileName($ZipPath))' must contain exactly one '$EntryName'."
        $stream = $entries[0].Open()
        try {
            return [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)).ToLowerInvariant()
        }
        finally {
            $stream.Dispose()
        }
    }
    finally {
        $archive.Dispose()
    }
}

function Test-PublishMergeGuard {
    # The package script's own merge and visibility rules (#445): a shared file whose bytes
    # differ stops the build, named, whether or not it is hidden, and no hidden or system
    # file or folder from any publish reaches the package. Run on the script's functions,
    # read from it, before anything is built.
    $ast = [Management.Automation.Language.Parser]::ParseFile($packageScript, [ref]$null, [ref]$null)
    foreach ($name in @("Assert-VisibleTree", "Copy-PublishTree")) {
        $definition = $ast.Find({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -ceq $name }, $true)
        Assert-Condition -Condition ($null -ne $definition) -Message "New-WindowsPackage.ps1 no longer defines $name."
        . ([scriptblock]::Create($definition.Extent.Text))
    }
    $root = Join-Path $temporaryRoot "merge-guard"
    function New-Publish([string]$Name, [hashtable]$Files) {
        $directory = [IO.Directory]::CreateDirectory((Join-Path $root $Name)).FullName
        foreach ($entry in $Files.GetEnumerator()) {
            [IO.File]::WriteAllBytes((Join-Path $directory $entry.Key), [byte[]]$entry.Value)
        }
        $directory
    }
    function Reset-MergeFixture {
        if (Test-Path -LiteralPath $root) {
            Get-ChildItem -LiteralPath $root -Recurse -Force | ForEach-Object {
                $_.Attributes = $_.Attributes -band -bnot ([IO.FileAttributes]::Hidden -bor [IO.FileAttributes]::System)
            }
            Remove-Item -LiteralPath $root -Recurse -Force
        }
    }
    function Assert-MergeRejected([string]$Case, [scriptblock]$Prepare, [string]$Pattern) {
        Reset-MergeFixture
        $server = New-Publish "server" @{ "Shared.dll" = @(1, 2); "Server.dll" = @(3) }
        $cli = New-Publish "cli" @{ "Shared.dll" = @(1, 2); "Cli.dll" = @(4) }
        $package = [IO.Directory]::CreateDirectory((Join-Path $root "package")).FullName
        Copy-PublishTree $server $package
        & $Prepare $cli $server
        $failure = $null
        try { Copy-PublishTree $cli $package } catch { $failure = $_.Exception.Message }
        Assert-Condition -Condition ($null -ne $failure -and $failure -like $Pattern) -Message "The publish merge accepted $Case."
    }

    Reset-MergeFixture
    $server = New-Publish "server" @{ "Shared.dll" = @(1, 2); "Server.dll" = @(3) }
    $cli = New-Publish "cli" @{ "sHARED.dll" = @(1, 2); "Cli.dll" = @(4) }
    $package = [IO.Directory]::CreateDirectory((Join-Path $root "package")).FullName
    Copy-PublishTree $server $package
    Copy-PublishTree $cli $package
    Assert-Condition -Condition (@(Get-ChildItem -LiteralPath $package -File -Force).Count -eq 3) -Message "The publish merge lost a file."
    Assert-MergeRejected "a shared file with other bytes" {
        param($c, $s) [IO.File]::WriteAllBytes((Join-Path $c "Shared.dll"), [byte[]]@(1, 3))
    } "*shared file 'Shared.dll'*'cli' publish*"
    Assert-MergeRejected "a hidden shared file with other bytes, the same length and time" {
        param($c, $s)
        $path = Join-Path $c "Shared.dll"
        [IO.File]::WriteAllBytes($path, [byte[]]@(1, 3))
        [IO.File]::SetLastWriteTimeUtc($path, [IO.File]::GetLastWriteTimeUtc((Join-Path $s "Shared.dll")))
        [IO.File]::SetAttributes($path, [IO.FileAttributes]::Hidden)
    } "*'cli' publish contains the hidden or system item 'Shared.dll'*"
    Assert-MergeRejected "a hidden file of its own" {
        param($c, $s)
        [IO.File]::WriteAllBytes((Join-Path $c "Extra.dll"), [byte[]]@(5))
        [IO.File]::SetAttributes((Join-Path $c "Extra.dll"), [IO.FileAttributes]::Hidden)
    } "*hidden or system item 'Extra.dll'*"
    Assert-MergeRejected "a system file" {
        param($c, $s) [IO.File]::SetAttributes((Join-Path $c "Cli.dll"), [IO.FileAttributes]::System)
    } "*hidden or system item 'Cli.dll'*"
    Assert-MergeRejected "a hidden folder" {
        param($c, $s)
        $folder = [IO.Directory]::CreateDirectory((Join-Path $c "sub"))
        [IO.File]::WriteAllBytes((Join-Path $folder.FullName "Nested.dll"), [byte[]]@(6))
        $folder.Attributes = $folder.Attributes -bor [IO.FileAttributes]::Hidden
    } "*hidden or system item 'sub'*"
    Reset-MergeFixture
    Write-Host "The publish merge refused a differing shared file, hidden or not, and hidden or system publish files and folders."
}

$safeRepositoryRoot = $repositoryRoot.Replace('\', '/')
$sourceRevision = (& git -c "safe.directory=$safeRepositoryRoot" -C $repositoryRoot rev-parse HEAD).Trim()
if ($LASTEXITCODE -ne 0 -or $sourceRevision -notmatch '^[0-9a-fA-F]{40}$') {
    throw "Could not determine a complete source revision."
}

$artifactBase = "briosa-$Version-sa-2026.1.0529.7-win-x64"
$zipName = "$artifactBase.zip"
$firstZip = Join-Path $firstOutput $zipName
$secondZip = Join-Path $secondOutput $zipName

[IO.Directory]::CreateDirectory($temporaryRoot) | Out-Null
try {
    Test-PublishMergeGuard
    Invoke-DotNet @("restore", $workerTestHostProject, "--locked-mode")
    Invoke-DotNet @(
        "build", $workerTestHostProject,
        "-c", "Release",
        "--no-restore",
        "-o", $workerTestHostOutput)

    $firstBuild = @{
        Version = $Version
        SourceRevision = $sourceRevision
        OutputDirectory = $firstOutput
        BufPath = $BufPath
    }
    & $packageScript @firstBuild
    $secondBuild = @{
        Version = $Version
        SourceRevision = $sourceRevision
        OutputDirectory = $secondOutput
        NoRestore = $true
        PassNoticeExpectation = $true
        BufPath = $BufPath
    }
    $noticeExpectation = & $packageScript @secondBuild

    $firstHash = (Get-FileHash -LiteralPath $firstZip -Algorithm SHA256).Hash
    $secondHash = (Get-FileHash -LiteralPath $secondZip -Algorithm SHA256).Hash
    Assert-Condition -Condition ($firstHash -eq $secondHash) -Message "Two clean package builds produced different SHA-256 hashes."
    $externalChecksumPath = "$firstZip.sha256"
    $externalChecksum = Get-Content -LiteralPath $externalChecksumPath -Raw
    Assert-Condition -Condition ($externalChecksum.Trim() -eq "$firstHash  $zipName") -Message "The external ZIP checksum does not match the package."

    # The bundled descriptor set: the same bytes in both package builds and in the
    # protocol artifact built from the same source revision.
    $firstDescriptorHash = Get-ZipEntrySha256 -ZipPath $firstZip -EntryName "$artifactBase/$descriptorEntry"
    $secondDescriptorHash = Get-ZipEntrySha256 -ZipPath $secondZip -EntryName "$artifactBase/$descriptorEntry"
    Assert-Condition -Condition ($firstDescriptorHash -ceq $secondDescriptorHash) -Message "Two clean package builds produced different protocol descriptor sets."
    & $protocolScript -Version $Version -SourceRevision $sourceRevision -OutputDirectory $protocolOutput -BufPath $BufPath
    $protocolBase = "briosa-protocol-$Version-sa-2026.1.0529.7"
    $protocolDescriptorHash = Get-ZipEntrySha256 -ZipPath (Join-Path $protocolOutput "$protocolBase.zip") -EntryName "$protocolBase/$descriptorEntry"
    $protocolManifest = Get-Content -LiteralPath (Join-Path $protocolOutput "$protocolBase.provenance.json") -Raw | ConvertFrom-Json
    Assert-Condition -Condition ($protocolManifest.descriptor_set_sha256 -ceq $protocolDescriptorHash) -Message "The protocol artifact manifest does not fingerprint its own descriptor set."
    Assert-Condition -Condition ($firstDescriptorHash -ceq $protocolDescriptorHash) -Message "The packaged descriptor set differs from the protocol artifact built from the same source revision."
    Write-Host "Packaged $descriptorEntry SHA-256 $firstDescriptorHash matches the protocol artifact."

    Expand-Archive -LiteralPath $firstZip -DestinationPath $extractRoot
    $packageRoot = Join-Path $extractRoot $artifactBase
    Assert-Condition -Condition (Test-Path -LiteralPath $packageRoot -PathType Container) -Message "The archive does not contain the expected package root."
    $packagedDescriptor = Join-Path $packageRoot $descriptorEntry
    Assert-Condition -Condition (Test-Path -LiteralPath $packagedDescriptor -PathType Leaf) -Message "The package is missing '$descriptorEntry'."
    $descriptorChecksums = @(Get-Content -LiteralPath (Join-Path $packageRoot "files.sha256") |
        Where-Object { $_.EndsWith("  $descriptorEntry", [StringComparison]::Ordinal) })
    Assert-Condition -Condition ($descriptorChecksums.Count -eq 1 -and $descriptorChecksums[0] -ieq "$firstDescriptorHash  $descriptorEntry") -Message "files.sha256 must list '$descriptorEntry' once with its SHA-256."
    Assert-WindowsPackageNotices $packageRoot $noticeExpectation
    & (Join-Path $repositoryRoot '../../eng/Test-WindowsPackageNoticeGates.ps1') -PackageRoot $packageRoot -TargetDirectory $repositoryRoot -Expected $noticeExpectation -ExpectCli:$includeCli

    $manifest = Get-Content -LiteralPath (Join-Path $packageRoot "manifest.json") -Raw | ConvertFrom-Json
    Assert-Condition -Condition ($manifest.briosaVersion -eq $Version) -Message "The manifest Briosa version is incorrect."
    Assert-Condition -Condition ($manifest.sourceRevision -eq $sourceRevision.ToLowerInvariant()) -Message "The manifest source revision is incorrect."
    Assert-Condition -Condition ($manifest.runtimeIdentifier -eq "win-x64") -Message "The manifest runtime identifier is incorrect."
    Assert-Condition -Condition ($manifest.selfContained -and -not $manifest.trimmed) -Message "The package must be self-contained and untrimmed."
    Assert-Condition -Condition ($manifest.schemaVersion -eq 3) -Message "The package manifest schema version is incorrect."
    $contract = Get-Content (Join-Path $repositoryRoot "compatibility.json") -Raw | ConvertFrom-Json
    Assert-Condition -Condition ($manifest.compatibility.major -eq $contract.major -and $manifest.compatibility.revision -eq $contract.revision) -Message "The package compatibility declaration is incorrect."
    Assert-Condition -Condition ($manifest.protocolPackage -eq "briosa") -Message "The package protocol identity is incorrect."
    Assert-Condition -Condition ($null -eq $manifest.PSObject.Properties["coreProtocolPackage"] -and $null -eq $manifest.PSObject.Properties["targetProtocolPackage"]) -Message "A retired versioned protocol identity leaked into the package."
    Assert-Condition -Condition ($null -eq $manifest.PSObject.Properties["catalogRevision"]) -Message "The retired catalog revision leaked into the package."
    Assert-Condition -Condition ($null -eq $manifest.PSObject.Properties["implementedOperations"]) -Message "Implemented operations belong to runtime discovery, not duplicated package metadata."
    Assert-Condition -Condition ($manifest.spatialAnalyzerTarget -eq "2026.1.0529.7") -Message "The package declares the wrong SpatialAnalyzer target."
    Assert-Condition -Condition ($null -eq $manifest.PSObject.Properties["supportedSpatialAnalyzerReleases"]) -Message "A multi-target release list leaked into the exact-target package."
    Assert-Condition -Condition (-not $manifest.spatialAnalyzerBundled) -Message "The package must not claim to bundle SpatialAnalyzer."

    $configuration = Get-Content -LiteralPath (Join-Path $packageRoot "appsettings.json") -Raw | ConvertFrom-Json
    $sourceConfiguration = Get-Content -LiteralPath (Join-Path $repositoryRoot "src\Briosa.Server\appsettings.json") -Raw | ConvertFrom-Json
    Assert-Condition -Condition ($configuration.Briosa.Endpoint.Address -eq "127.0.0.1") -Message "The packaged loopback address is incorrect."
    Assert-Condition -Condition ($configuration.Briosa.Endpoint.Port -eq 50051) -Message "The packaged endpoint port is incorrect."
    Assert-Condition -Condition ($configuration.Briosa.SpatialAnalyzer.Host -eq "localhost") -Message "The packaged SpatialAnalyzer target must default to localhost."
    # Worker timing defaults have one authoritative source, WorkerProcessOptions;
    # the packaged configuration must not repeat or override them.
    foreach ($timingKey in @("ExecutionWatchdogTimeout", "LongRunningExecutionWatchdogTimeout", "InteractiveExecutionWatchdogTimeout", "ReadinessProbeTimeout", "StartupTimeout")) {
        Assert-Condition -Condition ($null -eq $configuration.Briosa.Worker.PSObject.Properties[$timingKey]) -Message "The packaged configuration must not set Briosa:Worker:$timingKey; its default is defined by the server."
    }
    $packagedOperations = $configuration.Briosa.Security.Operations
    $sourceOperations = $sourceConfiguration.Briosa.Security.Operations
    Assert-Condition -Condition ($packagedOperations.Profile -ceq "standard") -Message "The packaged admission profile must be standard."
    Assert-Condition -Condition (($packagedOperations | ConvertTo-Json -Depth 10 -Compress) -ceq ($sourceOperations | ConvertTo-Json -Depth 10 -Compress)) -Message "The packaged operation policy differs from the reviewed source configuration."
    Assert-Condition -Condition (-not ($packagedOperations.PSObject.Properties.Name | Where-Object { $_ -in @("Allow", "Deny") })) -Message "The packaged configuration must not contain the retired Allow or Deny keys."

    foreach ($requiredFile in @(
        "Briosa.Server.exe",
        "Briosa.ControlCenter.exe",
        "Briosa.ControlCenter.dll",
        "Briosa.ControlCenter.runtimeconfig.json",
        "Briosa.Desktop.dll",
        "desktop/Briosa.ControlCenter.App.exe",
        "desktop/PresentationFramework.dll",
        "CONTROL-CENTER.md",
        "Briosa.Worker.exe",
        "Briosa.Worker.dll",
        "Briosa.Worker.deps.json",
        "Briosa.Worker.runtimeconfig.json",
        "Briosa.Worker.Control.dll",
        "Briosa.SpatialAnalyzer.Interop.dll")) {
        Assert-Condition `
            -Condition (Test-Path -LiteralPath (Join-Path $packageRoot $requiredFile) -PathType Leaf) `
            -Message "The package is missing required runtime file '$requiredFile'."
    }
    Import-Module (Join-Path $repositoryRoot '../../eng/ReleasePackageSigning.psm1') -Force
    $selectedForSigning = @(Get-ReleaseSigningFiles $packageRoot | ForEach-Object {
            [IO.Path]::GetRelativePath($packageRoot, $_.FullName).Replace('\', '/') } | Sort-Object -CaseSensitive)
    $expectedSigning = @($expectedSignedFiles | Sort-Object -CaseSensitive)
    Assert-Condition `
        -Condition (($selectedForSigning -join ',') -ceq ($expectedSigning -join ',')) `
        -Message "The files selected for signing differ from this target's $($expectedSigning.Count): $($selectedForSigning -join ', ')."
    Write-Host "The signing selection is this target's $($selectedForSigning.Count) first-party files."

    $presentCliFiles = @($cliFiles | Where-Object { Test-Path -LiteralPath (Join-Path $packageRoot $_) })
    if ($includeCli) {
        Assert-Condition `
            -Condition ($presentCliFiles.Count -eq $cliFiles.Count) `
            -Message "The package is missing CLI files: $(@($cliFiles | Where-Object { $_ -notin $presentCliFiles }) -join ', ')."
        # The CLI shares the server's runtime files. New-WindowsPackage.ps1 already
        # refused any file the two publish with different bytes; here every assembly the
        # CLI loads, other than its own three, must be one the server lists, at the same
        # versions, and both must run on the same bundled runtime.
        $cliAssets = Get-DepsAssets (Join-Path $packageRoot "Briosa.Cli.deps.json")
        $serverAssets = Get-DepsAssets (Join-Path $packageRoot "Briosa.Server.deps.json")
        foreach ($name in @($cliAssets.Keys | Sort-Object)) {
            if ($name -cin $cliOnlyAssemblies) { continue }
            $server = $serverAssets[$name]
            Assert-Condition `
                -Condition ($null -ne $server -and $server.AssemblyVersion -ceq $cliAssets[$name].AssemblyVersion -and
                    $server.FileVersion -ceq $cliAssets[$name].FileVersion) `
                -Message "The CLI loads '$name', which the server does not ship at the same version. Review the dependency and its license, or the isolated layout (#445)."
        }
        foreach ($name in $cliOnlyAssemblies) {
            Assert-Condition -Condition $cliAssets.ContainsKey($name) -Message "The CLI's deps.json does not list '$name'."
        }
        $cliFrameworks = (Get-Content -LiteralPath (Join-Path $packageRoot "Briosa.Cli.runtimeconfig.json") -Raw |
            ConvertFrom-Json).runtimeOptions.includedFrameworks | ConvertTo-Json -Compress
        $serverFrameworks = (Get-Content -LiteralPath (Join-Path $packageRoot "Briosa.Server.runtimeconfig.json") -Raw |
            ConvertFrom-Json).runtimeOptions.includedFrameworks | ConvertTo-Json -Compress
        Assert-Condition -Condition ($cliFrameworks -ceq $serverFrameworks) -Message "The CLI and the server bundle different runtimes."
        Write-Host "The CLI's $($cliAssets.Count - $cliOnlyAssemblies.Count) shared assemblies are the server's."

        # It starts from the extracted package, on its bundled runtime, from a foreign
        # working directory, with no server running.
        $cliExecutable = Join-Path $packageRoot "Briosa.Cli.exe"
        $cliWorkingDirectory = Join-Path $temporaryRoot "cli-cwd"
        [IO.Directory]::CreateDirectory($cliWorkingDirectory) | Out-Null
        foreach ($command in @("version", "help")) {
            $run = Invoke-PackagedCli -Executable $cliExecutable -Arguments @($command) -WorkingDirectory $cliWorkingDirectory
            Assert-Condition -Condition ($run.ExitCode -eq 0 -and $run.Error.Length -eq 0) -Message "The packaged CLI '$command' failed with exit code $($run.ExitCode)."
            Assert-Condition `
                -Condition ($run.Output.EndsWith("`n", [StringComparison]::Ordinal) -and $run.Output.IndexOf("`n") -eq $run.Output.Length - 1 -and
                    $run.Output[0] -eq '{') `
                -Message "The packaged CLI '$command' did not write exactly one JSON line."
            $envelope = $run.Output | ConvertFrom-Json
            Assert-Condition `
                -Condition ($envelope.envelope_version -eq 1 -and $envelope.command -ceq $command -and
                    $envelope.outcome -ceq "succeeded" -and $envelope.exit_code -eq 0) `
                -Message "The packaged CLI '$command' wrote an unexpected envelope."
            if ($command -eq "version") {
                Assert-Condition `
                    -Condition ($envelope.data.cli_version -ceq $Version -and $envelope.data.spatial_analyzer_target -ceq "2026.1.0529.7") `
                    -Message "The packaged CLI reports the wrong version or target."
            }
            else {
                $expectedUsage = @(
                    "  mcp [--max-inline-bytes N] [--endpoint URL] [--allow sdk-lifecycle] [--allow application-lifecycle]",
                    "  lifecycle launch-spatial-analyzer --allow application-lifecycle [--start-minimized] [--deadline-seconds N] [--endpoint URL]",
                    "  lifecycle close-owned-spatial-analyzer --allow application-lifecycle --expected-application-generation N [--deadline-seconds N] [--endpoint URL]")
                foreach ($line in $expectedUsage) {
                    Assert-Condition -Condition (@($envelope.data.usage) -ccontains $line) `
                        -Message "The packaged CLI's help is missing '$line'."
                }
            }
        }
        Write-Host "The packaged CLI $Version starts from the package and prints its version and help without a server."
    }
    else {
        Assert-Condition `
            -Condition ($presentCliFiles.Count -eq 0 -and @(Get-ChildItem -LiteralPath $packageRoot -Recurse -File -Filter "Briosa.Cli*").Count -eq 0) `
            -Message "This target's package must not contain the Briosa CLI yet (#447)."
    }
    Assert-Condition `
        -Condition (-not (Test-Path -LiteralPath (Join-Path $packageRoot "Properties\launchSettings.json"))) `
        -Message "The development launch profile must not appear in the package."
    Assert-Condition `
        -Condition (-not (Test-Path -LiteralPath (Join-Path $packageRoot "appsettings.Development.json"))) `
        -Message "Development settings must not appear in the package."
    $serverAssemblyText = [Text.Encoding]::UTF8.GetString(
        [IO.File]::ReadAllBytes((Join-Path $packageRoot "Briosa.Server.dll")))
    Assert-Condition `
        -Condition (-not $serverAssemblyText.Contains(
            "spatialanalyzer-briosa-development",
            [StringComparison]::Ordinal)) `
        -Message "The Debug user-secrets identity must not appear in the Release server assembly."

    foreach ($developmentOnlyAssembly in @(
        "Grpc.AspNetCore.Server.Reflection.dll",
        "Grpc.Reflection.dll")) {
        Assert-Condition `
            -Condition (-not (Test-Path -LiteralPath (Join-Path $packageRoot $developmentOnlyAssembly))) `
            -Message "The Production package contains development-only gRPC reflection assembly '$developmentOnlyAssembly'."
    }
    $serverDependencies = Get-Content -LiteralPath (Join-Path $packageRoot "Briosa.Server.deps.json") -Raw
    Assert-Condition `
        -Condition (-not $serverDependencies.Contains("Grpc.AspNetCore.Server.Reflection", [StringComparison]::Ordinal)) `
        -Message "The Production dependency manifest includes the development reflection host."
    Assert-Condition `
        -Condition (-not $serverDependencies.Contains('Grpc.Reflection', [StringComparison]::Ordinal)) `
        -Message "The Production dependency manifest includes the reflection protocol runtime."

    $checksumRoot = Join-Path $packageRoot "files.sha256"
    foreach ($line in Get-Content -LiteralPath $checksumRoot) {
        $match = [regex]::Match($line, '^([0-9A-Fa-f]{64})  (.+)$')
        Assert-Condition -Condition $match.Success -Message "Malformed entry in files.sha256."
        $filePath = Join-Path $packageRoot $match.Groups[2].Value
        Assert-Condition -Condition (Test-Path -LiteralPath $filePath -PathType Leaf) -Message "A file listed in files.sha256 is missing."
        $actualHash = (Get-FileHash -LiteralPath $filePath -Algorithm SHA256).Hash
        Assert-Condition -Condition ($actualHash -eq $match.Groups[1].Value) -Message "An internal package checksum does not match."
    }

    $serverExecutable = Join-Path $packageRoot "Briosa.Server.exe"
    $diagnosticsOutput = @(& $serverExecutable diagnostics)
    $diagnosticsExitCode = $LASTEXITCODE
    Assert-Condition -Condition ($diagnosticsExitCode -eq 0) -Message "Packaged offline diagnostics failed."
    $diagnostics = ($diagnosticsOutput -join [Environment]::NewLine) | ConvertFrom-Json
    Assert-Condition -Condition $diagnostics.ready_to_launch -Message "Packaged offline diagnostics did not report ready_to_launch."
    Assert-Condition -Condition ($diagnostics.spatial_analyzer_target -eq "2026.1.0529.7") -Message "Packaged diagnostics reported the wrong SpatialAnalyzer target."
    Assert-Condition -Condition (-not $diagnostics.spatial_analyzer_bundled) -Message "Packaged diagnostics must not claim to bundle SpatialAnalyzer."

    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    $listener.Start()
    $port = ([Net.IPEndPoint]$listener.LocalEndpoint).Port
    $listener.Stop()

    $standardOutput = Join-Path $temporaryRoot "server.stdout.log"
    $standardError = Join-Path $temporaryRoot "server.stderr.log"
    $defaultLogDirectory = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Briosa\logs\2026.1.0529.7'
    $previousLogs = @(Get-ChildItem -LiteralPath $defaultLogDirectory -Filter 'briosa-*.jsonl' -ErrorAction SilentlyContinue |
        Select-Object -ExpandProperty Name)
    # Launch from a foreign working directory whose poison settings (an unknown
    # admission profile) fail startup if the host reads configuration from it.
    $foreignWorkingDirectory = Join-Path $temporaryRoot "foreign-cwd"
    [IO.Directory]::CreateDirectory($foreignWorkingDirectory) | Out-Null
    Set-Content -LiteralPath (Join-Path $foreignWorkingDirectory "appsettings.json") -Encoding utf8 -Value `
        '{"Briosa":{"Security":{"Operations":{"Profile":"poison-profile"}}}}'
    $workerVariable = "Briosa__Worker__ExecutablePath"
    $previousWorkerPath = [Environment]::GetEnvironmentVariable($workerVariable)
    [Environment]::SetEnvironmentVariable(
        $workerVariable,
        (Join-Path $workerTestHostOutput "Briosa.Worker.TestHost.exe"))
    try {
        $processArguments = @{
            FilePath = $serverExecutable
            ArgumentList = @("--Briosa:Endpoint:Port=$port", "--Briosa:Desktop:Mode=Disabled")
            WorkingDirectory = $foreignWorkingDirectory
            WindowStyle = "Hidden"
            RedirectStandardOutput = $standardOutput
            RedirectStandardError = $standardError
            PassThru = $true
        }
        $startupStopwatch = [Diagnostics.Stopwatch]::StartNew()
        $serverProcess = Start-Process @processArguments
    }
    finally {
        # SetEnvironmentVariable would restore $null as a defined-but-empty variable.
        if ($null -eq $previousWorkerPath) {
            Remove-Item -LiteralPath "Env:$workerVariable" -ErrorAction SilentlyContinue
        } else {
            [Environment]::SetEnvironmentVariable($workerVariable, $previousWorkerPath)
        }
    }

    $listening = $false
    $deadline = [DateTimeOffset]::UtcNow.AddSeconds(30)
    while ([DateTimeOffset]::UtcNow -lt $deadline -and -not $listening) {
        if ($serverProcess.HasExited) {
            break
        }

        $client = [Net.Sockets.TcpClient]::new()
        try {
            $connectTask = $client.ConnectAsync([Net.IPAddress]::Loopback, $port)
            $listening = $connectTask.Wait(250) -and $client.Connected
        }
        catch {
            $listening = $false
        }
        finally {
            $client.Dispose()
        }

        if (-not $listening) {
            Start-Sleep -Milliseconds 100
        }
    }

    $startupStopwatch.Stop()
    Assert-Condition -Condition $listening -Message "The packaged host did not open its configured loopback endpoint from a foreign working directory without SpatialAnalyzer."
    # The file writer is asynchronous: an open listener does not imply that its
    # startup record has reached disk. Verify the hidden host's default sink.
    $loggedStartup = $false
    $logDeadline = [DateTimeOffset]::UtcNow.AddSeconds(15)
    while (-not $loggedStartup -and [DateTimeOffset]::UtcNow -lt $logDeadline) {
        foreach ($file in Get-ChildItem -LiteralPath $defaultLogDirectory -Filter 'briosa-*.jsonl' -ErrorAction SilentlyContinue |
            Where-Object { $_.Name -notin $previousLogs }) {
            try {
                foreach ($line in Get-Content -LiteralPath $file.FullName -ErrorAction Stop) {
                    $record = $line | ConvertFrom-Json -ErrorAction Stop
                    if ($record.MessageTemplate -eq 'ControlPlaneReady' -and
                        $record.Properties.SchemaVersion -eq 1 -and
                        $file.Name.Contains($record.Properties.ServerInstanceId)) {
                        $loggedStartup = $true
                    }
                }
            }
            catch { } # A writer may still be completing its first JSONL record.
        }
        if (-not $loggedStartup) { Start-Sleep -Milliseconds 100 }
    }
    Assert-Condition -Condition $loggedStartup -Message "The hidden packaged host did not persist a structured startup record in its default per-user log directory."
    $serverProcess.Refresh()

    if (-not $serverProcess.HasExited) {
        Stop-Process -Id $serverProcess.Id -Force
        $serverProcess.WaitForExit()
    }
    $serverProcess.Dispose()
    $serverProcess = $null

    $unsafeStandardOutput = Join-Path $temporaryRoot "unsafe-server.stdout.log"
    $unsafeStandardError = Join-Path $temporaryRoot "unsafe-server.stderr.log"
    $unsafeProcessArguments = @{
        FilePath = $serverExecutable
        ArgumentList = @(
            "--Briosa:Endpoint:Address=0.0.0.0",
            "--Briosa:Desktop:Mode=Disabled",
            "--Briosa:Endpoint:Port=$port")
        WorkingDirectory = $packageRoot
        WindowStyle = "Hidden"
        RedirectStandardOutput = $unsafeStandardOutput
        RedirectStandardError = $unsafeStandardError
        PassThru = $true
    }
    $serverProcess = Start-Process @unsafeProcessArguments
    $unsafeProcessExited = $serverProcess.WaitForExit(10000)
    Assert-Condition `
        -Condition $unsafeProcessExited `
        -Message "The packaged host did not reject a non-loopback endpoint."
    $serverProcess.WaitForExit()
    Assert-Condition `
        -Condition ($serverProcess.ExitCode -ne 0) `
        -Message "The packaged host accepted a non-loopback endpoint."
    $serverProcess.Dispose()
    $serverProcess = $null
    $desktopSmoke = Join-Path $repositoryRoot "tests/Briosa.ControlCenter.Smoke/Briosa.ControlCenter.Smoke.csproj"
    Invoke-DotNet @("restore", $desktopSmoke, "--locked-mode")
    Invoke-DotNet @("build", $desktopSmoke, "-c", "Release", "--no-restore")
    Invoke-DotNet @("run", "--project", $desktopSmoke, "-c", "Release", "--no-build", "--no-restore", "--",
        "--package", $packageRoot, (Join-Path $workerTestHostOutput "Briosa.Worker.TestHost.exe"))
    Write-Host "Package reproducibility, protocol descriptor, checksums, signing selection, $(if ($includeCli) { 'CLI layout and start, ' } else { 'absence of the CLI, ' })diagnostics, desktop ownership, and launch smoke tests passed."
}
finally {
    if ($null -ne $serverProcess -and -not $serverProcess.HasExited) {
        Stop-Process -Id $serverProcess.Id -Force
        $serverProcess.WaitForExit()
    }

    $resolvedTemporaryRoot = [IO.Path]::GetFullPath($temporaryRoot)
    if ($resolvedTemporaryRoot.StartsWith($temporaryBase, [StringComparison]::OrdinalIgnoreCase) -and
        (Test-Path -LiteralPath $resolvedTemporaryRoot)) {
        Remove-TemporaryTree -Path $resolvedTemporaryRoot
    }
}
