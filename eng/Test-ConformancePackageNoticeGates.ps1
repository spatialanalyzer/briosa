param(
    [Parameter(Mandatory)][string]$PackageRoot,
    [Parameter(Mandatory)][string]$TargetDirectory,
    [Parameter(Mandatory)]$Expected
)

# The gates of the fake worker's notice index in a client conformance package (#635).
#
# Assert-ConformancePackageNotices, in the notices module, compares the package with what an
# independent build expects. It cannot see a mistake that both builds make alike.
# Assert-WorkerNoticeOrigins, below, therefore reads nothing that the package build recorded
# about owners. It takes the owner of every fake worker file from the fake worker's own
# composition record, the .deps.json that the .NET SDK writes, compares the files of the
# runtime pack with the reviewed archive of that pack, byte for byte, and takes the terms and
# texts from the reviewed evidence. A file counts as owned only when a row of the index lists
# it: an entry in files.sha256 gives it no owner.
#
# The cases after the controls change the extracted package, or the index in it and in the
# expectation, and require the refusal. Each restores what it changed.

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$failures = [Collections.Generic.List[string]]::new()
$evidence = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'licenses/reviewed-windows-evidence.json') -Raw | ConvertFrom-Json -AsHashtable
$scope = 'fake-worker/'
$runtimeId = 'Microsoft.NETCore.App.Runtime.win-x64'
$runtimeKey = "$runtimeId/$($evidence.runtimeVersion)"
$hostKey = "Microsoft.NETCore.App.Host.win-x64/$($evidence.runtimeVersion)"
$indexPath = Join-Path $PackageRoot 'licenses/index.json'
$reviewedRuntimeFiles = $null
$sharedMistakeControl = $false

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

function Get-List($Value) {
    # The values of a JSON list that may be absent, null, one value or several, one by one.
    $Value | Where-Object { $null -ne $_ }
}

function Get-FileSha256([string]$Path) {
    (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Get-ReviewedRuntimeFiles {
    # The files of the reviewed runtime pack by name: whether the pack holds each as a native
    # file, and its SHA-256. The archive is the one whose SHA-256 the evidence records,
    # wherever the restore of the fake worker put it.
    if ($script:reviewedRuntimeFiles) { return $script:reviewedRuntimeFiles }
    $assets = Join-Path $TargetDirectory 'tests/Briosa.SmokeWorker/obj/project.assets.json'
    if (-not [IO.File]::Exists($assets)) { throw 'The fake worker has no restore record. Restore and publish it before these gates.' }
    $id, $version = $runtimeKey.Split('/', 2)
    $relativePath = "$id/$version/$id.$version.nupkg".ToLowerInvariant()
    $files = [Collections.Generic.Dictionary[string, object]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($folder in (Get-Content -LiteralPath $assets -Raw | ConvertFrom-Json -AsHashtable)['packageFolders'].Keys) {
        $archivePath = Join-Path $folder $relativePath
        if (-not [IO.File]::Exists($archivePath)) { continue }
        $stream = [IO.File]::Open($archivePath, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
        try {
            if ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) -ine $evidence.runtimePacks[$runtimeId].archiveSha256) { continue }
            $stream.Position = 0
            $archive = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Read, $true)
            try {
                foreach ($entry in $archive.Entries) {
                    if ($entry.FullName -cnotmatch '\Aruntimes/win-x64/(?:lib/net[0-9.]+|(?<native>native))/(?<name>[^/]+)\z') { continue }
                    $name = $Matches['name']
                    $native = $Matches.ContainsKey('native')
                    if ($files.ContainsKey($name)) { throw "The reviewed archive of $runtimeKey holds two files named '$name'." }
                    $content = $entry.Open()
                    try { $digest = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($content)).ToLowerInvariant() }
                    finally { $content.Dispose() }
                    $files[$name] = @{ Native = $native; Sha256 = $digest }
                }
            }
            finally { $archive.Dispose() }
        }
        finally { $stream.Dispose() }
        if ($files.Count) {
            $script:reviewedRuntimeFiles = $files
            return $files
        }
    }
    throw "The reviewed archive of $runtimeKey is not among the restored packages of the fake worker."
}

function Get-ReviewedTextSha256([string]$Name) {
    # The SHA-256 of a reviewed text as a package stores it: line feeds, one at the end.
    $review = $evidence.texts[$Name]
    if (-not $review) { throw "The evidence has no reviewed text named '$Name'." }
    $source = Join-Path $PSScriptRoot 'licenses' $review.file
    if ((Get-FileSha256 $source) -cne $review.sha256) { throw "Reviewed text '$Name' differs from its evidence digest." }
    $text = [IO.File]::ReadAllText($source, [Text.UTF8Encoding]::new($false, $true))
    $stored = $text.Replace("`r`n", "`n").Replace("`r", "`n").TrimEnd("`n") + "`n"
    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($stored))).ToLowerInvariant()
}

function Get-PackagedTextSha256([string]$Component, [string]$Path) {
    # The SHA-256 of one text that an index row names. The text is in the package, at the
    # nested server package's license or at a content-addressed path, and is what its name says.
    if ($Path -cnotmatch '\A(?:server/LICENSE\.txt|(?:server/)?licenses/texts/(?<digest>[0-9a-f]{64})\.txt)\z') {
        throw "The row of $Component names '$Path', which is not a rights text of this package."
    }
    $named = if ($Matches.ContainsKey('digest')) { $Matches['digest'] }
    $fullPath = Join-Path $PackageRoot $Path
    if (-not [IO.File]::Exists($fullPath)) { throw "Required text '$Path' of $Component is missing from the package." }
    $digest = Get-FileSha256 $fullPath
    if ($named -and $digest -cne $named) { throw "Required text '$Path' of $Component differs from its content-addressed name." }
    $digest
}

function Assert-WorkerNoticeOrigins {
    if (-not [IO.File]::Exists($indexPath)) { throw 'The conformance package has no notice index for the fake worker.' }
    $index = [IO.File]::ReadAllText($indexPath) | ConvertFrom-Json -AsHashtable
    if ($index['schemaVersion'] -ne 1 -or $index['scope'] -cne $scope) {
        throw 'The fake worker notice index has another schema version or scope.'
    }

    # One owner for each file, by the index alone.
    $rows = [Collections.Generic.Dictionary[string, object]]::new([StringComparer]::Ordinal)
    $ownerOf = [Collections.Generic.Dictionary[string, string]]::new([StringComparer]::OrdinalIgnoreCase)
    $textsNamed = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($row in Get-List $index['components']) {
        $component = [string]$row['component']
        if ($rows.ContainsKey($component)) { throw "The fake worker notice index has two rows for '$component'." }
        $rows[$component] = $row
        foreach ($path in Get-List $row['files']) {
            if ($ownerOf.ContainsKey($path)) {
                throw "Fake worker file '$path' has two owners in the notice index: '$($ownerOf[$path])' and '$component'."
            }
            $ownerOf[$path] = $component
        }
        foreach ($path in @(Get-List $row['licenseFiles']) + @(Get-List $row['noticeFiles'])) { [void]$textsNamed.Add($path) }
    }
    $workerRoot = Join-Path $PackageRoot 'fake-worker'
    $shipped = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($file in Get-ChildItem -LiteralPath $workerRoot -File -Recurse -Force) {
        $path = $scope + [IO.Path]::GetRelativePath($workerRoot, $file.FullName).Replace('\', '/')
        [void]$shipped.Add($path)
        if (-not $ownerOf.ContainsKey($path)) { throw "Fake worker file '$path' has no owner in the notice index." }
    }
    foreach ($path in $ownerOf.Keys) {
        if (-not $shipped.Contains($path)) { throw "The notice index lists '$path', which the fake worker does not ship." }
    }

    # Where each file comes from, by the fake worker's own composition record.
    $records = @(Get-ChildItem -LiteralPath $workerRoot -Filter '*.deps.json' -File)
    if ($records.Count -ne 1) { throw 'The fake worker does not have exactly one composition record (.deps.json).' }
    $entryName = $records[0].Name.Substring(0, $records[0].Name.Length - '.deps.json'.Length)
    $deps = [IO.File]::ReadAllText($records[0].FullName) | ConvertFrom-Json -AsHashtable
    $target = $deps['targets'][[string]$deps['runtimeTarget']['name']]
    $origin = [Collections.Generic.Dictionary[string, string]]::new([StringComparer]::OrdinalIgnoreCase)
    $nativePaths = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $origin["$scope$entryName.deps.json"] = 'Briosa'
    $origin["$scope$entryName.runtimeconfig.json"] = 'Briosa'
    $origin["$scope$entryName.exe"] = $hostKey
    $entryListed = $false
    foreach ($library in $deps['libraries'].Keys) {
        $type = [string]$deps['libraries'][$library]['type']
        $name = $library.Split('/', 2)[0]
        $assets = $target[$library] ?? @{}
        if ($type -ceq 'runtimepack' -and $library -ceq "runtimepack.$runtimeKey") { $owner = $runtimeKey }
        elseif ($type -ceq 'project' -and $name -cmatch '\ABriosa\.[A-Za-z.]+\z' -and
            @('src', 'tests' | Where-Object { [IO.File]::Exists((Join-Path $TargetDirectory "$_/$name/$name.csproj")) }).Count -eq 1) {
            $owner = 'Briosa'
            if ($name -ceq $entryName) { $entryListed = $true }
        }
        else {
            throw "The fake worker's composition record lists '$library' of type '$type'. Review its origin, license and notices before it ships."
        }
        foreach ($kind in 'runtime', 'native') {
            foreach ($file in Get-List ($assets[$kind]?.Keys)) {
                $path = "$scope$file"
                if ($origin.ContainsKey($path)) { throw "The fake worker's composition record gives '$path' two origins." }
                if ($kind -ceq 'native' -and $owner -cne $runtimeKey) { throw "Unreviewed native file '$path' of '$library' in the fake worker." }
                $origin[$path] = $owner
                if ($kind -ceq 'native') { [void]$nativePaths.Add($path) }
            }
        }
    }
    if (-not $entryListed) { throw "The fake worker's composition record does not list its own project '$entryName'." }
    foreach ($path in $shipped) {
        if (-not $origin.ContainsKey($path)) { throw "Fake worker file '$path' is in no composition record of the fake worker. Review its origin." }
        if ($ownerOf[$path] -cne $origin[$path]) {
            throw "Fake worker file '$path' is mapped to '$($ownerOf[$path])', but it comes from '$($origin[$path])'."
        }
    }
    foreach ($component in $rows.Keys) {
        if ($component -cnotin @('Briosa', $hostKey, $runtimeKey)) { throw "Unreviewed component '$component' in the fake worker notice index." }
    }
    foreach ($component in 'Briosa', $hostKey, $runtimeKey) {
        if (-not $rows.ContainsKey($component)) { throw "The fake worker notice index has no row for '$component'." }
    }

    # The files themselves. A runtime pack file is the file of that name in the reviewed
    # archive; a Briosa output has a name the pack does not use and is the assembly it is named for.
    $reviewedFiles = Get-ReviewedRuntimeFiles
    foreach ($path in $shipped) {
        $name = $path.Substring($scope.Length)
        $fullPath = Join-Path $PackageRoot $path
        $reviewed = $null
        $inPack = $reviewedFiles.TryGetValue($name, [ref]$reviewed)
        if ($origin[$path] -ceq $runtimeKey) {
            if (-not $inPack -or $reviewed.Native -ne $nativePaths.Contains($path) -or (Get-FileSha256 $fullPath) -cne $reviewed.Sha256) {
                throw "Fake worker file '$path' is not the file of that name in the reviewed archive of $runtimeKey."
            }
        }
        elseif ($origin[$path] -ceq 'Briosa') {
            if ($inPack) { throw "Fake worker file '$path' is recorded as a Briosa output, but the reviewed archive of $runtimeKey holds a file of that name." }
            if ($name.EndsWith('.dll', [StringComparison]::Ordinal) -and
                [Reflection.AssemblyName]::GetAssemblyName($fullPath).Name -cne [IO.Path]::GetFileNameWithoutExtension($name)) {
                throw "Fake worker file '$path' is not the Briosa assembly it is named for."
            }
        }
    }

    # The apphost: the reviewed code, named for the fake worker's own assembly.
    $appHostPath = "$scope$entryName.exe"
    $bytes = [IO.File]::ReadAllBytes((Join-Path $PackageRoot $appHostPath))
    $pe = [Reflection.PortableExecutable.PEReader]::new([IO.MemoryStream]::new($bytes))
    try {
        $code = @($pe.PEHeaders.SectionHeaders | Where-Object Name -CEQ '.text')
        $codeHash = if ($code.Count -eq 1 -and $code[0].SizeOfRawData -gt 0 -and $code[0].PointerToRawData + $code[0].SizeOfRawData -le $bytes.Length) {
            $sha256 = [Security.Cryptography.SHA256]::Create()
            try { [Convert]::ToHexString($sha256.ComputeHash($bytes, $code[0].PointerToRawData, $code[0].SizeOfRawData)) }
            finally { $sha256.Dispose() }
        }
    }
    finally { $pe.Dispose() }
    if ($codeHash -ine $evidence.appHost.codeSha256) { throw "Fake worker apphost '$appHostPath' does not have the reviewed code of $hostKey." }
    $assemblyName = "$entryName.dll" + [char]0
    $length = [Text.Encoding]::UTF8.GetByteCount($assemblyName)
    $offset = [long]$evidence.appHost.entryAssemblyOffset
    if ($offset -lt 0 -or $offset -gt $bytes.Length - $length -or
        -not [Text.Encoding]::UTF8.GetString($bytes, $offset, $length).Equals($assemblyName, [StringComparison]::Ordinal)) {
        throw "Fake worker apphost '$appHostPath' does not name its assembly '$entryName.dll'."
    }

    # The terms. The evidence names the native files of the pack that are under other terms
    # than its MIT declaration; exactly those have per-file terms, each with the reviewed text.
    $runtimeRow = $rows[$runtimeKey]
    $termsReview = $evidence.runtimeNativeFiles[$runtimeId]
    $termsOf = [Collections.Generic.Dictionary[string, string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($path in $nativePaths) {
        $name = $path.Substring($scope.Length)
        $terms = @($termsReview.Keys | Where-Object { $name -cin $termsReview[$_] })
        if ($terms.Count -ne 1) { throw "Unreviewed native runtime file '$path' in the fake worker." }
        if ($terms[0] -cne 'MIT') { $termsOf[$path] = $terms[0] }
    }
    $perFile = if ($runtimeRow.Contains('perFileLicenses')) { $runtimeRow['perFileLicenses'] } else { @{} }
    foreach ($path in $termsOf.Keys) {
        $stated = $perFile[$path]
        if (-not $stated) { throw "Fake worker file '$path' is under the $($termsOf[$path]), but the notice index gives it no per-file terms." }
        if ($stated['license'] -cne $termsOf[$path] -or $stated['licenseFile'] -cnotin @(Get-List $runtimeRow['licenseFiles']) -or
            (Get-PackagedTextSha256 $runtimeKey $stated['licenseFile']) -cne (Get-ReviewedTextSha256 $termsOf[$path])) {
            throw "The per-file terms of fake worker file '$path' are not the reviewed text of the $($termsOf[$path])."
        }
    }
    foreach ($path in $perFile.Keys) {
        if (-not $termsOf.ContainsKey($path)) { throw "The notice index gives per-file terms to '$path', which the reviewed evidence leaves under the pack's own license." }
    }
    foreach ($component in 'Briosa', $hostKey) {
        if ($rows[$component].Contains('perFileLicenses')) { throw "The row of $component states per-file terms, which only the runtime pack has." }
    }

    # The texts of each row: the pack's reviewed license and notices for the pack and for the
    # apphost made from the same release, and the reviewed Apache-2.0 text for Briosa's outputs.
    $packReview = $evidence.runtimePacks[$runtimeId]
    foreach ($component in $runtimeKey, $hostKey) {
        $row = $rows[$component]
        $licenses = @(Get-List $row['licenseFiles'] | ForEach-Object { Get-PackagedTextSha256 $component $_ } | Sort-Object -Unique)
        $notices = @(Get-List $row['noticeFiles'] | ForEach-Object { Get-PackagedTextSha256 $component $_ } | Sort-Object -Unique)
        $reviewedLicenses = @($packReview.licenses.Values)
        if ($component -ceq $runtimeKey) { $reviewedLicenses += @($termsOf.Values | Sort-Object -Unique | ForEach-Object { Get-ReviewedTextSha256 $_ }) }
        if (($licenses -join '|') -cne (($reviewedLicenses | Sort-Object -Unique) -join '|') -or
            ($notices -join '|') -cne ((@($packReview.notices.Values) | Sort-Object -Unique) -join '|')) {
            throw "The license and notice texts of $component in the fake worker notice index are not the reviewed texts of $runtimeKey."
        }
    }
    if ($rows[$hostKey]['textSource'] -cne $runtimeKey) { throw "The row of $hostKey does not name $runtimeKey as the source of its texts." }
    $briosaRow = $rows['Briosa']
    if ($briosaRow['declaredLicense'] -cne 'Apache-2.0' -or (@(Get-List $briosaRow['licenseFiles']) -join '|') -cne 'server/LICENSE.txt' -or
        @(Get-List $briosaRow['noticeFiles']).Count -ne 0 -or
        (Get-PackagedTextSha256 'Briosa' 'server/LICENSE.txt') -ine $evidence.projectApacheSha256) {
        throw 'The Briosa row of the fake worker notice index does not name the reviewed Apache-2.0 text, server/LICENSE.txt, alone.'
    }

    # A text outside the nested server package belongs to a row, and the server package does
    # not already hold it.
    $ownTexts = Join-Path $PackageRoot 'licenses/texts'
    if ([IO.Directory]::Exists($ownTexts)) {
        foreach ($file in Get-ChildItem -LiteralPath $ownTexts -File -Recurse -Force) {
            $path = 'licenses/texts/' + [IO.Path]::GetRelativePath($ownTexts, $file.FullName).Replace('\', '/')
            if (-not $textsNamed.Contains($path)) { throw "Text '$path' belongs to no component of the fake worker." }
            if ([IO.File]::Exists((Join-Path $PackageRoot "server/$path"))) { throw "Text '$path' is stored twice: the nested server package holds it." }
        }
    }
    @{
        Files = $shipped.Count
        Runtime = @($shipped | Where-Object { $origin[$_] -ceq $runtimeKey }).Count
        Native = $nativePaths.Count
        PerFile = @($termsOf.Keys | Sort-Object)
        Briosa = @($shipped | Where-Object { $origin[$_] -ceq 'Briosa' }).Count
        Texts = @($textsNamed | Sort-Object)
    }
}

function Get-Expectation($Files = @{}, [string]$IndexText = $Expected.IndexText) {
    # The independent build's expectation with other digests for some files, or without them
    # ($null), and with another index text: what that build would state had it made the same change.
    $copy = @{}
    foreach ($path in $Expected.Files.Keys) { $copy[$path] = $Expected.Files[$path] }
    foreach ($path in $Files.Keys) {
        if ($null -eq $Files[$path]) { $copy.Remove($path) } else { $copy[$path] = $Files[$path] }
    }
    @{ Files = $copy; IndexText = $IndexText }
}

function Invoke-WithFile([string]$Path, $Content, [scriptblock]$Action, [switch]$Hidden) {
    # Runs Action while the package holds Content at Path, or no file there ($null), then
    # puts back what was there.
    $fullPath = Join-Path $PackageRoot $Path
    $existed = [IO.File]::Exists($fullPath)
    $saved = if ($existed) { [IO.File]::ReadAllBytes($fullPath) }
    try {
        if ($null -eq $Content) { [IO.File]::Delete($fullPath) }
        else {
            [IO.File]::WriteAllBytes($fullPath, [byte[]]$Content)
            if ($Hidden) { [IO.File]::SetAttributes($fullPath, [IO.FileAttributes]::Hidden) }
        }
        & $Action
    }
    finally {
        if ($existed) { [IO.File]::WriteAllBytes($fullPath, $saved) }
        elseif ([IO.File]::Exists($fullPath)) {
            [IO.File]::SetAttributes($fullPath, [IO.FileAttributes]::Normal)
            [IO.File]::Delete($fullPath)
        }
    }
}

function Test-SharedMistake($Name, $Pattern, [scriptblock]$Mutate) {
    # A wrong index that both builds wrote alike. The comparison of the package with the
    # independent build accepts it, so only the origins check can refuse it. That comparison
    # reads the index as text only, so the first case stands as the control for all of them.
    $index = $originalIndexText | ConvertFrom-Json -AsHashtable
    & $Mutate $index
    $text = ($index | ConvertTo-Json -Depth 20).Replace("`r`n", "`n") + "`n"
    if ($text -ceq $originalIndexText) { throw "The case '$Name' did not change the index." }
    Invoke-WithFile 'licenses/index.json' ([Text.Encoding]::UTF8.GetBytes($text)) {
        if (-not $script:sharedMistakeControl) {
            Assert-ConformancePackageNotices $PackageRoot (Get-Expectation -IndexText $text) -Quiet
            $script:sharedMistakeControl = $true
        }
        Assert-Rejected $Name $Pattern { Assert-WorkerNoticeOrigins }
    }
}

function Get-Row($Index, [string]$Component) {
    $found = @($Index['components'] | Where-Object { $_['component'] -ceq $Component })
    if ($found.Count -ne 1) { throw "The fake worker notice index does not have one row for '$Component'." }
    $found[0]
}

function Move-IndexFile($Index, [string]$Path, [string]$From, [string]$To) {
    $source = Get-Row $Index $From
    if ($Path -cnotin @($source['files'])) { throw "The row of $From does not list '$Path'." }
    $source['files'] = @($source['files'] | Where-Object { $_ -cne $Path })
    $destination = Get-Row $Index $To
    $destination['files'] = @($destination['files']) + $Path
}

# Controls: the package as built passes both checks.
Assert-ConformancePackageNotices $PackageRoot $Expected -Quiet
$summary = Assert-WorkerNoticeOrigins
$originalIndexText = [IO.File]::ReadAllText($indexPath)
$libraryLicense = '.NET Library License'
$perFilePaths = @("${scope}Microsoft.DiaSymReader.Native.amd64.dll", "${scope}coreclr.dll")
if ((($summary.PerFile | Sort-Object) -join '|') -cne (($perFilePaths | Sort-Object) -join '|')) {
    throw "The fake worker's files under per-file terms are not the two that these gates exercise: $($summary.PerFile -join ', ')."
}
$controlIndex = $originalIndexText | ConvertFrom-Json -AsHashtable
$libraryText = [string](Get-Row $controlIndex $runtimeKey)['perFileLicenses']["${scope}coreclr.dll"]['licenseFile']
$mitText = [string]@((Get-Row $controlIndex $hostKey)['licenseFiles'])[0]
$noticeText = [string]@((Get-Row $controlIndex $runtimeKey)['noticeFiles'])[0]
$diagnosticSource = 'System.Diagnostics.DiagnosticSource.dll'
$serverIndex = Get-Content -LiteralPath (Join-Path $PackageRoot 'server/licenses/index.json') -Raw | ConvertFrom-Json -AsHashtable
$serverDiagnosticRows = @($serverIndex['components'] | Where-Object { $_.Contains('files') -and $diagnosticSource -cin @($_['files']) })
if ($serverDiagnosticRows.Count -ne 1 -or $serverDiagnosticRows[0]['component'] -cnotlike 'System.Diagnostics.DiagnosticSource/*' -or
    (Get-FileSha256 (Join-Path $PackageRoot "server/$diagnosticSource")) -ceq (Get-FileSha256 (Join-Path $PackageRoot "$scope$diagnosticSource"))) {
    throw "The control for $diagnosticSource failed: the server must take it from its NuGet package and the fake worker another file from the runtime pack."
}
Write-Host ("Checked the owner of each of the fake worker's $($summary.Files) files against its composition record and the reviewed archive of ${runtimeKey}: " +
    "$($summary.Runtime) from the pack, $($summary.Native) of them native and $($summary.PerFile.Count) under per-file terms, the apphost, and $($summary.Briosa) Briosa outputs. " +
    "The index names $($summary.Texts.Count) texts, $(@($summary.Texts | Where-Object { $_ -clike 'server/*' }).Count) of them held by the nested server package.")

# The package against the independent build.
$unowned = [Text.Encoding]::UTF8.GetBytes('A file that no publish wrote.')
Invoke-WithFile "${scope}NoticeGate.Unowned.dll" $unowned {
    Assert-Rejected 'fake worker file that the independent build did not publish' "Conformance package inventory differs: unexpected 'fake-worker/NoticeGate.Unowned.dll'*" {
        Assert-ConformancePackageNotices $PackageRoot $Expected -Quiet
    }
}
Invoke-WithFile 'server/NoticeGate.Unowned.dll' $unowned {
    Assert-Rejected 'file added to the nested server package' "Conformance package inventory differs: unexpected 'server/NoticeGate.Unowned.dll'*" {
        Assert-ConformancePackageNotices $PackageRoot $Expected -Quiet
    }
}
Invoke-WithFile 'runner/NoticeGate.Hidden.txt' $unowned -Hidden {
    Assert-Rejected 'hidden file outside the fake worker and the server package' "Conformance package inventory differs: unexpected 'runner/NoticeGate.Hidden.txt'*" {
        Assert-ConformancePackageNotices $PackageRoot $Expected -Quiet
    }
}
Invoke-WithFile "${scope}clrjit.dll" $null {
    Assert-Rejected 'fake worker file missing from the package' "Conformance package inventory differs: missing 'fake-worker/clrjit.dll'*" {
        Assert-ConformancePackageNotices $PackageRoot $Expected -Quiet
    }
}
Invoke-WithFile "${scope}Briosa.SmokeWorker.runtimeconfig.json" ([IO.File]::ReadAllBytes((Join-Path $PackageRoot "${scope}Briosa.SmokeWorker.runtimeconfig.json")) + [byte]0x20) {
    Assert-Rejected 'changed fake worker file' "Conformance package file digest differs*'fake-worker/Briosa.SmokeWorker.runtimeconfig.json'*" {
        Assert-ConformancePackageNotices $PackageRoot $Expected -Quiet
    }
}
Invoke-WithFile 'server/README.md' ([IO.File]::ReadAllBytes((Join-Path $PackageRoot 'server/README.md')) + [byte]0x0A) {
    Assert-Rejected 'changed file of the nested server package' "Conformance package file digest differs*'server/README.md'*" {
        Assert-ConformancePackageNotices $PackageRoot $Expected -Quiet
    }
}
Invoke-WithFile $libraryText $null {
    Assert-Rejected "missing $libraryLicense text of the fake worker" "Conformance package inventory differs: missing '$libraryText'*" {
        Assert-ConformancePackageNotices $PackageRoot $Expected -Quiet
    }
}
$alteredText = [IO.File]::ReadAllBytes((Join-Path $PackageRoot $libraryText)) + [Text.Encoding]::UTF8.GetBytes("Other terms.`n")
Invoke-WithFile $libraryText $alteredText {
    Assert-Rejected "altered $libraryLicense text of the fake worker" "Packaged rights text differs from its content-addressed name: '$libraryText'*" {
        Assert-ConformancePackageNotices $PackageRoot $Expected -Quiet
    }
    # The same altered text in both builds: the expectation holds its digest.
    $sameStaged = Get-Expectation @{ $libraryText = (Get-FileHash -LiteralPath (Join-Path $PackageRoot $libraryText)).Hash }
    Assert-Rejected "altered $libraryLicense text staged identically in both builds" "Packaged rights text differs from its content-addressed name: '$libraryText'*" {
        Assert-ConformancePackageNotices $PackageRoot $sameStaged -Quiet
    }
    Assert-Rejected "altered $libraryLicense text against the reviewed evidence" "Required text '$libraryText' of $runtimeKey differs from its content-addressed name*" {
        Assert-WorkerNoticeOrigins
    }
}
$movedIndex = $originalIndexText | ConvertFrom-Json -AsHashtable
Move-IndexFile $movedIndex "${scope}Briosa.Worker.Control.dll" 'Briosa' $runtimeKey
Invoke-WithFile 'licenses/index.json' ([Text.Encoding]::UTF8.GetBytes(($movedIndex | ConvertTo-Json -Depth 20).Replace("`r`n", "`n") + "`n")) {
    Assert-Rejected 'fake worker notice index that differs from the independent build' 'Fake worker notice index differs*' {
        Assert-ConformancePackageNotices $PackageRoot $Expected -Quiet
    }
}
Invoke-WithFile 'licenses/index.json' $null {
    Assert-Rejected 'conformance package without a fake worker notice index' 'Fake worker notice index differs*' {
        Assert-ConformancePackageNotices $PackageRoot $Expected -Quiet
    }
    Assert-Rejected 'conformance package without a fake worker notice index, by its origins' 'The conformance package has no notice index for the fake worker.' {
        Assert-WorkerNoticeOrigins
    }
}
$guideText = [IO.File]::ReadAllText((Join-Path $PackageRoot 'licenses/README.md'))
foreach ($case in 'missing', 'weakened') {
    $changed = if ($case -ceq 'missing') { $guideText.Substring(0, $guideText.IndexOf('## Microsoft components', [StringComparison]::Ordinal)) }
    else { $guideText.Replace('must not be distributed on their own', 'may be distributed on their own') }
    if ($changed -ceq $guideText) { throw "The $case guide case did not change the guide." }
    Invoke-WithFile 'licenses/README.md' ([Text.Encoding]::UTF8.GetBytes($changed)) {
        $sameStaged = Get-Expectation @{ 'licenses/README.md' = (Get-FileHash -LiteralPath (Join-Path $PackageRoot 'licenses/README.md')).Hash }
        Assert-Rejected "fake worker guide with a $case Microsoft components section in both builds" 'Packaged notice guide lacks the Microsoft components section*' {
            Assert-ConformancePackageNotices $PackageRoot $sameStaged -Quiet
        }
    }
}

# Ownership without the checksums: a file that files.sha256 and the independent build both
# name, and that no row of the index owns.
$checksums = [IO.File]::ReadAllText((Join-Path $PackageRoot 'files.sha256'))
Invoke-WithFile "${scope}NoticeGate.Unowned.dll" $unowned {
    $digest = (Get-FileHash -LiteralPath (Join-Path $PackageRoot "${scope}NoticeGate.Unowned.dll")).Hash
    Invoke-WithFile 'files.sha256' ([Text.Encoding]::UTF8.GetBytes($checksums + "$digest  ${scope}NoticeGate.Unowned.dll`n")) {
        $sameStaged = Get-Expectation @{
            "${scope}NoticeGate.Unowned.dll" = $digest
            'files.sha256' = (Get-FileHash -LiteralPath (Join-Path $PackageRoot 'files.sha256')).Hash
        }
        Assert-ConformancePackageNotices $PackageRoot $sameStaged -Quiet
        Assert-Rejected 'fake worker file that the checksum list names and no component owns' "Fake worker file 'fake-worker/NoticeGate.Unowned.dll' has no owner in the notice index." {
            Assert-WorkerNoticeOrigins
        }
    }
}
Invoke-WithFile $libraryText $null {
    Assert-Rejected "missing $libraryLicense text against the reviewed evidence" "Required text '$libraryText' of $runtimeKey is missing from the package." {
        Assert-WorkerNoticeOrigins
    }
}

# The files themselves against the reviewed archive and the reviewed apphost.
Invoke-WithFile "$scope$diagnosticSource" ([IO.File]::ReadAllBytes((Join-Path $PackageRoot "server/$diagnosticSource"))) {
    Assert-Rejected "the server's $diagnosticSource staged as the fake worker's" "Fake worker file 'fake-worker/$diagnosticSource' is not the file of that name in the reviewed archive of $runtimeKey." {
        Assert-WorkerNoticeOrigins
    }
}
Invoke-WithFile "${scope}Briosa.SmokeWorker.exe" ([IO.File]::ReadAllBytes((Join-Path $PackageRoot 'server/Briosa.Server.exe'))) {
    Assert-Rejected "the server's apphost staged as the fake worker's" "Fake worker apphost 'fake-worker/Briosa.SmokeWorker.exe' does not name its assembly 'Briosa.SmokeWorker.dll'." {
        Assert-WorkerNoticeOrigins
    }
}
$changedHost = [IO.File]::ReadAllBytes((Join-Path $PackageRoot "${scope}Briosa.SmokeWorker.exe"))
$hostReader = [Reflection.PortableExecutable.PEReader]::new([IO.MemoryStream]::new($changedHost))
try { $hostCode = @($hostReader.PEHeaders.SectionHeaders | Where-Object Name -CEQ '.text')[0].PointerToRawData }
finally { $hostReader.Dispose() }
$changedHost[$hostCode] = $changedHost[$hostCode] -bxor 0xFF
Invoke-WithFile "${scope}Briosa.SmokeWorker.exe" $changedHost {
    Assert-Rejected 'fake worker apphost with other code' "Fake worker apphost 'fake-worker/Briosa.SmokeWorker.exe' does not have the reviewed code of $hostKey." {
        Assert-WorkerNoticeOrigins
    }
}
$depsPath = "${scope}Briosa.SmokeWorker.deps.json"
$depsWithPackage = [IO.File]::ReadAllText((Join-Path $PackageRoot $depsPath)) | ConvertFrom-Json -AsHashtable
$depsWithPackage['libraries']['NoticeGate.Package/1.0.0'] = [ordered]@{ type = 'package'; serviceable = $true; sha512 = '' }
Invoke-WithFile $depsPath ([Text.Encoding]::UTF8.GetBytes(($depsWithPackage | ConvertTo-Json -Depth 20))) {
    Assert-Rejected 'fake worker composed with a NuGet package that these gates do not review' "The fake worker's composition record lists 'NoticeGate.Package/1.0.0' of type 'package'*" {
        Assert-WorkerNoticeOrigins
    }
}

# A mapping to the wrong component, made alike by both builds.
Test-SharedMistake "fake worker's $diagnosticSource mapped to the NuGet package as in the server" "Fake worker file 'fake-worker/$diagnosticSource' is mapped to '$($serverDiagnosticRows[0]['component'])', but it comes from '$runtimeKey'." {
    param($index)
    $runtime = Get-Row $index $runtimeKey
    $runtime['files'] = @($runtime['files'] | Where-Object { $_ -cne "$scope$diagnosticSource" })
    $row = $serverDiagnosticRows[0] | ConvertTo-Json -Depth 20 | ConvertFrom-Json -AsHashtable
    $row['files'] = @("$scope$diagnosticSource")
    foreach ($list in 'licenseFiles', 'noticeFiles') { $row[$list] = @($row[$list] | Where-Object { $_ } | ForEach-Object { "server/$_" }) }
    if ($row['declaredLicenseFile']) { $row['declaredLicenseFile'] = "server/$($row['declaredLicenseFile'])" }
    $index['components'] = @($index['components']) + $row
}
Test-SharedMistake 'fake worker apphost mapped to Briosa' "Fake worker file 'fake-worker/Briosa.SmokeWorker.exe' is mapped to 'Briosa', but it comes from '$hostKey'." {
    param($index)
    Move-IndexFile $index "${scope}Briosa.SmokeWorker.exe" $hostKey 'Briosa'
}
Test-SharedMistake 'fake worker apphost mapped to the runtime pack' "Fake worker file 'fake-worker/Briosa.SmokeWorker.exe' is mapped to '$runtimeKey', but it comes from '$hostKey'." {
    param($index)
    Move-IndexFile $index "${scope}Briosa.SmokeWorker.exe" $hostKey $runtimeKey
}
Test-SharedMistake 'Briosa.Worker.Control.dll of the fake worker mapped to the runtime pack' "Fake worker file 'fake-worker/Briosa.Worker.Control.dll' is mapped to '$runtimeKey', but it comes from 'Briosa'." {
    param($index)
    Move-IndexFile $index "${scope}Briosa.Worker.Control.dll" 'Briosa' $runtimeKey
}
Test-SharedMistake 'coreclr.dll of the fake worker mapped to Briosa' "Fake worker file 'fake-worker/coreclr.dll' is mapped to 'Briosa', but it comes from '$runtimeKey'." {
    param($index)
    Move-IndexFile $index "${scope}coreclr.dll" $runtimeKey 'Briosa'
    (Get-Row $index $runtimeKey)['perFileLicenses'].Remove("${scope}coreclr.dll")
}
Test-SharedMistake 'fake worker runtime pack row under a version that the evidence does not review' "Fake worker file 'fake-worker/*' is mapped to '$runtimeId/10.0.0', but it comes from '$runtimeKey'." {
    param($index)
    (Get-Row $index $runtimeKey)['component'] = "$runtimeId/10.0.0"
}
Test-SharedMistake 'fake worker file owned by two components' "Fake worker file 'fake-worker/hostfxr.dll' has two owners in the notice index*" {
    param($index)
    $briosa = Get-Row $index 'Briosa'
    $briosa['files'] = @($briosa['files']) + "${scope}hostfxr.dll"
}
Test-SharedMistake 'fake worker index row for a file that is not shipped' "The notice index lists 'fake-worker/NoticeGate.Absent.dll', which the fake worker does not ship." {
    param($index)
    $runtime = Get-Row $index $runtimeKey
    $runtime['files'] = @($runtime['files']) + "${scope}NoticeGate.Absent.dll"
}
Test-SharedMistake 'fake worker index row for a component that ships nothing' "Unreviewed component 'NoticeGate.Empty/1.0.0' in the fake worker notice index." {
    param($index)
    $index['components'] = @($index['components']) + [ordered]@{
        component = 'NoticeGate.Empty/1.0.0'; declaredLicense = 'MIT'; licenseFiles = @($mitText); noticeFiles = @(); files = @() }
}
Test-SharedMistake 'fake worker notice index under another scope' 'The fake worker notice index has another schema version or scope.' {
    param($index)
    $index['scope'] = 'server/'
}

# The terms of the two native files that are not under the pack's MIT declaration.
foreach ($path in $perFilePaths) {
    $name = $path.Substring($scope.Length)
    Test-SharedMistake "$name of the fake worker without its $libraryLicense terms" "Fake worker file '$path' is under the $libraryLicense, but the notice index gives it no per-file terms." {
        param($index)
        (Get-Row $index $runtimeKey)['perFileLicenses'].Remove($path)
    }
    Test-SharedMistake "$name of the fake worker with the pack's MIT text as its terms" "The per-file terms of fake worker file '$path' are not the reviewed text of the $libraryLicense." {
        param($index)
        (Get-Row $index $runtimeKey)['perFileLicenses'][$path]['licenseFile'] = $mitText
    }
    Test-SharedMistake "$name of the fake worker under terms of another name" "The per-file terms of fake worker file '$path' are not the reviewed text of the $libraryLicense." {
        param($index)
        (Get-Row $index $runtimeKey)['perFileLicenses'][$path]['license'] = 'MIT'
    }
}
Test-SharedMistake "per-file terms for a fake worker file that the evidence leaves under MIT" "The notice index gives per-file terms to 'fake-worker/clrjit.dll'*" {
    param($index)
    $perFile = (Get-Row $index $runtimeKey)['perFileLicenses']
    $perFile["${scope}clrjit.dll"] = [ordered]@{ license = $libraryLicense; licenseFile = $libraryText; source = $perFile["${scope}coreclr.dll"]['source'] }
}

# The texts that each row must name.
foreach ($component in $runtimeKey, $hostKey) {
    $label = if ($component -ceq $runtimeKey) { 'runtime pack' } else { 'apphost' }
    Test-SharedMistake "fake worker $label row without the pack's third-party notices" "The license and notice texts of $component in the fake worker notice index are not the reviewed texts of $runtimeKey." {
        param($index)
        (Get-Row $index $component)['noticeFiles'] = @()
    }
    Test-SharedMistake "fake worker $label row without the pack's license" "The license and notice texts of $component in the fake worker notice index are not the reviewed texts of $runtimeKey." {
        param($index)
        $row = Get-Row $index $component
        $row['licenseFiles'] = @($row['licenseFiles'] | Where-Object { $_ -cne $mitText })
    }
}
Test-SharedMistake "fake worker runtime pack row with the pack's notices as a license" "The license and notice texts of $runtimeKey in the fake worker notice index are not the reviewed texts of $runtimeKey." {
    param($index)
    $row = Get-Row $index $runtimeKey
    $row['licenseFiles'] = @($row['licenseFiles']) + $noticeText
}
Test-SharedMistake 'fake worker runtime pack row naming a text outside the package' "The row of $runtimeKey names '../LICENSE.txt', which is not a rights text of this package." {
    param($index)
    $row = Get-Row $index $runtimeKey
    $row['licenseFiles'] = @($row['licenseFiles']) + '../LICENSE.txt'
}
Test-SharedMistake "Briosa outputs of the fake worker under the pack's MIT text" 'The Briosa row of the fake worker notice index does not name the reviewed Apache-2.0 text*' {
    param($index)
    (Get-Row $index 'Briosa')['licenseFiles'] = @($mitText)
}

# The package is as it was built.
Assert-ConformancePackageNotices $PackageRoot $Expected -Quiet
[void](Assert-WorkerNoticeOrigins)
if ($failures.Count) { throw "Notice regressions not rejected: $($failures -join '; ')" }
Write-Host "Refused every changed owner, file and text of the fake worker's notice index, and left the package as built."
