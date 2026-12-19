Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$evidence = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'licenses/reviewed-windows-evidence.json') -Raw | ConvertFrom-Json -AsHashtable
# NuGet's package archive reader, loaded on first use by Get-NuGetContentHash.
$packageArchiveReader = $null

function Set-PublishedOwner {
    param($Owners, [string]$Path, [string]$Owner)

    if ($Owners.ContainsKey($Path) -and $Owners[$Path] -ine $Owner) {
        throw "Conflicting owners for '$Path': '$($Owners[$Path])' and '$Owner'."
    }
    $Owners[$Path] = $Owner
}

function Add-PublishedComponent {
    param($Components, $Owners, [string]$Id, [string]$Version, [string]$Directory, [string]$Path, [string]$Source, [string]$NativeName, [string]$ContentHash)

    $key = "$Id/$Version"
    Set-PublishedOwner $Owners $Path $key
    if (-not $Components.ContainsKey($key)) {
        # Origins: the file each path was published from. For a product executable, the
        # apphost template it was made from. ContentHash: the package's content hash in the
        # locked restore of the project that published it, empty when its lock file has none.
        $Components[$key] = @{ Directory = $Directory; Files = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase); Native = @{}; Origins = @{}; ContentHash = $ContentHash }
    }
    elseif ($Components[$key].Directory -ine $Directory) { throw "Conflicting restore locations for $key." }
    elseif ($Components[$key].ContentHash -cne $ContentHash) { throw "The locked restores of the published projects disagree on the content hash of $key." }
    [void]$Components[$key].Files.Add($Path)
    $Components[$key].Origins[$Path] = $Source
    if ($NativeName) { $Components[$key].Native[$Path] = $NativeName }
}

function Test-ProductOutput {
    param($Item, $Receipt, [string]$Source, [string]$RelativePath, [string]$TargetDirectory)

    $properties = $Receipt.Properties
    $project = $properties['MSBuildProjectFullPath']
    $name = $properties.TargetName
    if ($project -and $RelativePath -ceq "$name.dll" -and
        @($Receipt.Items['IntermediateAssembly'] | Where-Object FullPath -IEQ $Source).Count -eq 1) { return $true }
    if (($RelativePath -ceq "$name.deps.json" -and $Source -ieq $properties['ProjectDepsFilePath']) -or
        ($RelativePath -ceq "$name.runtimeconfig.json" -and $Source -ieq $properties['ProjectRuntimeConfigFilePath'])) { return $true }
    if ($name -ceq 'Briosa.Server' -and $project -and $RelativePath -ceq 'appsettings.json' -and
        $Source -ieq (Join-Path (Split-Path -Parent $project) 'appsettings.json')) { return $true }
    if ($name -ceq 'Briosa.Worker' -and $RelativePath -ceq 'Briosa.SpatialAnalyzer.Interop.dll') {
        $interop = [IO.Path]::GetFullPath((Join-Path $TargetDirectory "interop/SpatialAnalyzer/$(Split-Path $TargetDirectory -Leaf)/$RelativePath"))
        if ($Source -ieq $interop -and $Item['ReferenceSourceTarget'] -eq 'ResolveAssemblyReference') { return $true }
    }
    $referenced = $Item['MSBuildSourceProjectFile']
    if ($Item['ReferenceSourceTarget'] -ne 'ProjectReference' -or -not $referenced -or
        -not [IO.File]::Exists($referenced) -or $Item['ResolvedFrom'] -ine $Source) { return $false }
    $projectName = [IO.Path]::GetFileNameWithoutExtension($referenced)
    if ($projectName -cnotmatch '^Briosa\.[a-zA-Z.]+$' -or $RelativePath -cne "$projectName.dll") { return $false }
    $projectRoot = Join-Path $TargetDirectory 'src' $projectName
    $bin = (Join-Path $projectRoot 'bin') + [IO.Path]::DirectorySeparatorChar
    $referenced -ieq (Join-Path $projectRoot "$projectName.csproj") -and
        $Source.StartsWith($bin, [StringComparison]::OrdinalIgnoreCase) -and
        [IO.Path]::GetFileName($Source) -ceq $RelativePath
}

function Get-LockedContentHashes {
    param([string]$ProjectPath)

    # The content hash of every package in one project's locked restore, by 'id/version':
    # the packages.lock.json beside the project, which a restore in locked mode holds the
    # resolved graph to. A project without a lock file has none.
    $hashes = [Collections.Generic.Dictionary[string, string]]::new([StringComparer]::OrdinalIgnoreCase)
    $lockPath = if ($ProjectPath) { Join-Path (Split-Path -Parent $ProjectPath) 'packages.lock.json' }
    if (-not $lockPath -or -not [IO.File]::Exists($lockPath)) { return $hashes }
    $dependencies = (Get-Content -LiteralPath $lockPath -Raw | ConvertFrom-Json -AsHashtable)['dependencies']
    if (-not $dependencies) { return $hashes }
    foreach ($framework in $dependencies.Values) {
        foreach ($id in $framework.Keys) {
            # A project reference has neither a resolved version nor a content hash.
            $resolved = $framework[$id]['resolved']
            $contentHash = $framework[$id]['contentHash']
            if (-not $resolved -or -not $contentHash) { continue }
            $key = "$id/$resolved"
            if ($hashes.ContainsKey($key) -and $hashes[$key] -cne $contentHash) {
                throw "The locked restore '$lockPath' lists two content hashes for $key."
            }
            $hashes[$key] = [string]$contentHash
        }
    }
    $hashes
}

function Get-NuGetContentHash {
    param([IO.Stream]$Archive)

    # The value a locked restore records for a package archive. For a signed package NuGet
    # hashes the archive without its signature, so the SHA-512 of the file is another value.
    # The NuGet.Packaging of the SDK that restores and publishes computes it here, in a load
    # context of its own, so an assembly this session already holds cannot take its place.
    if (-not $script:packageArchiveReader) {
        $version = [string](@(& dotnet --version) | Select-Object -Last 1)
        $sdkRoots = @(& dotnet --list-sdks | ForEach-Object {
            if ($_ -match '^(?<version>\S+) \[(?<root>.+)\]$' -and $Matches['version'] -ceq $version) { $Matches['root'] }
        })
        if ($LASTEXITCODE -ne 0 -or $sdkRoots.Count -ne 1) {
            throw "Cannot find the .NET SDK '$version' that restores and publishes. Restored package archives cannot be compared with the locked restore."
        }
        $sdk = Join-Path $sdkRoots[0] $version
        $name = "Briosa.NuGetContentHash $sdk"
        $context = [Runtime.Loader.AssemblyLoadContext]::All | Where-Object Name -CEQ $name | Select-Object -First 1
        if (-not $context) {
            $context = [Runtime.Loader.AssemblyLoadContext]::new($name, $false)
            # NuGet.Packaging last: a context of this kind finds only what it already holds.
            foreach ($assembly in 'NuGet.Common', 'NuGet.Versioning', 'NuGet.Frameworks', 'NuGet.Configuration', 'NuGet.Packaging') {
                [void]$context.LoadFromAssemblyPath((Join-Path $sdk "$assembly.dll"))
            }
        }
        $packaging = $context.Assemblies | Where-Object { $_.GetName().Name -ceq 'NuGet.Packaging' }
        $script:packageArchiveReader = $packaging.GetType('NuGet.Packaging.PackageArchiveReader', $true)
    }
    $Archive.Position = 0
    # The reader leaves the caller's stream open.
    $reader = $script:packageArchiveReader::new($Archive, $true)
    try { $reader.GetContentHash([Threading.CancellationToken]::None, $null) }
    finally { $reader.Dispose() }
}

function Get-PublishedComponents {
    param($Publishes, [string]$TargetDirectory, $Owners = @{})

    $components = @{}
    foreach ($publish in $Publishes) {
        $receipt = $publish.Receipt
        # The publishing project's locked restore, read when a package first needs it.
        $lockedHashes = $null
        $assets = Get-Content -LiteralPath $receipt.Properties.ProjectAssetsFile -Raw | ConvertFrom-Json -AsHashtable
        $packageFolders = @($assets.packageFolders.Keys | ForEach-Object {
            [IO.Path]::GetFullPath($_).TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
        })
        $appHosts = @($receipt.Items.ResolvedAppHostPack | Where-Object Path -EQ $receipt.Properties.AppHostSourcePath)
        if ($appHosts.Count -ne 1 -or -not (Test-Path -LiteralPath $appHosts[0].Path -PathType Leaf)) {
            throw 'Could not identify the exact .NET apphost pack used by publish.'
        }
        $appHost = $appHosts[0]
        $appHostVersion = Split-Path $appHost.PackageDirectory -Leaf
        $appHostId = Split-Path (Split-Path $appHost.PackageDirectory -Parent) -Leaf
        if ($appHostId -ine 'Microsoft.NETCore.App.Host.win-x64' -or $appHostVersion -notmatch '^\d+\.\d+\.\d+$') {
            throw "Unrecognized apphost pack: $appHostId/$appHostVersion. Review its license and publish metadata."
        }
        $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        foreach ($item in $receipt.Items.ResolvedFileToPublish) {
            $relativePath = $item.RelativePath.Replace('\', '/')
            if ($relativePath.EndsWith('.pdb', [StringComparison]::OrdinalIgnoreCase)) { continue }
            if (-not (Test-Path -LiteralPath (Join-Path $publish.Output $relativePath) -PathType Leaf)) {
                throw "Expected publish asset is missing: $relativePath"
            }
            if (-not $seen.Add($relativePath)) { throw "Duplicate publish receipt path '$relativePath'." }
            $path = $publish.Prefix + $relativePath
            $source = [IO.Path]::GetFullPath($item.FullPath)
            $packageFolder = $packageFolders | Where-Object { $source.StartsWith($_, [StringComparison]::OrdinalIgnoreCase) } | Select-Object -First 1
            if ($packageFolder) {
                $parts = $source.Substring($packageFolder.Length).Split([IO.Path]::DirectorySeparatorChar, 3)
                if ($parts.Count -ne 3) { throw "Could not identify the restored package for $path." }
                $id = $item['NuGetPackageId'] ?? $parts[0]
                $version = $item['NuGetPackageVersion'] ?? $parts[1]
                if ($id -ine $parts[0] -or $version -ine $parts[1]) { throw "Conflicting NuGet package identity for $path." }
                $nativeName = if ($item['AssetType'] -eq 'native' -or $parts[2] -match '^runtimes[\\/]win-x64[\\/]native[\\/]') {
                    [IO.Path]::GetFileName($source)
                }
                $lockedHashes ??= Get-LockedContentHashes $receipt.Properties['MSBuildProjectFullPath']
                $contentHash = ''
                [void]$lockedHashes.TryGetValue("$id/$version", [ref]$contentHash)
                Add-PublishedComponent $components $owners $id $version (Join-Path $packageFolder $parts[0] $parts[1]) $path $source $nativeName $contentHash
            }
            elseif ($item['IsKeyOutput'] -eq 'True' -and $source -ieq $receipt.Properties['AppHostIntermediatePath'] -and
                $relativePath -ceq "$($receipt.Properties.TargetName).exe") {
                Add-PublishedComponent $components $owners 'Microsoft.NETCore.App.Host.win-x64' $appHostVersion $appHost.PackageDirectory $path $appHost.Path
            }
            elseif (Test-ProductOutput $item $receipt $source $relativePath $TargetDirectory) {
                Set-PublishedOwner $owners $path 'Briosa'
            }
            else {
                throw "Unclassified publish asset '$path'. Review its origin and license before packaging."
            }
        }
        foreach ($file in Get-ChildItem -LiteralPath $publish.Output -File -Recurse | Where-Object Extension -NE '.pdb') {
            $relativePath = [IO.Path]::GetRelativePath($publish.Output, $file.FullName).Replace('\', '/')
            if ($seen.Contains($relativePath)) { continue }
            $properties = $receipt.Properties
            if (($properties.StaticWebAssetEndpointsPublishManifestPath -and
                    $relativePath -ceq "$($properties.TargetName).staticwebassets.endpoints.json") -or
                ($properties.TargetName -ceq 'Briosa.Server' -and $relativePath -ceq 'web.config' -and
                    -not [IO.File]::Exists((Join-Path (Split-Path -Parent $properties.MSBuildProjectFullPath) 'web.config')))) {
                Set-PublishedOwner $owners ($publish.Prefix + $relativePath) 'Briosa'
                continue
            }
            throw "Publish output '$relativePath' has no source record. Review its origin and license."
        }
    }
    $components
}

function Add-ReviewedText {
    param([string]$PackageRoot, [string]$Name, [string]$SharedPrefix = '')

    $review = $evidence.texts[$Name]
    $source = Join-Path $PSScriptRoot 'licenses' $review.file
    if ((Get-FileHash -LiteralPath $source).Hash -ine $review.sha256) {
        throw "Reviewed text '$Name' differs from its evidence digest."
    }
    Add-PackageText $PackageRoot ([IO.File]::ReadAllText($source, [Text.UTF8Encoding]::new($false, $true))) $SharedPrefix
}

function Read-PackageText {
    param($Entry)

    $reader = [IO.StreamReader]::new($Entry.Open(), [Text.UTF8Encoding]::new($false, $true), $true)
    try { $reader.ReadToEnd() } finally { $reader.Dispose() }
}

function ConvertTo-PackageText {
    param([string]$Text)
    if ([string]::IsNullOrWhiteSpace($Text)) { throw 'Cannot package an empty third-party notice or license.' }
    $Text.Replace("`r`n", "`n").Replace("`r", "`n").TrimEnd("`n") + "`n"
}

function Get-PackageTextHash {
    param([string]$Text)
    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes((ConvertTo-PackageText $Text)))).ToLowerInvariant()
}

function Add-PackageText {
    param([string]$PackageRoot, [string]$Text,
        # The folder, inside the package, of a nested package whose LICENSE.txt and
        # licenses/texts this package uses in place of copies of its own. Empty for a
        # package that holds its own texts.
        [string]$SharedPrefix = '')

    $text = ConvertTo-PackageText $Text
    $bytes = [Text.Encoding]::UTF8.GetBytes($text)
    $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)).ToLowerInvariant()
    if ($hash -ieq (Get-FileHash -LiteralPath (Join-Path $PackageRoot "${SharedPrefix}LICENSE.txt")).Hash) { return "${SharedPrefix}LICENSE.txt" }
    if ($SharedPrefix) {
        $shared = "${SharedPrefix}licenses/texts/$hash.txt"
        $sharedPath = Join-Path $PackageRoot $shared
        if ([IO.File]::Exists($sharedPath)) {
            if ((Get-FileHash -LiteralPath $sharedPath).Hash -ine $hash) {
                throw "Shared rights text '$shared' differs from its content-addressed name."
            }
            return $shared
        }
    }
    $relativePath = "licenses/texts/$hash.txt"
    $path = Join-Path $PackageRoot $relativePath
    if (-not (Test-Path -LiteralPath $path)) {
        [void][IO.Directory]::CreateDirectory((Split-Path -Parent $path))
        [IO.File]::WriteAllBytes($path, $bytes)
    }
    $relativePath
}

function Assert-BrandResourceHash {
    param([string]$AssemblyPath, $Expected)

    $pe = [Reflection.PortableExecutable.PEReader]::new([IO.File]::OpenRead($AssemblyPath))
    try {
        $metadata = [Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
        $section = $pe.GetSectionData($pe.PEHeaders.CorHeader.ResourcesDirectory.RelativeVirtualAddress)
        foreach ($handle in $metadata.ManifestResources) {
            $resource = $metadata.GetManifestResource($handle)
            if (-not $resource.Implementation.IsNil -or $metadata.GetString($resource.Name) -cne 'Briosa.ControlCenter.App.g.resources') { continue }
            $reader = $section.GetReader([int]$resource.Offset, ($section.Length - [int]$resource.Offset))
            $resourceBytes = $reader.ReadBytes($reader.ReadInt32())
            $resources = [Resources.ResourceReader]::new([IO.MemoryStream]::new($resourceBytes))
            $sha256 = [Security.Cryptography.SHA256]::Create()
            try {
                foreach ($name in $Expected.Keys) {
                    [string]$type = ''
                    [byte[]]$bytes = @()
                    $resources.GetResourceData($name, [ref]$type, [ref]$bytes)
                    if ($type -cne 'ResourceTypeCode.Stream' -or $bytes.Length -lt 4 -or
                        [Convert]::ToHexString($sha256.ComputeHash($bytes, 4, $bytes.Length - 4)) -ine $Expected[$name]) {
                        throw "Embedded desktop brand resource differs from its reviewed digest: $name."
                    }
                }
            }
            finally { $sha256.Dispose(); $resources.Dispose() }
            return
        }
        throw 'Missing WPF brand resources in the published desktop application.'
    }
    finally { $pe.Dispose() }
}

function Assert-ReviewedPackTexts {
    param([string]$Identity, [string]$Kind, $Entries, $Reviewed)

    # The evidence names each text a reviewed pack carries, with the digest of the text as
    # packaged. A restored archive that lacks one, changes one or adds one stops packaging.
    if ($null -eq $Reviewed) { throw "No reviewed $Kind record for $Identity." }
    $found = [Collections.Generic.Dictionary[string, string]]::new([StringComparer]::Ordinal)
    foreach ($entry in $Entries) { $found[$entry.FullName] = Get-PackageTextHash (Read-PackageText $entry) }
    foreach ($name in $Reviewed.Keys) {
        if (-not $found.ContainsKey($name)) { throw "Missing reviewed $Kind '$name' in $Identity." }
        if ($found[$name] -cne $Reviewed[$name]) { throw "The $Kind '$name' in $Identity differs from its reviewed digest." }
    }
    foreach ($name in $found.Keys) {
        if (@($Reviewed.Keys) -cnotcontains $name) { throw "Unreviewed $Kind '$name' in $Identity." }
    }
}

function Get-AppHostCodeHash {
    param([string]$Path, [byte[]]$Bytes)

    # The SHA-256 of the raw .text section. Publish writes the application's name,
    # subsystem and resources into a copy of the SDK's apphost and leaves its code as it is.
    $pe = [Reflection.PortableExecutable.PEReader]::new([IO.MemoryStream]::new($Bytes))
    try {
        $code = @($pe.PEHeaders.SectionHeaders | Where-Object Name -CEQ '.text')
        if ($code.Count -ne 1 -or $code[0].SizeOfRawData -le 0 -or
            $code[0].PointerToRawData + $code[0].SizeOfRawData -gt $Bytes.Length) {
            throw "Cannot read the code section of '$Path'."
        }
        $sha256 = [Security.Cryptography.SHA256]::Create()
        try { [Convert]::ToHexString($sha256.ComputeHash($Bytes, $code[0].PointerToRawData, $code[0].SizeOfRawData)) }
        finally { $sha256.Dispose() }
    }
    finally { $pe.Dispose() }
}

function Assert-ReviewedAppHost {
    param([string]$PackageRoot, [string]$Identity, [string[]]$Files, $Origins)

    # The pack directory states a version only. The template that publish selected and the
    # code of every product executable must be the reviewed apphost. The second check also
    # holds when an incremental build reused an executable made from another template.
    $review = $evidence['appHost']
    foreach ($path in $Files) {
        $template = $Origins[$path]
        if (-not $review -or -not $template -or
            (Get-FileHash -LiteralPath $template).Hash -ine $review['templateSha256']) {
            throw "Unreviewed apphost template for '$path' in $Identity. Review the SDK's apphost before packaging."
        }
        $executable = Join-Path $PackageRoot $path
        $bytes = [IO.File]::ReadAllBytes($executable)
        if ((Get-AppHostCodeHash $executable $bytes) -ine $review['codeSha256']) {
            throw "Published apphost '$path' differs from the reviewed code of $Identity. Rebuild it from the reviewed template."
        }
        # Get-PublishedComponents matched the filename to the project's TargetName.
        # All projects share the same host code. Check the exact, NUL-terminated DLL
        # name at the reviewed template's application path slot, including in desktop/.
        $assembly = [IO.Path]::GetFileNameWithoutExtension($path) + '.dll'
        $expected = $assembly + [char]0
        $length = [Text.Encoding]::UTF8.GetByteCount($expected)
        $offset = $review['entryAssemblyOffset']
        if ($offset -isnot [long] -or $offset -lt 0 -or $offset -gt $bytes.Length - $length -or
            -not [Text.Encoding]::UTF8.GetString($bytes, $offset, $length).Equals($expected, [StringComparison]::Ordinal)) {
            throw "Published apphost '$path' does not name the expected assembly '$assembly'. Rebuild the application."
        }
    }
}

function Get-RestoredPackageNotices {
    param([string]$PackageRoot, [string]$Identity, [string]$Directory, [string[]]$Files, $Native = @{}, $Origins = @{}, [switch]$AppHost,
        # The package's content hash in the locked restore. Required for every archive that
        # the evidence does not review by its own digest.
        [string]$ContentHash,
        # See Add-PackageText.
        [string]$SharedPrefix = '')

    $id, $version = $Identity.Split('/', 2)
    $runtimeReview = $evidence.runtimeNativeFiles[$id]
    if ($id -imatch '^Microsoft\.[^.]+\.App\.Runtime\.win-x64$' -and -not $runtimeReview) {
        throw "Unreviewed Windows runtime pack $Identity. Review the pack and its per-file terms before packaging."
    }
    if (($runtimeReview -or $id -ieq 'Microsoft.NETCore.App.Host.win-x64') -and $version -cne $evidence.runtimeVersion) {
        throw "Unreviewed Windows runtime pack $Identity. Review the version and per-file terms before packaging."
    }
    $archivePath = Join-Path $Directory ("$id.$version.nupkg".ToLowerInvariant())
    if (-not (Test-Path -LiteralPath $archivePath -PathType Leaf)) { throw "No restored package archive for $Identity." }
    $packReview = if ($runtimeReview -and $evidence['runtimePacks']) { $evidence.runtimePacks[$id] }
    # One handle, held against writers from the comparison below until the last text is
    # read: the archive that is compared is the archive the notices come from.
    $archiveStream = [IO.File]::Open($archivePath, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
    try {
        if ($runtimeReview) {
            # The version alone does not identify a runtime pack: the restored archive must be
            # the reviewed one, whatever a package cache holds under that version.
            if (-not $packReview -or
                [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($archiveStream)) -ine $packReview['archiveSha256']) {
                throw "Restored package archive for $Identity differs from its reviewed digest. Review the pack, its own license and notices and its files before packaging."
            }
        }
        elseif ($id -ieq 'Microsoft.NETCore.App.Host.win-x64') {
            # The SDK template is reviewed, but no separately restored host archive is.
            throw "No reviewed apphost archive for $Identity. Use the apphost included in the reviewed .NET SDK."
        }
        else {
            # An ordinary package: the archive itself must have the content hash that the
            # locked restore records. The package cache keeps hash files beside the archive,
            # and they keep their values when the archive changes, for example when it loses
            # or changes a notice, so they are not read here.
            if ([string]::IsNullOrWhiteSpace($ContentHash)) {
                throw "No content hash for $Identity in the locked restore of the project that ships it. Commit its packages.lock.json and restore in locked mode before packaging."
            }
            if ((Get-NuGetContentHash $archiveStream) -cne $ContentHash) {
                throw "Restored package archive for $Identity differs from the content hash in the locked restore. Its license and notices are not the reviewed package's: inspect the package cache, restore the package again and review any difference before packaging."
            }
        }
        $archiveStream.Position = 0
        $archive = [IO.Compression.ZipArchive]::new($archiveStream, [IO.Compression.ZipArchiveMode]::Read)
    }
    catch {
        $archiveStream.Dispose()
        throw
    }
    try {
        $nuspec = $archive.Entries | Where-Object FullName -IEQ "$id.nuspec" | Select-Object -First 1
        if (-not $nuspec) { throw "Missing nuspec for $Identity." }
        [xml]$xml = Read-PackageText $nuspec
        $metadata = $xml.SelectSingleNode("/*[local-name()='package']/*[local-name()='metadata']")
        if ($metadata.id -ine $id -or $metadata.version -ine $version) { throw "Restored nuspec identity differs from $Identity." }
        $license = $metadata.SelectSingleNode("*[local-name()='license']")
        if (-not $license -or [string]::IsNullOrWhiteSpace($license.InnerText)) {
            throw "Missing license metadata for $Identity. Review the resolved package before packaging."
        }
        $declaration = $license.InnerText.Trim()
        $repository = $metadata.SelectSingleNode("*[local-name()='repository']")
        $sourceUrl = if ($repository) { $repository.GetAttribute('url') }
        $commit = if ($repository) { $repository.GetAttribute('commit') }
        if ($id -ieq 'Microsoft.WindowsDesktop.App.Runtime.win-x64' -and
            ($sourceUrl -cne 'https://github.com/dotnet/dotnet' -or $commit -cne $evidence.desktopSourceCommit)) {
            throw "Unreviewed Windows Desktop runtime source '$sourceUrl' at '$commit' for $Identity."
        }
        $licenseEntries = @($archive.Entries | Where-Object Name -Match '^(licen[cs]e|copying)([._-][^.]+)*$')
        $noticeEntries = @($archive.Entries | Where-Object Name -Match '^(copyright|notices?|third[ _-]?party[ _-]?notices?)([._-][^.]+)*$')
        if ($runtimeReview) {
            Assert-ReviewedPackTexts $Identity 'license' $licenseEntries $packReview['licenses']
            Assert-ReviewedPackTexts $Identity 'third-party notice' $noticeEntries $packReview['notices']
        }
        if ($id -ieq 'Microsoft.NETCore.App.Runtime.win-x64' -and (-not $licenseEntries -or -not $noticeEntries)) {
            throw "Missing .NET runtime license or third-party notices for $Identity."
        }
        $packageCopyright = @($metadata.SelectNodes("*[local-name()='copyright']") | ForEach-Object { $_.InnerText.Trim() } | Where-Object { $_ })
        $binaryCopyright = @()
        if (-not $packageCopyright) {
            $binaryCopyright = @($Files | Where-Object { $_ -match '\.(dll|exe)$' } | ForEach-Object {
                [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $PackageRoot $_)).LegalCopyright
            } | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Sort-Object -Unique -CaseSensitive)
        }
        $sources = @()
        # Third-party notices that a reviewed source license names because the
        # restored package itself carries none (ModelContextProtocol.Core).
        $sourceNotices = @()
        $includedSources = $null
        switch ($license.GetAttribute('type')) {
            'file' {
                $declaredFile = $archive.GetEntry($declaration.Replace('\', '/'))
                if (-not $declaredFile) { throw "Declared license '$declaration' is missing from $Identity." }
                $primary = Add-PackageText $PackageRoot (Read-PackageText $declaredFile) $SharedPrefix
                $declaration = "file: $declaration"
            }
            'expression' {
                $review = $evidence.sourceLicenses[$Identity]
                if ($review) {
                    if ($declaration -cne $review.expression -or $sourceUrl -cne $review.repository -or $commit -cne $review.commit) {
                        throw "Reviewed license provenance differs from the resolved nuspec for $Identity."
                    }
                    $primary = Add-ReviewedText $PackageRoot $review.text $SharedPrefix
                    $sources += $evidence.texts[$review.text].url
                    $noticePaths = @{}
                    foreach ($noticeName in @($review['notices'] ?? @())) {
                        if (-not $evidence.texts.ContainsKey($noticeName)) {
                            throw "Reviewed notice '$noticeName' named for $Identity has no reviewed text."
                        }
                        $noticePaths[$noticeName] = Add-ReviewedText $PackageRoot $noticeName $SharedPrefix
                        $sourceNotices += $noticePaths[$noticeName]
                        $sources += $evidence.texts[$noticeName].url
                    }
                    # Code from another project compiled into this package's assembly,
                    # and the reviewed notice of this package that credits it.
                    if ($review['includedSources']) {
                        $includedSources = @($review.includedSources | ForEach-Object {
                            if (-not $noticePaths.ContainsKey([string]$_['attributedBy'])) {
                                throw "Included source in $Identity is attributed by '$($_['attributedBy'])', which is not one of its reviewed notices."
                            }
                            [ordered]@{
                                namespace = $_['namespace']
                                origin = $_['origin']
                                license = $_['license']
                                noticeFile = $noticePaths[[string]$_['attributedBy']]
                            }
                        })
                    }
                }
                elseif ($declaration -cin @('Apache-2.0', 'MIT')) {
                    $primary = $null
                    $hash = if ($declaration -ceq 'MIT') { $evidence.texts['.NET Foundation MIT'].sha256 } else { $evidence.projectApacheSha256 }
                    foreach ($entry in $licenseEntries | Where-Object { $_.FullName -notmatch '[/\\]' }) {
                        $text = Read-PackageText $entry
                        if ((Get-PackageTextHash $text) -ceq $hash) {
                            $primary = Add-PackageText $PackageRoot $text $SharedPrefix
                            break
                        }
                    }
                    if (-not $primary -and $declaration -ceq 'Apache-2.0' -and $sourceUrl) {
                        $review = $evidence.apacheSources[$sourceUrl]
                        if ($review -and $commit -ceq $review.commit) {
                            $primary = "${SharedPrefix}LICENSE.txt"
                            $sources += "$($sourceUrl -creplace '\.git$')/blob/$commit/LICENSE"
                        }
                    }
                }
                else { $primary = $null }
                if (-not $primary) {
                    throw "No committed license text for '$declaration' required by $Identity. Review the resolved package before packaging."
                }
            }
            default { throw "Unrecognized license metadata for $Identity. Review the resolved package before packaging." }
        }
        $licenseFiles = @($primary) + @($licenseEntries | ForEach-Object { Add-PackageText $PackageRoot (Read-PackageText $_) $SharedPrefix })
        $noticeFiles = @($sourceNotices) + @($noticeEntries | ForEach-Object { Add-PackageText $PackageRoot (Read-PackageText $_) $SharedPrefix })
        if ($id -ieq 'Microsoft.WindowsDesktop.App.Runtime.win-x64') {
            foreach ($framework in 'wpf', 'winforms') {
                $noticeFiles += Add-ReviewedText $PackageRoot $framework $SharedPrefix
                $sources += $evidence.texts[$framework].url
            }
        }
        if ($id -iin @('Grpc.Net.Client', 'Grpc.AspNetCore.Server')) {
            if ($sourceUrl -cne $evidence.grpcShared.repository -or $commit -cne $evidence.grpcShared.commit) {
                throw "Unreviewed shared-code license provenance for $Identity. Review NonCapturingTimer and other bundled sources."
            }
            $licenseFiles += Add-ReviewedText $PackageRoot '.NET Foundation MIT' $SharedPrefix
            $sources += $evidence.grpcShared.url
        }
        $perFile = [ordered]@{}
        if ($runtimeReview -and -not $AppHost) {
            foreach ($path in $Files) {
                $nativeName = $Native[$path]
                if (-not $nativeName -and $path -match '\.(dll|exe)$') {
                    try { [void][Reflection.AssemblyName]::GetAssemblyName((Join-Path $PackageRoot $path)) }
                    catch [BadImageFormatException] { $nativeName = [IO.Path]::GetFileName($path) }
                }
                if (-not $nativeName) { continue }
                $terms = @($runtimeReview.Keys | Where-Object { $nativeName -iin $runtimeReview[$_] })
                if ($terms.Count -ne 1) { throw "Unreviewed native runtime file '$path' ($nativeName) in $Identity." }
                if ($terms[0] -ceq 'MIT') { continue }
                $textPath = Add-ReviewedText $PackageRoot $terms[0] $SharedPrefix
                $licenseFiles += $textPath
                $perFile[$path] = [ordered]@{ license = $terms[0]; licenseFile = $textPath; source = $evidence.texts[$terms[0]].url }
            }
            # Every shipped file of a reviewed pack is the file in the reviewed archive, so
            # an extracted copy that drifted from its archive cannot ship.
            foreach ($path in $Files) {
                $entry = if ($Origins[$path]) {
                    $archive.GetEntry([IO.Path]::GetRelativePath($Directory, $Origins[$path]).Replace('\', '/'))
                }
                if (-not $entry) { throw "Published runtime file '$path' has no entry in the restored archive for $Identity." }
                $stream = $entry.Open()
                try { $entryHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) }
                finally { $stream.Dispose() }
                if ($entryHash -ine (Get-FileHash -LiteralPath (Join-Path $PackageRoot $path)).Hash) {
                    throw "Published runtime file '$path' differs from its entry in the restored archive for $Identity."
                }
            }
        }
        $row = [ordered]@{
            component = $Identity
            declaredLicense = $declaration
            declaredLicenseFile = $primary
            packageCopyright = $packageCopyright
            binaryCopyright = $binaryCopyright
            licenseFiles = @($licenseFiles | Sort-Object -Unique -CaseSensitive)
            noticeFiles = @($noticeFiles | Sort-Object -Unique -CaseSensitive)
            files = $Files
        }
        if (-not $packageCopyright) { $row['attribution'] = 'No copyright attribution in the NuGet declaration.' }
        if ($sources) { $row['reviewedSources'] = $sources }
        if ($includedSources) { $row['includedSources'] = $includedSources }
        if ($perFile.Count) { $row['perFileLicenses'] = $perFile }
        $row
    }
    finally { $archive.Dispose() }
}

function Get-ComponentNoticeRows {
    param([string]$PackageRoot, $Components, [string]$SharedPrefix = '')

    # One index row for each third-party component that Get-PublishedComponents found, in a
    # fixed order, after its restored archive and its shipped files passed their comparisons.
    foreach ($key in ($Components.Keys | Sort-Object -CaseSensitive -Culture 'en-US')) {
        $component = $Components[$key]
        $files = @($component.Files | Sort-Object -CaseSensitive -Culture 'en-US')
        if ($key -like 'Microsoft.NETCore.App.Host.win-x64/*' -and -not (Get-ChildItem -LiteralPath $component.Directory -Filter '*.nupkg' -File)) {
            $version = $key.Split('/')[1]
            $runtimeKey = "Microsoft.NETCore.App.Runtime.win-x64/$version"
            if (-not $Components.ContainsKey($runtimeKey)) { throw "No matching .NET runtime pack for SDK apphost $key." }
            $row = Get-RestoredPackageNotices $PackageRoot $runtimeKey $Components[$runtimeKey].Directory $files -AppHost -SharedPrefix $SharedPrefix
            $row.component = $key
            $row['textSource'] = $runtimeKey
        }
        else { $row = Get-RestoredPackageNotices $PackageRoot $key $component.Directory $files $component.Native $component.Origins -ContentHash $component.ContentHash -SharedPrefix $SharedPrefix }
        if ($key -like 'Microsoft.NETCore.App.Host.win-x64/*') { Assert-ReviewedAppHost $PackageRoot $key $files $component.Origins }
        $row
    }
}

function Write-WindowsPackageNotices {
    param([string]$PackageRoot, [string]$TargetDirectory, $Publishes)

    $root = Join-Path $PackageRoot 'licenses'
    [void][IO.Directory]::CreateDirectory((Join-Path $root 'texts'))
    if ((Get-FileHash -LiteralPath (Join-Path $PackageRoot 'LICENSE.txt')).Hash -ine $evidence.projectApacheSha256) {
        throw 'Root Apache-2.0 text differs from its reviewed digest.'
    }
    $owners = @{}
    $components = Get-PublishedComponents $Publishes $TargetDirectory $owners
    $index = @(Get-ComponentNoticeRows $PackageRoot $components)
    $assets = Join-Path $TargetDirectory 'src/Briosa.ControlCenter/Assets'
    $brand = Join-Path $assets 'Brand'
    $metadataDirectory = Join-Path $PackageRoot 'metadata/desktop-brand'
    foreach ($pair in @(@('Brand/provenance.json', 'provenance.json'), @('AppIcon/derivation.json', 'icon-derivation.json'))) {
        if ((Get-FileHash -LiteralPath (Join-Path $metadataDirectory $pair[1])).Hash -ine
            (Get-FileHash -LiteralPath (Join-Path $assets $pair[0])).Hash) {
            throw "Packaged brand metadata differs from its committed record: $($pair[1])."
        }
    }
    $brandProvenance = Get-Content -LiteralPath (Join-Path $brand 'provenance.json') -Raw | ConvertFrom-Json
    $icon = Get-Content -LiteralPath (Join-Path $assets 'AppIcon/derivation.json') -Raw | ConvertFrom-Json
    if ($icon.source -cne $evidence.icon.source -or $icon.commit -cne $evidence.icon.commit -or
        $evidence.icon.licenseSha256 -cne $evidence.projectApacheSha256 -or
        (Get-FileHash -LiteralPath (Join-Path $assets 'AppIcon/briosa.ico')).Hash -ine $icon.sha256) {
        throw 'The desktop icon differs from its reviewed derivation or license source.'
    }
    $embedded = @{ 'assets/appicon/briosa.ico' = $icon.sha256 }
    foreach ($asset in $brandProvenance.assets) {
        if ((Get-FileHash -LiteralPath (Join-Path $brand $asset.path)).Hash -ine $asset.sha256) {
            throw "Desktop brand asset '$($asset.path)' differs from its reviewed digest."
        }
        if ($asset.path -match '\.(svg|ttf)$') { $embedded["assets/brand/$($asset.path.ToLowerInvariant())"] = $asset.sha256 }
    }
    foreach ($publish in $Publishes | Where-Object { $_.Receipt.Properties.TargetName -cin @('Briosa.ControlCenter', 'Briosa.ControlCenter.App') }) {
        $properties = $publish.Receipt.Properties
        $iconPath = [IO.Path]::GetFullPath($properties.ApplicationIcon, (Split-Path -Parent $properties.MSBuildProjectFullPath))
        if ($iconPath -ine (Join-Path $assets 'AppIcon/briosa.ico')) {
            throw "Unexpected ApplicationIcon for '$($properties.TargetName)'. Review its derivation before packaging."
        }
    }
    Assert-BrandResourceHash (Join-Path $PackageRoot 'desktop/Briosa.ControlCenter.App.dll') $embedded
    $brandLicense = (Get-Content -LiteralPath (Join-Path $brand 'LICENSE') -Raw).Replace("`r`n", "`n")
    if ($brandLicense -cne (Get-Content -LiteralPath (Join-Path $PackageRoot 'LICENSE.txt') -Raw)) {
        throw 'The brand license differs from the root license. Review the pinned brand assets before packaging.'
    }
    foreach ($file in 'fonts/Inter-OFL.txt', 'fonts/Saira-OFL.txt', 'THIRD-PARTY-NOTICES.md') {
        $destination = Join-Path $root 'desktop-brand' $file
        [void][IO.Directory]::CreateDirectory((Split-Path -Parent $destination))
        Copy-Item -LiteralPath (Join-Path $brand $file) -Destination $destination
    }
    $index += [ordered]@{
        component = $brandProvenance.source
        sourceCommit = $brandProvenance.commit
        declaredLicense = 'Apache-2.0 for artwork; OFL-1.1 for Inter and Saira'
        licenseFiles = @('LICENSE.txt', 'licenses/desktop-brand/fonts/Inter-OFL.txt', 'licenses/desktop-brand/fonts/Saira-OFL.txt')
        noticeFiles = @('licenses/desktop-brand/THIRD-PARTY-NOTICES.md')
        embeddedIn = @('desktop/Briosa.ControlCenter.App.dll')
    }
    $index += [ordered]@{
        component = $icon.source
        sourceCommit = $icon.commit
        declaredLicense = 'Apache-2.0'
        licenseFiles = @('LICENSE.txt')
        noticeFiles = @()
        reviewedSources = @($evidence.icon.licenseUrl)
        derivation = 'metadata/desktop-brand/icon-derivation.json'
        embeddedIn = @('Briosa.ControlCenter.dll', 'Briosa.ControlCenter.exe', 'desktop/Briosa.ControlCenter.App.exe', 'desktop/Briosa.ControlCenter.App.dll')
    }
    $document = [ordered]@{ schemaVersion = 2; components = $index }
    $indexText = ($document | ConvertTo-Json -Depth 12).Replace("`r`n", "`n") + "`n"
    [IO.File]::WriteAllText((Join-Path $root 'index.json'), $indexText)
    [IO.File]::WriteAllText((Join-Path $root 'README.md'), @'
# Third-party licenses and notices

`index.json` lists the components and versions shipped in this archive, their
license declarations, available copyright attributions, license and notice
texts, and published files. Paths in the index are relative to the archive's
product directory. Identical texts are shared by all applicable components.
The root `LICENSE.txt` is also the Apache 2.0 text where referenced.
For Microsoft runtime packs, `declaredLicense` describes NuGet metadata only.
The entries under `perFileLicenses` give the terms for those specific paths
instead of the pack's MIT declaration.

## Microsoft components

This archive includes files from Microsoft's .NET runtime. Most are under the
MIT license. The files listed under `perFileLicenses` in `index.json` are not:
Microsoft licenses them under the .NET Library License or the Windows SDK
License, and both texts are in this archive. Those files are not covered by
Briosa's Apache-2.0 license. By using or redistributing them, you agree to
Microsoft's terms for those files. They are included for use with Briosa and
must not be distributed on their own.
'@.Replace("`r`n", "`n") + "`n")
    @{
        IndexText = $indexText
        PayloadPaths = @($owners.Keys)
        TextPaths = @($index | ForEach-Object { $_.licenseFiles + $_.noticeFiles } | Sort-Object -Unique)
    }
}

function Get-WindowsPackageNoticeExpectation {
    param([string]$PackageRoot, $Notice)

    $files = @{}
    # First-party files outside every publish receipt. The descriptor set is built
    # from the Apache-2.0 proto sources.
    $packageMetadata = @('CONTROL-CENTER.md', 'descriptor/briosa.protoset', 'files.sha256', 'HEALTH-AND-DISCOVERY.md',
        'LICENSE.txt', 'manifest.json', 'README.md', 'licenses/README.md', 'metadata/interop-provenance.json',
        'metadata/desktop-brand/icon-derivation.json', 'metadata/desktop-brand/provenance.json')
    foreach ($path in $Notice.PayloadPaths + $Notice.TextPaths + $packageMetadata | Sort-Object -Unique) {
        $files[$path] = (Get-FileHash -LiteralPath (Join-Path $PackageRoot $path)).Hash
    }
    @{ Files = $files; IndexText = $Notice.IndexText }
}

function Assert-WindowsPackageNotices {
    param(
        [Parameter(Mandatory)][string]$PackageRoot,
        [Parameter(Mandatory)]$Expected,
        [switch]$Quiet
    )

    $indexPath = Join-Path $PackageRoot 'licenses/index.json'
    if (-not [IO.File]::Exists($indexPath) -or [IO.File]::ReadAllText($indexPath) -cne $Expected.IndexText) {
        throw 'Notice index differs from the owners, paths, and required texts resolved by the independent publish.'
    }
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($file in Get-ChildItem -LiteralPath $PackageRoot -File -Recurse) {
        $path = [IO.Path]::GetRelativePath($PackageRoot, $file.FullName).Replace('\', '/')
        if ($path -ceq 'licenses/index.json') { continue }
        if (-not $Expected.Files.ContainsKey($path) -or -not $seen.Add($path)) {
            throw "Packaged file inventory differs: unexpected '$path'."
        }
        $actualHash = (Get-FileHash -LiteralPath $file.FullName).Hash
        if ($path -cmatch '^licenses/texts/([0-9a-f]{64})\.txt$' -and $actualHash -ine $Matches[1]) {
            throw "Packaged rights text differs from its content-addressed name: '$path'."
        }
        if ($actualHash -cne $Expected.Files[$path]) {
            throw "Packaged file digest differs from its independently assembled source: '$path'."
        }
    }
    foreach ($path in $Expected.Files.Keys) {
        if (-not $seen.Contains($path)) { throw "Packaged file inventory differs: missing '$path'." }
    }
    Assert-MicrosoftComponentsGuide (Join-Path $PackageRoot 'licenses/README.md')
    if (-not $Quiet) { Write-Host 'Verified third-party owners, packaged files and rights texts against the independent publish.' }
}

function Assert-MicrosoftComponentsGuide {
    param([string]$GuidePath)

    # The statement that a package makes about the Microsoft files under other terms than
    # MIT. A guide without its section, or without one of these sentences, stops the build.
    $guide = [IO.File]::ReadAllText($GuidePath)
    $section = [regex]::Match($guide, '(?ms)^## Microsoft components\r?\n(?<body>.*?)(?=^#{1,2} |\z)')
    $body = $section.Groups['body'].Value -replace '\s+', ' '
    foreach ($sentence in @(
        "Those files are not covered by Briosa's Apache-2.0 license.",
        "By using or redistributing them, you agree to Microsoft's terms for those files.",
        'They are included for use with Briosa and must not be distributed on their own.')) {
        if (-not $body.Contains($sentence)) {
            throw 'Packaged notice guide lacks the Microsoft components section or its required terms.'
        }
    }
}

function Write-ConformanceWorkerNotices {
    param([string]$PackageRoot, [string]$TargetDirectory, $Publish)

    # The notice index of the fake worker in a client conformance package: licenses/index.json
    # at the package root. Every file that the fake worker's publish wrote is owned by one
    # row, found from that file's own publish record as for a Windows package: a restored
    # pack, the apphost, or a product output. A file of the same name in the nested server
    # package says nothing about it: the server takes System.Diagnostics.DiagnosticSource.dll
    # from a NuGet package, the fake worker from the .NET runtime pack. The nested server
    # package is left as it is. Its LICENSE.txt and licenses/texts supply every text they
    # already hold, so the archive stores each text once.
    $shared = 'server/'
    if ($Publish.Prefix -cne 'fake-worker/') { throw "The fake worker's publish must have the prefix 'fake-worker/', its folder in the conformance package." }
    if ((Get-FileHash -LiteralPath (Join-Path $PackageRoot "${shared}LICENSE.txt")).Hash -ine $evidence.projectApacheSha256) {
        throw 'The Apache-2.0 text of the nested server package differs from its reviewed digest.'
    }
    $owners = @{}
    $components = Get-PublishedComponents @($Publish) $TargetDirectory $owners
    $rows = @(Get-ComponentNoticeRows $PackageRoot $components $shared)
    $index = @([ordered]@{
        component = 'Briosa'
        declaredLicense = 'Apache-2.0'
        licenseFiles = @("${shared}LICENSE.txt")
        noticeFiles = @()
        files = @($owners.Keys | Where-Object { $owners[$_] -ceq 'Briosa' } | Sort-Object -CaseSensitive -Culture 'en-US')
    }) + $rows
    $document = [ordered]@{ schemaVersion = 1; scope = $Publish.Prefix; components = $index }
    $indexText = ($document | ConvertTo-Json -Depth 12).Replace("`r`n", "`n") + "`n"
    $root = Join-Path $PackageRoot 'licenses'
    [void][IO.Directory]::CreateDirectory($root)
    [IO.File]::WriteAllText((Join-Path $root 'index.json'), $indexText)
    [IO.File]::WriteAllText((Join-Path $root 'README.md'), @'
# Licenses and notices of the fake worker

`index.json` lists every file under `fake-worker/` in this archive with the
component it comes from, that component's license declaration, available
copyright attributions, and its license and notice texts. Paths in the index
are relative to the archive's product directory. A text that the server
package in `server/` already holds is referenced there and not stored twice:
`server/LICENSE.txt` is the Apache 2.0 text, and the other texts are under
`server/licenses/texts/`. `server/licenses/index.json` lists the files under
`server/` in the same way.
For the Microsoft runtime pack, `declaredLicense` describes NuGet metadata
only. The entries under `perFileLicenses` give the terms for those specific
paths instead of the pack's MIT declaration.

## Microsoft components

The fake worker includes files from Microsoft's .NET runtime. Most are under
the MIT license. The files listed under `perFileLicenses` in `index.json` are
not: Microsoft licenses them under the terms that each entry names, and that
text is in this archive. Those files are not covered by
Briosa's Apache-2.0 license. By using or redistributing them, you agree to
Microsoft's terms for those files. They are included for use with Briosa and
must not be distributed on their own.
'@.Replace("`r`n", "`n") + "`n")
    @{
        IndexText = $indexText
        PayloadPaths = @($owners.Keys)
        TextPaths = @($index | ForEach-Object { $_.licenseFiles + $_.noticeFiles } | Sort-Object -Unique)
    }
}

function Get-ConformancePackageNoticeExpectation {
    param([string]$PackageRoot, $Notice,
        # The files that the package script itself wrote from this repository's sources.
        [string[]]$FirstPartyFiles)

    # Every file of the package with the reason it is there: a fake worker file that the
    # index owns, a text the index names, one of the script's own files, or a file of the
    # nested server package. The last are taken with the digests in that package's own
    # files.sha256, so the server package in a conformance package is the one that was built.
    $files = @{}
    foreach ($path in $Notice.PayloadPaths + $Notice.TextPaths + $FirstPartyFiles + 'licenses/README.md' + 'server/files.sha256' | Sort-Object -Unique) {
        $files[$path] = (Get-FileHash -LiteralPath (Join-Path $PackageRoot $path)).Hash
    }
    foreach ($line in Get-Content -LiteralPath (Join-Path $PackageRoot 'server/files.sha256')) {
        if ($line -cnotmatch '\A(?<digest>[0-9A-Fa-f]{64})  (?<path>.+)\z') { throw "Malformed entry in the nested server package's files.sha256." }
        $path = "server/$($Matches['path'])"
        $digest = $Matches['digest'].ToUpperInvariant()
        if ($files.ContainsKey($path) -and $files[$path] -cne $digest) {
            throw "The nested server package's files.sha256 and the conformance package disagree on '$path'."
        }
        $files[$path] = $digest
    }
    @{ Files = $files; IndexText = $Notice.IndexText }
}

function Assert-ConformancePackageNotices {
    param(
        [Parameter(Mandatory)][string]$PackageRoot,
        [Parameter(Mandatory)]$Expected,
        [switch]$Quiet
    )

    $indexPath = Join-Path $PackageRoot 'licenses/index.json'
    if (-not [IO.File]::Exists($indexPath) -or [IO.File]::ReadAllText($indexPath) -cne $Expected.IndexText) {
        throw 'Fake worker notice index differs from the owners, paths, and required texts resolved by the independent publish.'
    }
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    # Hidden and system files count: a file that no owner accounts for must not ship unseen.
    foreach ($file in Get-ChildItem -LiteralPath $PackageRoot -File -Recurse -Force) {
        $path = [IO.Path]::GetRelativePath($PackageRoot, $file.FullName).Replace('\', '/')
        if ($path -ceq 'licenses/index.json') { continue }
        if (-not $Expected.Files.ContainsKey($path) -or -not $seen.Add($path)) {
            throw "Conformance package inventory differs: unexpected '$path'."
        }
        $actualHash = (Get-FileHash -LiteralPath $file.FullName).Hash
        if ($path -cmatch '\A(?:server/)?licenses/texts/([0-9a-f]{64})\.txt\z' -and $actualHash -ine $Matches[1]) {
            throw "Packaged rights text differs from its content-addressed name: '$path'."
        }
        if ($actualHash -cne $Expected.Files[$path]) {
            throw "Conformance package file digest differs from its independently assembled source: '$path'."
        }
    }
    foreach ($path in $Expected.Files.Keys) {
        if (-not $seen.Contains($path)) { throw "Conformance package inventory differs: missing '$path'." }
    }
    Assert-MicrosoftComponentsGuide (Join-Path $PackageRoot 'licenses/README.md')
    if (-not $Quiet) { Write-Host "Verified the fake worker's owners, the packaged files and the rights texts against the independent publish." }
}

Export-ModuleMember -Function Write-WindowsPackageNotices, Get-WindowsPackageNoticeExpectation, Assert-WindowsPackageNotices,
    Write-ConformanceWorkerNotices, Get-ConformancePackageNoticeExpectation, Assert-ConformancePackageNotices
