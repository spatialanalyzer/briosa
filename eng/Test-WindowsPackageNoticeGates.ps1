param(
    [Parameter(Mandatory)][string]$PackageRoot,
    [Parameter(Mandatory)][string]$TargetDirectory,
    [Parameter(Mandatory)]$Expected,
    # Whether the package ships the Briosa CLI and its two third-party packages (#445).
    # The caller states it; the index must agree.
    [switch]$ExpectCli
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$module = Get-Module WindowsPackageNotices
$failures = [Collections.Generic.List[string]]::new()

function Assert-Rejected($Name, $Pattern, [scriptblock]$Action) {
    try { & $Action | Out-Null }
    catch {
        if ($_.Exception.Message -notlike $Pattern) { throw }
        Write-Host "Notice regression rejected: $Name"
        return
    }
    $failures.Add($Name)
    Write-Host "Notice regression accepted unexpectedly: $Name"
}

function New-FixturePackage($Identity, $Declaration, $Files, $Repository = '', $Suffix = '') {
    $id, $version = $Identity.Split('/')
    $path = Join-Path $fixture "$($Identity.Replace('/', '-'))$Suffix"
    [void][IO.Directory]::CreateDirectory($path)
    $archive = [IO.Compression.ZipFile]::Open((Join-Path $path "$id.$version.nupkg".ToLowerInvariant()), 'Create')
    try {
        $entries = @{ "$id.nuspec" = "<package><metadata><id>$id</id><version>$version</version>$Declaration$Repository</metadata></package>" }
        foreach ($file in $Files.Keys) { $entries[$file] = $Files[$file] }
        foreach ($entry in $entries.GetEnumerator()) {
            $writer = [IO.StreamWriter]::new($archive.CreateEntry($entry.Key).Open())
            try { $writer.Write($entry.Value) } finally { $writer.Dispose() }
        }
    }
    finally { $archive.Dispose() }
    $path
}

function Get-ArchiveSha512([string]$Identity, [string]$Directory) {
    # NuGet's content hash of an unsigned archive is the SHA-512 of the file in Base64. The
    # fixture packages are unsigned, so this is the value a lock file would hold for one,
    # stated here without the module's own computation.
    $id, $version = $Identity.Split('/')
    $archive = Join-Path $Directory "$id.$version.nupkg".ToLowerInvariant()
    [Convert]::ToBase64String([Security.Cryptography.SHA512]::HashData([IO.File]::ReadAllBytes($archive)))
}

function Get-FixtureRow([string]$Identity, [string]$Directory, [string[]]$Files = @(), $ContentHash, [string]$Root = $fixture) {
    # The index row of an ordinary package under the content hash of its locked restore. For
    # a fixture package that is, unless a case states another, the hash of the archive.
    if ($null -eq $ContentHash) { $ContentHash = Get-ArchiveSha512 $Identity $Directory }
    & $module { Get-RestoredPackageNotices $args[0] $args[1] $args[2] $args[3] -ContentHash $args[4] } $Root $Identity $Directory $Files $ContentHash
}

function New-LockedPublish([string]$Name, [string]$PackageVersion, $Frameworks) {
    # A publish record of a project that ships NoticeGate.Locked.dll from the fixture package
    # NoticeGate.Locked, and beside that project a packages.lock.json with the given
    # dependency sections: framework, then package id, then its entry.
    $project = Join-Path $fixture "locked/$Name"
    $output = Join-Path $project 'publish'
    $package = Join-Path $fixture "locked/packages/noticegate.locked/$PackageVersion"
    foreach ($directory in $output, (Join-Path $package 'lib')) { [void][IO.Directory]::CreateDirectory($directory) }
    $source = Join-Path $package 'lib/NoticeGate.Locked.dll'
    [IO.File]::WriteAllText($source, 'The bytes of a shipped package file.')
    Copy-Item -LiteralPath $source -Destination $output
    [IO.File]::WriteAllText((Join-Path $project 'packages.lock.json'),
        (@{ version = 2; dependencies = $Frameworks } | ConvertTo-Json -Depth 5))
    $assets = Join-Path $project 'project.assets.json'
    [IO.File]::WriteAllText($assets, (@{ packageFolders = @{ (Join-Path $fixture 'locked/packages') = @{} } } | ConvertTo-Json))
    @{
        Prefix = ''; Output = $output
        Receipt = @{
            Properties = @{ ProjectAssetsFile = $assets; AppHostSourcePath = (Join-Path $fixture $native); TargetName = $Name
                MSBuildProjectFullPath = (Join-Path $project "$Name.csproj"); StaticWebAssetEndpointsPublishManifestPath = '' }
            Items = @{
                ResolvedAppHostPack = @(@{ Path = (Join-Path $fixture $native); PackageDirectory = $appHost })
                ResolvedFileToPublish = @(@{ RelativePath = 'NoticeGate.Locked.dll'; FullPath = $source
                        NuGetPackageId = 'NoticeGate.Locked'; NuGetPackageVersion = $PackageVersion })
            }
        }
    }
}

# The attribution reviewed for the CLI's third-party packages (#445), held here apart from
# eng/licenses/reviewed-windows-evidence.json, so that evidence naming another validly
# hashed text, or a later version, cannot pass without a review of this gate as well.
$cliAttribution = [ordered]@{
    'ModelContextProtocol.Core/2.4.0' = @{
        DeclaredLicense = 'Apache-2.0'
        # The SHA-256 of each normalized text, as the package stores it: the whole reviewed
        # text, not only the lines checked below.
        LicenseSha256 = '7c6a686d2b34b86ad8c726e0ac4d76903b525f251d73e617f8db3879fa8f11fc'
        NoticeSha256 = '2f7f668d285953d085a0050b6350358ef490300298f2d712fdcdd0438d53a751'
        PackageCopyright = "$([char]0xA9) Model Context Protocol a Series of LF Projects, LLC."
        Files = @('ModelContextProtocol.Core.dll')
        License = @(
            'The MCP project is undergoing a licensing transition from the MIT License to the Apache License, Version 2.0 ("Apache-2.0").',
            'Apache License',
            'Copyright (c) 2024-2026 Model Context Protocol a Series of LF Projects, LLC.',
            'Creative Commons Attribution 4.0 International (CC-BY-4.0)')
        Notices = @(
            'License notice for mcpdotnet',
            'Copyright (c) 2024 Peder Holdgaard Pedersen',
            'License notice for Polyfills',
            'Copyright (c) .NET Foundation and Contributors',
            'License notice for URI Template Tests',
            'Copyright 2011- The Authors')
        # ModelContextProtocol.Core.dll compiles in dotnet/runtime's server-sent events sources.
        IncludedSources = @('System.Net.ServerSentEvents https://github.com/dotnet/runtime MIT')
    }
    'Microsoft.Extensions.AI.Abstractions/10.11.0' = @{
        DeclaredLicense = 'MIT'
        LicenseSha256 = '47f0ad8ba753eae5de6178291cd8f38bbb42d2368b177f8e11714ad17c701275'
        NoticeSha256 = $null
        PackageCopyright = "$([char]0xA9) Microsoft Corporation. All rights reserved."
        Files = @('Microsoft.Extensions.AI.Abstractions.dll')
        License = @(
            'The MIT License (MIT)',
            'Copyright (c) .NET Foundation. All rights reserved.',
            'Permission is hereby granted, free of charge, to any person obtaining a copy')
        Notices = @()
        IncludedSources = @()
    }
}

function Assert-CliAttribution($Identity, $Row, [string]$Root) {
    # One index row against the reviewed attribution: declaration, copyright, files, and
    # every reviewed line in exactly one license text and at most one notice text.
    $review = $cliAttribution[$Identity]
    $problems = [Collections.Generic.List[string]]::new()
    if ($Row['declaredLicense'] -cne $review.DeclaredLicense) { $problems.Add('declared license') }
    if ((@($Row['packageCopyright']) -join '|') -cne $review.PackageCopyright) { $problems.Add('copyright') }
    if ($null -ne $Row['files'] -and (@($Row['files']) -join '|') -cne ($review.Files -join '|')) { $problems.Add('files') }
    $licenses = @($Row['licenseFiles'])
    $notices = @($Row['noticeFiles'])
    if ($licenses.Count -ne 1) { $problems.Add('license text count') }
    foreach ($pair in @(@($licenses, $review.LicenseSha256), @($notices, $review.NoticeSha256))) {
        foreach ($path in @($pair[0])) {
            $digest = (Get-FileHash -LiteralPath (Join-Path $Root $path) -Algorithm SHA256).Hash.ToLowerInvariant()
            if ($null -eq $pair[1] -or $path -cne "licenses/texts/$($pair[1]).txt" -or $digest -cne $pair[1]) {
                $problems.Add("text '$path' is not the reviewed text")
            }
        }
    }
    if ($notices.Count -ne [Math]::Min(1, $review.Notices.Count)) { $problems.Add('notice text count') }
    foreach ($pair in @(@($licenses, $review.License), @($notices, $review.Notices))) {
        $text = (@($pair[0]) | ForEach-Object { [IO.File]::ReadAllText((Join-Path $Root $_)) }) -join "`n"
        foreach ($line in $pair[1]) {
            if (-not $text.Contains($line, [StringComparison]::Ordinal)) { $problems.Add("text lacks '$line'") }
        }
    }
    $included = @(@($Row['includedSources']) | Where-Object { $_ } | ForEach-Object {
        if ($_['noticeFile'] -cnotin $notices) { $problems.Add('included source credited by another text') }
        "$($_['namespace']) $($_['origin']) $($_['license'])"
    })
    if (($included -join '|') -cne ($review.IncludedSources -join '|')) { $problems.Add('included sources') }
    if ($problems.Count) { throw "Reviewed attribution differs for ${Identity}: $($problems -join '; ')." }
}

function Invoke-WithEvidence([scriptblock]$Change, [object[]]$ChangeArguments, [scriptblock]$Action) {
    # Runs Action while the notices module reads evidence that Change, run in the module
    # with ChangeArguments, altered; then restores the reviewed evidence.
    $saved = & $module { $evidence | ConvertTo-Json -Depth 20 }
    try {
        & $module $Change @ChangeArguments
        & $Action
    }
    finally {
        & $module { param($Json) $script:evidence = $Json | ConvertFrom-Json -AsHashtable } $saved
    }
}

function Get-TextDigest([string]$Text) {
    # The digest of a text as the package stores it.
    & $module { Get-PackageTextHash $args[0] } $Text
}

function Invoke-WithFixturePack([string]$Identity, [string]$Directory, [scriptblock]$Action, $Licenses, $Notices) {
    # Runs Action while the evidence names the fixture pack in Directory as the reviewed
    # archive of its runtime pack. A fixture is not the archive that the committed evidence
    # reviews, so without this a control stops at the archive digest, before the gate it
    # exercises. Licenses and Notices, when given, replace the reviewed texts of the pack:
    # entry name and digest.
    $id, $version = $Identity.Split('/')
    $digest = (Get-FileHash -LiteralPath (Join-Path $Directory "$id.$version.nupkg".ToLowerInvariant())).Hash.ToLowerInvariant()
    Invoke-WithEvidence {
        $evidence.runtimePacks[$args[0]].archiveSha256 = $args[1]
        if ($null -ne $args[2]) { $evidence.runtimePacks[$args[0]].licenses = $args[2] }
        if ($null -ne $args[3]) { $evidence.runtimePacks[$args[0]].notices = $args[3] }
    } @($id, $digest, $Licenses, $Notices) $Action
}

function Assert-RuntimeRowTexts($Row, $Review, [string[]]$Supplements = @()) {
    # One runtime pack row of a package index against the reviewed texts of the pack: its
    # license among the row's license texts, and exactly its notices and the supplements.
    $licenses = @($Review.licenses.Values | ForEach-Object { "licenses/texts/$_.txt" })
    $notices = @(@($Review.notices.Values) + @($Supplements) | Where-Object { $_ } | ForEach-Object { "licenses/texts/$_.txt" } | Sort-Object)
    if (@($licenses | Where-Object { $_ -cnotin @($Row['licenseFiles']) }).Count -or
        (@($Row['noticeFiles'] | Sort-Object) -join '|') -cne ($notices -join '|')) {
        throw "Reviewed runtime pack texts differ for $($Row['component'])."
    }
}

function Assert-EvidenceDigests([string]$Json) {
    $record = $Json | ConvertFrom-Json -AsHashtable
    # These upstream digests cannot be recomputed from the packaged texts.
    foreach ($source in @($record.runtimeMap, $record.texts.wpf, $record.texts.winforms,
            $record.texts['.NET Library License'], $record.texts['Windows SDK License'])) {
        if (!$source.Contains('rawSha256')) { throw 'Missing runtime source digest rawSha256.' }
    }
    $digests = [Collections.Generic.List[object]]::new()
    foreach ($entry in @($record, $record.runtimeMap, $record.icon, $record.appHost) + $record.texts.Values +
            $record.apacheSources.Values + $record.runtimePacks.Values) {
        foreach ($key in $entry.Keys -like '*sha256') { $digests.Add(@($key, $entry[$key])) }
    }
    # The texts of each runtime pack: entry name and digest.
    foreach ($texts in $record.runtimePacks.Values | ForEach-Object { $_.licenses, $_.notices }) {
        foreach ($name in $texts.Keys) { $digests.Add(@($name, $texts[$name])) }
    }
    foreach ($digest in $digests) {
        if ($digest[1] -isnot [string] -or $digest[1] -cnotmatch '\A[0-9a-f]{64}\z') {
            throw "Evidence digest $($digest[0]) must be a whole SHA-256 in lowercase hex."
        }
    }
}

function Test-IndexMutation($Name, [scriptblock]$Mutate) {
    $index = [Text.Encoding]::UTF8.GetString($originalIndex) | ConvertFrom-Json -AsHashtable
    try {
        & $Mutate $index
        [IO.File]::WriteAllText($indexPath, (($index | ConvertTo-Json -Depth 20).Replace("`r`n", "`n") + "`n"))
        Assert-Rejected $Name 'Notice index differs*' {
            Assert-WindowsPackageNotices $PackageRoot $Expected
        }
    }
    finally { [IO.File]::WriteAllBytes($indexPath, $originalIndex) }
}

$fixtureBase = Join-Path $TargetDirectory 'artifacts'
$fixture = Join-Path $fixtureBase "notice-gates-$([guid]::NewGuid().ToString('N'))"
[void][IO.Directory]::CreateDirectory((Join-Path $fixture 'publish'))
[void][IO.Directory]::CreateDirectory((Join-Path $fixture 'licenses/texts'))
try {
    Copy-Item -LiteralPath (Join-Path $PackageRoot 'LICENSE.txt') -Destination $fixture
    $native = 'review-vendored-native.dll'
    Copy-Item -LiteralPath (Join-Path $PackageRoot 'hostfxr.dll') -Destination (Join-Path $fixture $native)
    Copy-Item -LiteralPath (Join-Path $fixture $native) -Destination (Join-Path $fixture 'publish')
    $assets = Join-Path $fixture 'project.assets.json'
    [IO.File]::WriteAllText($assets, '{"packageFolders":{}}')
    $evidenceJson = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'licenses/reviewed-windows-evidence.json') -Raw
    $evidence = $evidenceJson | ConvertFrom-Json
    $appHost = Join-Path $fixture "microsoft.netcore.app.host.win-x64/$($evidence.runtimeVersion)"
    $publish = @{
        Prefix = ''; Output = (Join-Path $fixture 'publish')
        Receipt = @{
            Properties = @{ ProjectAssetsFile = $assets; AppHostSourcePath = (Join-Path $fixture $native); TargetName = 'Briosa.ControlCenter'; StaticWebAssetEndpointsPublishManifestPath = '' }
            Items = @{
                ResolvedAppHostPack = @(@{ Path = (Join-Path $fixture $native); PackageDirectory = $appHost })
                ResolvedFileToPublish = @(@{ RelativePath = $native; FullPath = (Join-Path $fixture $native); CopyToPublishDirectory = 'Always' })
            }
        }
    }
    Assert-Rejected 'vendored native publish Content' 'Unclassified publish asset*' {
        & $module { Get-PublishedComponents @($args[0]) $args[1] } $publish $TargetDirectory
    }

    $identity = 'NoticeGate.Sample/1.0.0'
    $directory = New-FixturePackage $identity '<license type="expression">BSD-4-Clause</license>' @{
        'third_party/dependency/LICENSE.txt' = 'Unrelated terms for a different dependency.'
    }
    Assert-Rejected 'unsupported declaration with unrelated nested license' 'No committed license text*' {
        Get-FixtureRow $identity $directory
    }
    $otherContentHash = Get-ArchiveSha512 $identity $directory
    $identity = 'NoticeGate.File/1.0.0'
    $directory = New-FixturePackage $identity '<license type="file">terms/main.txt</license>' @{ 'terms/main.txt' = 'Declared license text.' }
    $control = Get-FixtureRow $identity $directory
    if ($control.licenseFiles.Count -ne 1) { throw 'The declared-file license control failed.' }
    # An ordinary package archive is compared with the content hash in the locked restore
    # before any of its texts is read (#635). The control above passed under the hash of
    # its own archive; without a hash, or under another package's, packaging stops.
    Assert-Rejected 'ordinary package without a content hash from the locked restore' 'No content hash for*in the locked restore*' {
        Get-FixtureRow $identity $directory @() ''
    }
    Assert-Rejected 'ordinary package archive under another content hash' 'Restored package archive*differs from the content hash in the locked restore*' {
        Get-FixtureRow $identity $directory @() $otherContentHash
    }
    # The hash comes from the packages.lock.json beside the project that publishes the file.
    $lockedIdentity = 'NoticeGate.Locked/1.0.0'
    $lockedHash = 'A' * 86 + '=='
    $lockedEntry = @{ type = 'Direct'; requested = '[1.0.0, )'; resolved = '1.0.0'; contentHash = $lockedHash }
    $lockedProject = @{ type = 'Project' }
    $getLocked = {
        param([object[]]$Publishes)
        & $module { Get-PublishedComponents $args[0] $args[1] } $Publishes $TargetDirectory
    }
    $locked = New-LockedPublish 'Briosa.Locked' '1.0.0' @{ 'net10.0' = @{ 'NoticeGate.Locked' = $lockedEntry; 'briosa.other' = $lockedProject }; 'net10.0/win-x64' = @{} }
    $control = & $getLocked @($locked)
    if ($control[$lockedIdentity].ContentHash -cne $lockedHash) { throw 'The locked content hash control failed.' }
    $unlisted = New-LockedPublish 'Briosa.Unlisted' '1.0.0' @{ 'net10.0' = @{ 'NoticeGate.Locked' = @{ type = 'Direct'; resolved = '2.0.0'; contentHash = $lockedHash } } }
    $unlistedDirectory = New-FixturePackage $lockedIdentity '<license type="file">terms/main.txt</license>' @{ 'terms/main.txt' = 'Declared license text.' }
    Assert-Rejected 'package version that its project lock file does not list' 'No content hash for*in the locked restore*' {
        $component = (& $getLocked @($unlisted))[$lockedIdentity]
        Get-FixtureRow $lockedIdentity $unlistedDirectory @() $component.ContentHash
    }
    $disagreeing = New-LockedPublish 'Briosa.Disagreeing' '1.0.0' @{ 'net10.0' = @{ 'NoticeGate.Locked' = @{ type = 'Direct'; resolved = '1.0.0'; contentHash = 'B' * 86 + '==' } } }
    Assert-Rejected 'project lock files that disagree on a content hash' 'The locked restores of the published projects disagree*' {
        & $getLocked @($locked, $disagreeing)
    }
    $twice = New-LockedPublish 'Briosa.Twice' '1.0.0' @{
        'net10.0' = @{ 'NoticeGate.Locked' = $lockedEntry }
        'net10.0/win-x64' = @{ 'noticegate.locked' = @{ type = 'Direct'; resolved = '1.0.0'; contentHash = 'B' * 86 + '==' } }
    }
    Assert-Rejected 'project lock file with two content hashes for one package' 'The locked restore*lists two content hashes*' {
        & $getLocked @($twice)
    }

    $identity = "Microsoft.WindowsDesktop.App.Runtime.win-x64/$($evidence.runtimeVersion)"
    $desktopFiles = @{
        'LICENSE.TXT' = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'licenses/dotnet-foundation-MIT.txt') -Raw
        'NOTICE.txt' = 'Unrelated notice, not the WPF or WinForms notice.'
    }
    $directory = New-FixturePackage $identity '<license type="expression">MIT</license>' $desktopFiles '<repository url="https://github.com/dotnet/dotnet" commit="0000000000000000000000000000000000000000"/>'
    # The desktop fixture packs are not the archive that the evidence reviews. Each control
    # that uses one names it in the evidence, with the two texts it carries, to reach its gate.
    $desktopLicenses = @{ 'LICENSE.TXT' = Get-TextDigest $desktopFiles['LICENSE.TXT'] }
    $desktopNotices = @{ 'NOTICE.txt' = Get-TextDigest $desktopFiles['NOTICE.txt'] }
    Assert-Rejected 'unreviewed desktop commit with unrelated notice' 'Unreviewed Windows Desktop runtime source*' {
        Invoke-WithFixturePack $identity $directory {
            & $module { Get-RestoredPackageNotices $args[0] $args[1] $args[2] @() } $fixture $identity $directory
        } $desktopLicenses $desktopNotices
    }
    $reviewedRepository = '<repository url="https://github.com/dotnet/dotnet" commit="' + $evidence.desktopSourceCommit + '"/>'
    $directory = New-FixturePackage $identity '<license type="expression">MIT</license>' $desktopFiles $reviewedRepository '-reviewed'
    $control = Invoke-WithFixturePack $identity $directory {
        & $module { Get-RestoredPackageNotices $args[0] $args[1] $args[2] @() } $fixture $identity $directory
    } $desktopLicenses $desktopNotices
    foreach ($framework in 'wpf', 'winforms') {
        if ("licenses/texts/$($evidence.texts.$framework.sha256).txt" -cnotin $control.noticeFiles) {
            throw "Reviewed desktop supplement missing despite an in-pack notice: $framework."
        }
    }
    Copy-Item -LiteralPath (Join-Path $fixture $native) -Destination (Join-Path $fixture 'review.dll')
    Assert-Rejected 'unexpected native runtime file' 'Unreviewed native runtime file*' {
        Invoke-WithFixturePack $identity $directory {
            & $module {
                Get-RestoredPackageNotices $args[0] $args[1] $args[2] @('review.dll') @{ 'review.dll' = 'review.dll' }
            } $fixture $identity $directory
        } $desktopLicenses $desktopNotices
    }
    Assert-Rejected 'unreviewed runtime version' 'Unreviewed Windows runtime pack*' {
        & $module { Get-RestoredPackageNotices $args[0] 'Microsoft.WindowsDesktop.App.Runtime.win-x64/999.0.0' $args[1] @() } $fixture $directory
    }
    # A runtime update (#633). Evidence reviewed for the preceding servicing version
    # refuses each runtime pack and the SDK apphost at the version now reviewed. The
    # version is checked before any archive is opened, so no pack is needed here.
    $reviewedRuntime = [version]$evidence.runtimeVersion
    if ($reviewedRuntime.Build -lt 1) { throw 'The reviewed runtime version has no preceding servicing version.' }
    $precedingRuntime = "$($reviewedRuntime.Major).$($reviewedRuntime.Minor).$($reviewedRuntime.Build - 1)"
    foreach ($runtimeId in @($evidence.runtimeNativeFiles.PSObject.Properties.Name) + 'Microsoft.NETCore.App.Host.win-x64') {
        $runtimeIdentity = "$runtimeId/$($evidence.runtimeVersion)"
        Assert-Rejected "$runtimeIdentity under the evidence for $precedingRuntime" 'Unreviewed Windows runtime pack*' {
            Invoke-WithEvidence { $evidence.runtimeVersion = $args[0] } @($precedingRuntime) {
                & $module { Get-RestoredPackageNotices $args[0] $args[1] $args[2] @() } $fixture $runtimeIdentity $fixture
            }
        }
    }
    # The four Microsoft texts the evidence supplies for these packs are inputs of every
    # package. One whose bytes differ from the evidence digest, or that is missing at its
    # evidence path, stops packaging. The two license texts are reached through a native
    # file under their terms.
    $reviewedTexts = [ordered]@{
        'wpf' = @()
        'winforms' = @()
        '.NET Library License' = @('wpfgfx_cor3.dll')
        'Windows SDK License' = @('D3DCompiler_47_cor3.dll')
    }
    foreach ($textName in $reviewedTexts.Keys) {
        $nativeFiles = $reviewedTexts[$textName]
        $nativeNames = @{}
        foreach ($file in $nativeFiles) {
            $nativeNames[$file] = $file
            Copy-Item -LiteralPath (Join-Path $fixture $native) -Destination (Join-Path $fixture $file)
        }
        foreach ($case in @(
                @{ Name = 'differs from its evidence digest'; Pattern = "Reviewed text '$textName' differs from its evidence digest*"
                    Change = { $evidence.texts[$args[0]].sha256 = '0' * 64 } },
                @{ Name = 'is missing at its evidence path'; Pattern = '*not-reviewed*'
                    Change = { $evidence.texts[$args[0]].file = "not-reviewed/$($evidence.texts[$args[0]].file)" } })) {
            $textCase = $case
            Assert-Rejected "reviewed text '$textName' that $($textCase.Name)" $textCase.Pattern {
                Invoke-WithFixturePack $identity $directory {
                    Invoke-WithEvidence $textCase.Change @($textName) {
                        & $module { Get-RestoredPackageNotices $args[0] $args[1] $args[2] $args[3] $args[4] } $fixture $identity $directory $nativeFiles $nativeNames
                    }
                } $desktopLicenses $desktopNotices
            }
        }
    }
    # No gate recomputes a source digest (rawSha256), so one that is not a whole SHA-256
    # would pass unnoticed: the Windows SDK License source digest reviewed for 10.0.15
    # had 63 digits.
    Assert-EvidenceDigests $evidenceJson
    $changed = $evidenceJson | ConvertFrom-Json -AsHashtable
    $sdkTerms = $changed.texts['Windows SDK License']
    foreach ($invalid in @($sdkTerms.rawSha256.Substring(1), $null)) {
        $sdkTerms.rawSha256 = $invalid
        $kind = if ($null -eq $invalid) { 'null' } else { '63 digits' }
        Assert-Rejected "Windows SDK source digest of $kind" 'Evidence digest rawSha256*' {
            Assert-EvidenceDigests ($changed | ConvertTo-Json -Depth 20)
        }
    }
    $sdkTerms.Remove('rawSha256')
    Assert-Rejected 'missing Windows SDK source digest' 'Missing runtime source digest rawSha256*' {
        Assert-EvidenceDigests ($changed | ConvertTo-Json -Depth 20)
    }
    $aspNetCoreId = 'Microsoft.AspNetCore.App.Runtime.win-x64'
    foreach ($case in @(
            @{ Name = 'runtime pack archive digest of 63 digits'; Pattern = 'Evidence digest archiveSha256*'
                Change = { param($Pack, $AppHost) $Pack.archiveSha256 = $Pack.archiveSha256.Substring(1) } },
            @{ Name = 'runtime pack notice digest in upper case'; Pattern = 'Evidence digest THIRD-PARTY-NOTICES.TXT*'
                Change = { param($Pack, $AppHost) $Pack.notices['THIRD-PARTY-NOTICES.TXT'] = $Pack.notices['THIRD-PARTY-NOTICES.TXT'].ToUpperInvariant() } },
            @{ Name = 'apphost code digest of 63 digits'; Pattern = 'Evidence digest codeSha256*'
                Change = { param($Pack, $AppHost) $AppHost.codeSha256 = $AppHost.codeSha256.Substring(1) } })) {
        $changed = $evidenceJson | ConvertFrom-Json -AsHashtable
        & $case.Change $changed.runtimePacks[$aspNetCoreId] $changed.appHost
        Assert-Rejected $case.Name $case.Pattern {
            Assert-EvidenceDigests ($changed | ConvertTo-Json -Depth 20)
        }
    }

    # The CLI's two packages carry neither license nor notice text, so the reviewed
    # evidence supplies both. The gate builds each from its exact nuspec metadata: with the
    # evidence it gets the reviewed attribution; without it, for a later version, from
    # another commit, or with evidence naming another valid text, packaging must refuse.
    $cliPackages = [ordered]@{
        'ModelContextProtocol.Core/2.4.0' = @{
            Declaration = '<license type="expression">Apache-2.0</license><copyright>' + $cliAttribution['ModelContextProtocol.Core/2.4.0'].PackageCopyright + '</copyright>'
            Repository = '<repository type="git" url="https://github.com/modelcontextprotocol/csharp-sdk" commit="4cbf42ef107763f0bc75c358af8cb2dfe47a769a"/>'
        }
        'Microsoft.Extensions.AI.Abstractions/10.11.0' = @{
            Declaration = '<license type="expression">MIT</license><copyright>' + $cliAttribution['Microsoft.Extensions.AI.Abstractions/10.11.0'].PackageCopyright + '</copyright>'
            Repository = '<repository type="git" url="https://github.com/dotnet/extensions" commit="25f07afa51034e37b334210642d7dc5f191c142d"/>'
        }
    }
    foreach ($identity in $cliPackages.Keys) {
        $package = $cliPackages[$identity]
        $files = $cliAttribution[$identity].Files
        $directory = New-FixturePackage $identity $package.Declaration @{} $package.Repository '-cli'
        $control = Get-FixtureRow $identity $directory $files
        Assert-CliAttribution $identity $control $fixture
        Assert-Rejected "$identity without its reviewed evidence" 'No committed license text*' {
            Invoke-WithEvidence { $evidence.sourceLicenses.Remove($args[0]) } @($identity) {
                Get-FixtureRow $identity $directory $files
            }
        }
        Assert-Rejected "$identity from another commit" 'Reviewed license provenance differs*' {
            $moved = New-FixturePackage $identity $package.Declaration @{} ($package.Repository -replace 'commit="[0-9a-f]{40}"', ('commit="' + ('0' * 40) + '"')) '-cli-moved'
            Get-FixtureRow $identity $moved $files
        }
        $id = $identity.Split('/')[0]
        $later = "$id/99.0.0"
        $laterDirectory = New-FixturePackage $later $package.Declaration @{} $package.Repository '-cli-later'
        Assert-Rejected "$id at an unreviewed version" 'No committed license text*' {
            Get-FixtureRow $later $laterDirectory $files
        }
    }
    $core = 'ModelContextProtocol.Core/2.4.0'
    $coreDirectory = Join-Path $fixture "$($core.Replace('/', '-'))-cli"
    foreach ($substitution in @(
            @{ Name = 'another valid notice'; Change = {
                    $evidence.sourceLicenses['ModelContextProtocol.Core/2.4.0'].notices = @('wpf')
                    $evidence.sourceLicenses['ModelContextProtocol.Core/2.4.0'].includedSources[0].attributedBy = 'wpf' } },
            @{ Name = 'another valid license text'; Change = { $evidence.sourceLicenses['ModelContextProtocol.Core/2.4.0'].text = '.NET Foundation MIT' } },
            @{ Name = 'no reviewed notice'; Change = { $evidence.sourceLicenses['ModelContextProtocol.Core/2.4.0'].Remove('notices'); $evidence.sourceLicenses['ModelContextProtocol.Core/2.4.0'].Remove('includedSources') } })) {
        $current = $substitution
        Assert-Rejected "$core evidence with $($current.Name)" 'Reviewed attribution differs*' {
            Invoke-WithEvidence $current.Change @() {
                $row = Get-FixtureRow $core $coreDirectory @('ModelContextProtocol.Core.dll')
                Assert-CliAttribution $core $row $fixture
            }
        }
    }
    # A notice reduced to exactly the lines checked above and stored under its own digest,
    # as a later evidence update could pin it: every checked line is there, the MIT terms are
    # not, and the reviewed digest refuses it (#473 review).
    $reduced = ($cliAttribution[$core].Notices -join "`n") + "`n"
    $reducedDigest = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($reduced))).ToLowerInvariant()
    $reducedPath = "licenses/texts/$reducedDigest.txt"
    [IO.File]::WriteAllText((Join-Path $fixture $reducedPath), $reduced, [Text.UTF8Encoding]::new($false))
    $reducedRow = Get-FixtureRow $core $coreDirectory @('ModelContextProtocol.Core.dll')
    $reducedRow['noticeFiles'] = @($reducedPath)
    $reducedRow['includedSources'][0]['noticeFile'] = $reducedPath
    Assert-Rejected "$core with a notice reduced to the checked lines" 'Reviewed attribution differs*' {
        Assert-CliAttribution $core $reducedRow $fixture
    }

    $indexPath = Join-Path $PackageRoot 'licenses/index.json'
    $originalIndex = [IO.File]::ReadAllBytes($indexPath)
    # The package's own rows: present with the reviewed attribution exactly when the
    # caller says the package ships the CLI, and absent otherwise.
    $indexComponents = @(([Text.Encoding]::UTF8.GetString($originalIndex) | ConvertFrom-Json -AsHashtable).components)
    $cliRows = @($indexComponents | Where-Object { $_['component'] -like 'ModelContextProtocol*' -or $_['component'] -like 'Microsoft.Extensions.AI*' })
    if ($ExpectCli) {
        if ((@($cliRows | ForEach-Object { $_['component'] }) -join '|') -cne (@($cliAttribution.Keys | Sort-Object -CaseSensitive -Culture 'en-US') -join '|')) {
            throw "The package index does not list exactly the CLI's reviewed packages: $(@($cliRows | ForEach-Object { $_['component'] }) -join ', ')."
        }
        foreach ($row in $cliRows) { Assert-CliAttribution $row['component'] $row $PackageRoot }
        Write-Host 'Verified the reviewed attribution of the CLI packages in the package index.'
    }
    elseif ($cliRows.Count) {
        throw "The package index lists CLI packages that this package must not ship: $(@($cliRows | ForEach-Object { $_['component'] }) -join ', ')."
    }
    $reviewed = $evidenceJson | ConvertFrom-Json -AsHashtable
    $coreId = 'Microsoft.NETCore.App.Runtime.win-x64'
    $desktopId = 'Microsoft.WindowsDesktop.App.Runtime.win-x64'
    # The Windows Desktop pack carries no notice of its own; the evidence supplies these two.
    $desktopSupplements = @($reviewed.texts.wpf.sha256, $reviewed.texts.winforms.sha256)
    # The package's own runtime rows (#633 review): each lists exactly the reviewed texts of
    # its pack, and the apphost row those of the .NET runtime pack. A pack archive that had
    # lost its notice produced an ASP.NET Core row without one.
    $runtimeRows = @{}
    foreach ($packId in @($reviewed.runtimePacks.Keys) + 'Microsoft.NETCore.App.Host.win-x64') {
        $rows = @($indexComponents | Where-Object { $_['component'] -ceq "$packId/$($reviewed.runtimeVersion)" })
        if ($rows.Count -ne 1) { throw "The package index does not list $packId once at the reviewed version." }
        $runtimeRows[$packId] = $rows[0]
    }
    $hostRow = $runtimeRows['Microsoft.NETCore.App.Host.win-x64']
    Assert-RuntimeRowTexts $runtimeRows[$aspNetCoreId] $reviewed.runtimePacks[$aspNetCoreId]
    Assert-RuntimeRowTexts $runtimeRows[$coreId] $reviewed.runtimePacks[$coreId]
    Assert-RuntimeRowTexts $hostRow $reviewed.runtimePacks[$coreId]
    $hostIdentity = $hostRow['component']
    $hostArchive = New-FixturePackage $hostIdentity '<license type="file">terms/main.txt</license>' @{
        'terms/main.txt' = 'Fixture text for a separate host package.'
    }
    Assert-Rejected 'separate apphost archive without reviewed texts' 'No reviewed apphost archive for *' {
        Get-FixtureRow $hostIdentity $hostArchive
    }
    Assert-RuntimeRowTexts $runtimeRows[$desktopId] $reviewed.runtimePacks[$desktopId] $desktopSupplements
    $withoutNotice = $runtimeRows[$aspNetCoreId].Clone()
    $withoutNotice['noticeFiles'] = @()
    Assert-Rejected 'ASP.NET Core row without its reviewed notice' 'Reviewed runtime pack texts differ*' {
        Assert-RuntimeRowTexts $withoutNotice $reviewed.runtimePacks[$aspNetCoreId]
    }
    Write-Host 'Verified the reviewed texts of the runtime packs and the apphost in the package index.'
    # The reproduced cases (#635): every ordinary package of this package whose restored
    # archive carries a notice of its own. A copy of such an archive that had lost its notice,
    # or held a changed one, produced an index row without the reviewed notice while the hash
    # files beside it still held the original values. The content hashes are read here from
    # the target's lock files, and the archives found through its restore records.
    $lockedHashes = @{}
    $packageFolders = [Collections.Generic.List[string]]::new()
    foreach ($project in Get-ChildItem -LiteralPath (Join-Path $TargetDirectory 'src') -Directory) {
        $lockPath = Join-Path $project.FullName 'packages.lock.json'
        if ([IO.File]::Exists($lockPath)) {
            foreach ($framework in (Get-Content -LiteralPath $lockPath -Raw | ConvertFrom-Json -AsHashtable).dependencies.Values) {
                foreach ($name in $framework.Keys) {
                    if (-not $framework[$name]['contentHash']) { continue }
                    $key = "$name/$($framework[$name]['resolved'])".ToLowerInvariant()
                    if ($lockedHashes.ContainsKey($key) -and $lockedHashes[$key] -cne $framework[$name]['contentHash']) {
                        throw "The target's lock files disagree on the content hash of $key."
                    }
                    $lockedHashes[$key] = $framework[$name]['contentHash']
                }
            }
        }
        $assetsPath = Join-Path $project.FullName 'obj/project.assets.json'
        if ([IO.File]::Exists($assetsPath)) {
            foreach ($folder in (Get-Content -LiteralPath $assetsPath -Raw | ConvertFrom-Json -AsHashtable).packageFolders.Keys) {
                if ($folder -notin $packageFolders) { $packageFolders.Add($folder) }
            }
        }
    }
    $noticePattern = '^(copyright|notices?|third[ _-]?party[ _-]?notices?)([._-][^.]+)*$'
    $reviewedPackIds = @($reviewed.runtimePacks.Keys) + 'Microsoft.NETCore.App.Host.win-x64'
    $ordinaryRows = @($indexComponents | Where-Object { $_.Contains('files') -and $_['component'].Split('/')[0] -cnotin $reviewedPackIds })
    $archivesWithNotice = 0
    foreach ($row in $ordinaryRows) {
        $rowIdentity = [string]$row['component']
        $lockedContentHash = $lockedHashes[$rowIdentity.ToLowerInvariant()]
        if (-not $lockedContentHash) { throw "No lock file of this target lists $rowIdentity, which the package ships." }
        $rowId, $rowVersion = $rowIdentity.ToLowerInvariant().Split('/')
        $archiveName = "$rowId.$rowVersion.nupkg"
        $restored = @($packageFolders | ForEach-Object { Join-Path $_ "$rowId/$rowVersion" } |
            Where-Object { [IO.File]::Exists((Join-Path $_ $archiveName)) })
        if ($restored.Count -ne 1) { throw "Expected one restored archive for $rowIdentity, found $($restored.Count)." }
        $rowFiles = @($row['files'])
        $stagedRoot = Join-Path $fixture 'restored'
        [void][IO.Directory]::CreateDirectory((Join-Path $stagedRoot 'licenses/texts'))
        Copy-Item -LiteralPath (Join-Path $PackageRoot 'LICENSE.txt') -Destination $stagedRoot -Force
        foreach ($file in $rowFiles) {
            $staged = Join-Path $stagedRoot $file
            [void][IO.Directory]::CreateDirectory((Split-Path -Parent $staged))
            Copy-Item -LiteralPath (Join-Path $PackageRoot $file) -Destination $staged -Force
        }
        # The control: the restored archive itself, read without a change, has the locked
        # content hash and gives the texts that the package index lists for it.
        $control = Get-FixtureRow $rowIdentity $restored[0] $rowFiles $lockedContentHash $stagedRoot
        foreach ($kind in 'licenseFiles', 'noticeFiles') {
            if ((@($control[$kind]) -join '|') -cne (@($row[$kind]) -join '|')) {
                throw "The restored archive of $rowIdentity does not give the $kind of its row in the package index."
            }
        }
        $source = [IO.Compression.ZipFile]::OpenRead((Join-Path $restored[0] $archiveName))
        try { $noticeEntries = @($source.Entries | Where-Object Name -Match $noticePattern | ForEach-Object FullName) }
        finally { $source.Dispose() }
        if (-not $noticeEntries) { continue }
        $archivesWithNotice++
        # The hash files that the package cache keeps beside the archive.
        $sidecars = @("$archiveName.sha512", '.nupkg.metadata' | Where-Object { [IO.File]::Exists((Join-Path $restored[0] $_)) })
        foreach ($entryName in $noticeEntries) {
            foreach ($case in @(
                    @{ Name = 'without its notice'; Suffix = 'without' },
                    @{ Name = 'with a changed notice'; Suffix = 'changed' })) {
                $copyDirectory = Join-Path $fixture "restored-archives/$rowId-$rowVersion-$($case.Suffix)-$($noticeEntries.IndexOf($entryName))"
                [void][IO.Directory]::CreateDirectory($copyDirectory)
                foreach ($name in @($archiveName) + $sidecars) {
                    Copy-Item -LiteralPath (Join-Path $restored[0] $name) -Destination $copyDirectory
                }
                $copy = Join-Path $copyDirectory $archiveName
                $altered = [IO.Compression.ZipFile]::Open($copy, [IO.Compression.ZipArchiveMode]::Update)
                try {
                    $entry = $altered.GetEntry($entryName)
                    if ($case.Suffix -ceq 'without') { $entry.Delete() }
                    else {
                        # One letter of the notice, replaced by another letter.
                        $stream = $entry.Open()
                        try {
                            if ($stream.Length -lt 32) { throw "The notice '$entryName' of $rowIdentity is too short to alter." }
                            $stream.Position = 11
                            $letter = if ($stream.ReadByte() -eq 65) { 66 } else { 65 }
                            $stream.Position = 11
                            $stream.WriteByte($letter)
                        }
                        finally { $stream.Dispose() }
                    }
                }
                finally { $altered.Dispose() }
                Assert-Rejected "$rowIdentity archive $($case.Name) $entryName beside its original hash files" 'Restored package archive*differs from the content hash in the locked restore*' {
                    Get-FixtureRow $rowIdentity $copyDirectory $rowFiles $lockedContentHash $stagedRoot
                }
                # The archive is still a readable package, and the hash files beside it still
                # hold the values of the original archive: only the archive itself shows the change.
                $check = [IO.Compression.ZipFile]::OpenRead($copy)
                try {
                    $entry = $check.GetEntry($entryName)
                    if (($case.Suffix -ceq 'without') -ne ($null -eq $entry) -or -not $check.GetEntry("$($rowIdentity.Split('/')[0]).nuspec")) {
                        throw "The altered copy of $rowIdentity is not the intended archive."
                    }
                }
                finally { $check.Dispose() }
                foreach ($name in $sidecars) {
                    if ((Get-FileHash -LiteralPath (Join-Path $copyDirectory $name)).Hash -cne (Get-FileHash -LiteralPath (Join-Path $restored[0] $name)).Hash) {
                        throw "A hash file beside the altered copy of $rowIdentity changed."
                    }
                }
                if ('.nupkg.metadata' -cin $sidecars -and
                    (Get-Content -LiteralPath (Join-Path $copyDirectory '.nupkg.metadata') -Raw | ConvertFrom-Json).contentHash -cne $lockedContentHash) {
                    throw "The hash file beside the altered copy of $rowIdentity does not hold the locked content hash."
                }
            }
        }
    }
    if ($archivesWithNotice -lt 1) { throw 'No ordinary package of this package carries a notice of its own: the restored archive cases did not run.' }
    Write-Host "Compared the restored archives of the package's $($ordinaryRows.Count) ordinary packages with the lock files, and refused a removed and a changed notice in the $archivesWithNotice that carry one."
    # A runtime pack is reviewed as an archive: its bytes, the license and notices it
    # carries and the files it ships (#633 review). A package cache can hold other content
    # under the reviewed version. Each fixture pack carries the reviewed texts, taken from
    # the package under test, and one shipped file.
    $mitDeclaration = '<license type="expression">MIT</license>'
    $shippedBytes = 'The bytes of a shipped runtime file.'
    foreach ($packId in $reviewed.runtimePacks.Keys) {
        $packReview = $reviewed.runtimePacks[$packId]
        $packIdentity = "$packId/$($reviewed.runtimeVersion)"
        $shippedName = $reviewed.runtimeNativeFiles[$packId].MIT[0]
        $shippedEntry = "runtimes/win-x64/native/$shippedName"
        $shippedNative = @{ $shippedName = $shippedName }
        $packFiles = @{ $shippedEntry = $shippedBytes }
        foreach ($kind in 'licenses', 'notices') {
            foreach ($name in $packReview[$kind].Keys) {
                $packFiles[$name] = [IO.File]::ReadAllText((Join-Path $PackageRoot "licenses/texts/$($packReview[$kind][$name]).txt"))
            }
        }
        [IO.File]::WriteAllText((Join-Path $fixture $shippedName), $shippedBytes)
        $getRow = {
            param($Directory, $Origins = @{ $shippedName = (Join-Path $Directory $shippedEntry) })
            & $module { Get-RestoredPackageNotices $args[0] $args[1] $args[2] $args[3] $args[4] $args[5] } $fixture $packIdentity $Directory @($shippedName) $shippedNative $Origins
        }
        $pack = New-FixturePackage $packIdentity $mitDeclaration $packFiles $reviewedRepository '-pack'
        Assert-Rejected "$packId archive that is not the reviewed archive" 'Restored package archive*differs from its reviewed digest*' {
            & $getRow $pack
        }
        $control = Invoke-WithFixturePack $packIdentity $pack { & $getRow $pack }
        if ($packId -ceq $desktopId) { Assert-RuntimeRowTexts $control $packReview $desktopSupplements }
        else { Assert-RuntimeRowTexts $control $packReview }
        if (($control.files -join '|') -cne $shippedName) { throw "The reviewed runtime pack control failed for $packId." }
        foreach ($kind in 'licenses', 'notices') {
            $label = if ($kind -ceq 'licenses') { 'license' } else { 'third-party notice' }
            foreach ($name in $packReview[$kind].Keys) {
                $without = $packFiles.Clone()
                $without.Remove($name)
                $altered = $packFiles.Clone()
                $altered[$name] = $packFiles[$name] + "Added after the review.`n"
                foreach ($case in @(
                        @{ Name = 'without its'; Suffix = '-without'; Files = $without; Pattern = "Missing reviewed $label '$name'*" },
                        @{ Name = 'with a changed'; Suffix = '-changed'; Files = $altered; Pattern = "The $label '$name'*differs from its reviewed digest*" })) {
                    $variant = New-FixturePackage $packIdentity $mitDeclaration $case.Files $reviewedRepository "$($case.Suffix)-$name"
                    Assert-Rejected "$packId $($case.Name) $label $name" $case.Pattern {
                        Invoke-WithFixturePack $packIdentity $variant { & $getRow $variant }
                    }
                }
            }
        }
        $added = $packFiles.Clone()
        $added['NOTICE.txt'] = 'A notice that the review does not name.'
        $variant = New-FixturePackage $packIdentity $mitDeclaration $added $reviewedRepository '-added'
        Assert-Rejected "$packId with a notice that the review does not name" "Unreviewed third-party notice 'NOTICE.txt'*" {
            Invoke-WithFixturePack $packIdentity $variant { & $getRow $variant }
        }
        Assert-Rejected "$packId file without an archive entry" "Published runtime file '$shippedName' has no entry*" {
            Invoke-WithFixturePack $packIdentity $pack { & $getRow $pack @{} }
        }
        [IO.File]::WriteAllText((Join-Path $fixture $shippedName), 'Other bytes than the archive entry.')
        Assert-Rejected "$packId file that differs from its archive entry" "Published runtime file '$shippedName' differs from its entry*" {
            Invoke-WithFixturePack $packIdentity $pack { & $getRow $pack }
        }
    }
    # The .NET runtime pack needs a notice of its own even under evidence that names none.
    $coreIdentity = "$coreId/$($reviewed.runtimeVersion)"
    $coreFiles = @{}
    foreach ($name in $reviewed.runtimePacks[$coreId].licenses.Keys) {
        $coreFiles[$name] = [IO.File]::ReadAllText((Join-Path $PackageRoot "licenses/texts/$($reviewed.runtimePacks[$coreId].licenses[$name]).txt"))
    }
    $variant = New-FixturePackage $coreIdentity $mitDeclaration $coreFiles $reviewedRepository '-no-notice'
    Assert-Rejected "$coreId without a notice under evidence that names none" 'Missing .NET runtime license or third-party notices*' {
        Invoke-WithFixturePack $coreIdentity $variant {
            & $module { Get-RestoredPackageNotices $args[0] $args[1] $args[2] @() } $fixture $coreIdentity $variant
        } $null @{}
    }
    # The apphost (#633 review). The pack directory states only a version, so the template
    # and the code of each product executable are compared with the reviewed apphost. The
    # other apphost here is a shipped one with a single byte of its code changed.
    $hostFiles = @($hostRow['files'])
    $expectedHosts = @('Briosa.Server.exe', 'Briosa.Worker.exe', 'Briosa.ControlCenter.exe',
        'desktop/Briosa.ControlCenter.App.exe')
    if ($ExpectCli) { $expectedHosts += 'Briosa.Cli.exe' }
    if (Compare-Object $expectedHosts $hostFiles -CaseSensitive) {
        throw 'The apphost notice row must list exactly the published application launchers.'
    }
    $otherHost = [IO.File]::ReadAllBytes((Join-Path $PackageRoot $hostFiles[0]))
    $image = [Reflection.PortableExecutable.PEReader]::new([IO.MemoryStream]::new($otherHost))
    try { $codeStart = @($image.PEHeaders.SectionHeaders | Where-Object Name -CEQ '.text')[0].PointerToRawData }
    finally { $image.Dispose() }
    $otherHost[$codeStart] = $otherHost[$codeStart] -bxor 1
    $template = Join-Path $appHost 'runtimes/win-x64/native/apphost.exe'
    [void][IO.Directory]::CreateDirectory((Split-Path -Parent $template))
    [IO.File]::WriteAllBytes($template, $otherHost)
    $hostOrigins = @{}
    foreach ($file in $hostFiles) { $hostOrigins[$file] = $template }
    $assertHost = {
        param($Root, $Files)
        & $module { Assert-ReviewedAppHost $args[0] $args[1] $args[2] $args[3] } $Root $hostRow['component'] $Files $hostOrigins
    }
    Assert-Rejected 'apphost template with other bytes at the reviewed version' 'Unreviewed apphost template*' {
        & $assertHost $PackageRoot $hostFiles
    }
    # The fixture template is not the reviewed one. The controls below name it in the
    # evidence to reach the code of the product executables.
    $nameTemplate = { $evidence.appHost.templateSha256 = $args[0]; if ($args[1]) { $evidence.appHost.codeSha256 = $args[1] } }
    $templateDigest = (Get-FileHash -LiteralPath $template).Hash.ToLowerInvariant()
    Invoke-WithEvidence $nameTemplate @($templateDigest, $null) { & $assertHost $PackageRoot $hostFiles }
    Write-Host "Verified the reviewed apphost code in the package's $($hostFiles.Count) product executables."
    # The code digest of the apphost reviewed for runtime 10.0.15, the version before #633.
    Assert-Rejected 'product executables under the apphost code reviewed for 10.0.15' 'Published apphost*differs from the reviewed code*' {
        Invoke-WithEvidence $nameTemplate @($templateDigest, 'a5e4add7208141ecb8e7b48e651aa308c0c4ebb902b69354daf79444d492b119') {
            & $assertHost $PackageRoot $hostFiles
        }
    }
    $stagedHost = Join-Path $fixture $hostFiles[0]
    [void][IO.Directory]::CreateDirectory((Split-Path -Parent $stagedHost))
    [IO.File]::WriteAllBytes($stagedHost, $otherHost)
    Assert-Rejected 'product executable with other apphost code' 'Published apphost*differs from the reviewed code*' {
        Invoke-WithEvidence $nameTemplate @($templateDigest, $null) { & $assertHost $fixture @($hostFiles[0]) }
    }
    # Another project can use exactly the same SDK template and host code. Reuse a
    # real published launcher to check which managed application it would start.
    foreach ($file in $hostFiles) {
        $other = $hostFiles | Where-Object { $_ -cne $file } | Select-Object -First 1
        $stagedHost = Join-Path $fixture $file
        [void][IO.Directory]::CreateDirectory((Split-Path -Parent $stagedHost))
        Copy-Item -LiteralPath (Join-Path $PackageRoot $other) -Destination $stagedHost -Force
        Assert-Rejected "apphost for $other staged as $file" 'Published apphost*does not name the expected assembly*' {
            Invoke-WithEvidence $nameTemplate @($templateDigest, $null) { & $assertHost $fixture @($file) }
        }
    }
    Test-IndexMutation 'invented component' {
        param($Index)
        $Index.components += @{ component = 'Invented/1.0.0'; declaredLicense = 'Apache-2.0'; licenseFiles = @('LICENSE.txt'); noticeFiles = @(); files = @() }
    }
    Test-IndexMutation 'wrong license assigned to gRPC' {
        param($Index)
        ($Index.components | Where-Object component -Like 'Grpc.Core.Api/*').licenseFiles = ($Index.components | Where-Object component -Like 'Google.Protobuf/*').licenseFiles
    }
    Test-IndexMutation 'missing OpenTelemetry notice reference' {
        param($Index)
        ($Index.components | Where-Object component -Like 'OpenTelemetry.Api/*').noticeFiles = @()
    }
    Test-IndexMutation 'missing ASP.NET Core notice reference' {
        param($Index)
        ($Index.components | Where-Object component -Like 'Microsoft.AspNetCore.App.Runtime.win-x64/*').noticeFiles = @()
    }
    if ($ExpectCli) {
        Test-IndexMutation 'missing reviewed MCP notice reference' {
            param($Index)
            ($Index.components | Where-Object component -CEQ 'ModelContextProtocol.Core/2.4.0').noticeFiles = @()
        }
        Test-IndexMutation 'missing MCP included source record' {
            param($Index)
            ($Index.components | Where-Object component -CEQ 'ModelContextProtocol.Core/2.4.0').Remove('includedSources')
        }
        Test-IndexMutation 'MCP license text assigned to the AI abstractions' {
            param($Index)
            ($Index.components | Where-Object component -CEQ 'Microsoft.Extensions.AI.Abstractions/10.11.0').licenseFiles =
                ($Index.components | Where-Object component -CEQ 'ModelContextProtocol.Core/2.4.0').licenseFiles
        }
    }
    Test-IndexMutation 'missing runtime pack paths' {
        param($Index)
        ($Index.components | Where-Object component -Like 'Microsoft.AspNetCore.App.Runtime.win-x64/*').files = @()
    }
    $assembly = Join-Path $PackageRoot 'Grpc.Core.Api.dll'
    $renamed = "$assembly.renamed"
    [IO.File]::Move($assembly, $renamed)
    try {
        Assert-Rejected 'renamed shipped assembly' 'Packaged file inventory differs*' {
            Assert-WindowsPackageNotices $PackageRoot $Expected
        }
    }
    finally { [IO.File]::Move($renamed, $assembly) }
    $brandFiles = @('licenses/desktop-brand/fonts/Inter-OFL.txt', 'licenses/desktop-brand/fonts/Saira-OFL.txt', 'licenses/desktop-brand/THIRD-PARTY-NOTICES.md')
    try {
        foreach ($file in $brandFiles) { [IO.File]::Move((Join-Path $PackageRoot $file), (Join-Path $fixture (Split-Path $file -Leaf))) }
        Test-IndexMutation 'missing brand texts and references' {
            param($Index)
            $row = $Index.components | Where-Object component -Like '*brand@v2.1.0'
            $row.licenseFiles = @('LICENSE.txt')
            $row.noticeFiles = @()
        }
    }
    finally {
        foreach ($file in $brandFiles) {
            $saved = Join-Path $fixture (Split-Path $file -Leaf)
            if ([IO.File]::Exists($saved)) { [IO.File]::Move($saved, (Join-Path $PackageRoot $file)) }
        }
    }
    foreach ($file in @('LICENSE.txt', $brandFiles[0], 'metadata/desktop-brand/icon-derivation.json')) {
        $path = Join-Path $PackageRoot $file
        $saved = [IO.File]::ReadAllBytes($path)
        try {
            [IO.File]::AppendAllText($path, 'Modified after package generation.')
            Assert-Rejected "corrupted $file" 'Packaged file digest differs*' {
                Assert-WindowsPackageNotices $PackageRoot $Expected
            }
        }
        finally { [IO.File]::WriteAllBytes($path, $saved) }
    }
    $guidePath = 'licenses/README.md'
    $guide = Join-Path $PackageRoot $guidePath
    $originalGuide = [IO.File]::ReadAllBytes($guide)
    $sameStagedGuide = @{ IndexText = $Expected.IndexText; Files = $Expected.Files.Clone() }
    try {
        $originalText = [Text.Encoding]::UTF8.GetString($originalGuide)
        $sections = [ordered]@{ missing = ''; empty = "## Microsoft components`n" }
        foreach ($case in $sections.Keys) {
            $changed = $originalText -creplace '(?ms)^## Microsoft components\r?\n.*?(?=^#{1,2} |\z)', $sections[$case]
            [IO.File]::WriteAllText($guide, $changed)
            $sameStagedGuide.Files[$guidePath] = (Get-FileHash -LiteralPath $guide).Hash
            Assert-Rejected "$case Microsoft components section in both builds" 'Packaged notice guide lacks the Microsoft components section*' {
                Assert-WindowsPackageNotices $PackageRoot $sameStagedGuide
            }
        }
    }
    finally { [IO.File]::WriteAllBytes($guide, $originalGuide) }
    $text = Get-ChildItem -LiteralPath (Join-Path $PackageRoot 'licenses/texts') -File | Select-Object -First 1
    $relativePath = "licenses/texts/$($text.Name)"
    $originalBytes = [IO.File]::ReadAllBytes($text.FullName)
    $sameStagedBytes = @{ IndexText = $Expected.IndexText; Files = $Expected.Files.Clone() }
    try {
        [IO.File]::AppendAllText($text.FullName, 'Different text at a reserved digest path.')
        $sameStagedBytes.Files[$relativePath] = (Get-FileHash -LiteralPath $text.FullName).Hash
        Assert-Rejected 'wrong rights text staged identically in both builds' 'Packaged rights text differs from its content-addressed name*' {
            Assert-WindowsPackageNotices $PackageRoot $sameStagedBytes
        }
    }
    finally { [IO.File]::WriteAllBytes($text.FullName, $originalBytes) }
    if ($failures.Count) { throw "Notice regressions not rejected: $($failures -join '; ')" }
}
finally {
    if ([IO.Path]::GetFullPath($fixture).StartsWith(([IO.Path]::GetFullPath($fixtureBase) + [IO.Path]::DirectorySeparatorChar), [StringComparison]::OrdinalIgnoreCase)) {
        Remove-Item -LiteralPath $fixture -Recurse -Force
    }
}
