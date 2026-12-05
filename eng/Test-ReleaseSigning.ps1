[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$temporaryBase = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$root = Join-Path $temporaryBase ('briosa-signing-tests-' + [Guid]::NewGuid().ToString('N'))
$null = [IO.Directory]::CreateDirectory($root)
$global:BriosaSigningFixtureKey = [Security.Cryptography.RSA]::Create(3072)
$global:BriosaSigningWrongKey = [Security.Cryptography.RSA]::Create(3072)
$global:BriosaSigningFixtureKeyId = 'https://fixture.vault.azure.net/keys/catalog/11111111111111111111111111111111'
$global:BriosaSigningFixtureFailure = $false
$global:BriosaSigningFixtureWrongKey = $false
function Assert-Fails([scriptblock]$Action, [string]$Message) {
    $failed = $false
    try { & $Action | Out-Null } catch { $failed = $true }
    if (-not $failed) { throw $Message }
}
function Assert-FailsWith([scriptblock]$Action, [string]$Pattern, [string]$Message) {
    $failure = $null
    try { & $Action | Out-Null } catch { $failure = $_.Exception.Message }
    if ($null -eq $failure) { throw $Message }
    if ($failure -notlike $Pattern) { throw "$Message It failed with '$failure' instead." }
}
# This process-local fake exercises the actual CLI adapter without Azure credentials.
function global:az {
    $arguments = @($args)
    if ($global:BriosaSigningFixtureFailure) { $global:LASTEXITCODE = 1; return }
    if ($arguments[0] -ne 'keyvault' -or $arguments[1] -ne 'key' -or $arguments[2] -ne 'sign' -or
        $arguments[[Array]::IndexOf($arguments, '--algorithm') + 1] -cne 'PS256' -or
        $arguments[[Array]::IndexOf($arguments, '--id') + 1] -cne $global:BriosaSigningFixtureKeyId) { throw 'Incorrect vault signing request.' }
    $digest = [Convert]::FromBase64String($arguments[[Array]::IndexOf($arguments, '--digest') + 1])
    $signer = if ($global:BriosaSigningFixtureWrongKey) { $global:BriosaSigningWrongKey } else { $global:BriosaSigningFixtureKey }
    $signature = $signer.SignHash($digest, [Security.Cryptography.HashAlgorithmName]::SHA256, [Security.Cryptography.RSASignaturePadding]::Pss)
    $global:LASTEXITCODE = 0
    @{keyId=$global:BriosaSigningFixtureKeyId;algorithm='PS256';signature=[Convert]::ToBase64String($signature).TrimEnd('=').Replace('+','-').Replace('/','_')} | ConvertTo-Json -Compress
}
try {
    Import-Module (Join-Path $PSScriptRoot 'ReleasePackageSigning.psm1') -Force
    Assert-ServerCompatibilityMetadata ([pscustomobject]@{schemaVersion=2})
    Assert-ServerCompatibilityMetadata ([pscustomobject]@{schemaVersion=3;compatibility=@{major=1;revision=0}})
    foreach ($bad in @($null, @{major=0;revision=0}, @{major=1;revision=-1}, @{major='1';revision=0},
        @{major=1;revision=$true}, @{major=1;revision=4294967296})) {
        Assert-Fails { Assert-ServerCompatibilityMetadata ([pscustomobject]@{schemaVersion=3;compatibility=$bad}) } 'Invalid compatibility metadata was accepted.'
    }
    $catalog = Join-Path $root 'catalog.json'
    $publicKey = Join-Path $root 'public.pem'
    [IO.File]::WriteAllText($catalog, '{"schemaVersion":1,"packages":[]}')
    [IO.File]::WriteAllText($publicKey, $global:BriosaSigningFixtureKey.ExportSubjectPublicKeyInfoPem())
    & "$PSScriptRoot/Sign-ReleaseCatalog.ps1" -CatalogPath $catalog -AzureKeyId $global:BriosaSigningFixtureKeyId -PublicKeyPath $publicKey -ValidDays 30
    & "$PSScriptRoot/Test-CatalogSignature.ps1" -CatalogPath $catalog -PublicKeyPath $publicKey
    $prior = [IO.File]::ReadAllText("$catalog.signature.json")
    $global:BriosaSigningFixtureFailure = $true
    Assert-Fails { & "$PSScriptRoot/Sign-ReleaseCatalog.ps1" -CatalogPath $catalog -AzureKeyId $global:BriosaSigningFixtureKeyId -PublicKeyPath $publicKey } 'Vault failure was accepted.'
    $global:BriosaSigningFixtureFailure = $false
    $global:BriosaSigningFixtureWrongKey = $true
    Assert-Fails { & "$PSScriptRoot/Sign-ReleaseCatalog.ps1" -CatalogPath $catalog -AzureKeyId $global:BriosaSigningFixtureKeyId -PublicKeyPath $publicKey } 'Wrong signing key was accepted.'
    $global:BriosaSigningFixtureWrongKey = $false
    if ([IO.File]::ReadAllText("$catalog.signature.json") -cne $prior) { throw 'Failed signing overwrote the previous envelope.' }
    Assert-Fails { & "$PSScriptRoot/Sign-ReleaseCatalog.ps1" -CatalogPath $catalog -AzureKeyId 'https://fixture.vault.azure.net/keys/catalog' -PublicKeyPath $publicKey } 'Unversioned vault key was accepted.'
    [IO.File]::AppendAllText($catalog, "`n")
    Assert-Fails { & "$PSScriptRoot/Test-CatalogSignature.ps1" -CatalogPath $catalog -PublicKeyPath $publicKey } 'Changed catalog bytes were accepted.'
    & "$PSScriptRoot/Sign-ReleaseCatalog.ps1" -CatalogPath $catalog -AzureKeyId $global:BriosaSigningFixtureKeyId -PublicKeyPath $publicKey -ValidDays 1 -IssuedAt ([DateTimeOffset]::UtcNow.AddDays(-2).ToUnixTimeSeconds())
    Assert-Fails { & "$PSScriptRoot/Test-CatalogSignature.ps1" -CatalogPath $catalog -PublicKeyPath $publicKey } 'Expired signature was accepted.'

    $name = 'briosa-0.0.0-signing-test-sa-2099.1.0101.1-win-x64'
    $tree = Join-Path $root "source/$name"
    $null = [IO.Directory]::CreateDirectory($tree)
    foreach ($leaf in @('Briosa.Server.exe','Briosa.Worker.exe','ThirdParty.dll')) { [IO.File]::WriteAllText((Join-Path $tree $leaf), 'Inert signing test fixture.') }
    $null = [IO.Directory]::CreateDirectory((Join-Path $tree 'support files'))
    [IO.File]::WriteAllText((Join-Path $tree 'support files/readme.txt'), 'Nested archive fixture.')
    # The server package's descriptor set is data: never signed, kept byte for byte.
    $null = [IO.Directory]::CreateDirectory((Join-Path $tree 'descriptor'))
    $descriptorBytes = [byte[]](0x0a, 0x0c, 0x0a, 0x0a, 0x62, 0x72, 0x69, 0x6f, 0x73, 0x61, 0x0d, 0x0a, 0x00, 0xff)
    [IO.File]::WriteAllBytes((Join-Path $tree 'descriptor/briosa.protoset'), $descriptorBytes)
    $manifest =@{schemaVersion=2;artifactName=$name;briosaVersion='0.0.0-signing-test';spatialAnalyzerTarget='2099.1.0101.1';runtimeIdentifier='win-x64'} | ConvertTo-Json
    [IO.File]::WriteAllText((Join-Path $tree 'manifest.json'), $manifest)
    $lines = Get-ChildItem $tree -File -Recurse | ForEach-Object { "$((Get-FileHash -LiteralPath $_.FullName).Hash)  $([IO.Path]::GetRelativePath($tree, $_.FullName).Replace('\', '/'))" }
    [IO.File]::WriteAllText((Join-Path $tree 'files.sha256'), ($lines -join "`n") + "`n")
    $zip = Join-Path $root "$name.zip"
    [IO.Compression.ZipFile]::CreateFromDirectory((Split-Path -Parent $tree), $zip)
    [IO.File]::WriteAllText("$zip.sha256", "$((Get-FileHash -LiteralPath $zip).Hash)  $name.zip`n")
    [IO.File]::WriteAllText((Join-Path $root "$name.provenance.json"), $manifest)
    $staging = Join-Path $root 'staging'
    & "$PSScriptRoot/Prepare-SignedPackage.ps1" -PackagePath $zip -OutputDirectory $staging
    $selected = @(Get-Content (Join-Path $staging 'authenticode-files.txt'))
    if ($selected.Count -ne 2 -or ($selected -match 'ThirdParty|protoset')) { throw 'Signing included third-party content or data, or omitted entry points.' }
    # A package with the Briosa CLI at its root (SA 2026.1.0529.7, #445; SA 2024.1.0508.5, #447):
    # its two first-party files are signed, its two third-party assemblies keep their own publishers' state.
    $cliTree = Join-Path $root "cli/$name"
    $null = [IO.Directory]::CreateDirectory($cliTree)
    foreach ($leaf in 'manifest.json', 'Briosa.Server.exe', 'Briosa.Worker.exe') {
        Copy-Item -LiteralPath (Join-Path $tree $leaf) -Destination $cliTree
    }
    foreach ($leaf in 'Briosa.Cli.exe', 'Briosa.Cli.dll', 'ModelContextProtocol.Core.dll', 'Microsoft.Extensions.AI.Abstractions.dll') {
        [IO.File]::WriteAllText((Join-Path $cliTree $leaf), 'Inert signing test fixture.')
    }
    $cliSelection = @(Get-ReleaseSigningFiles $cliTree | ForEach-Object Name | Sort-Object -CaseSensitive)
    if (($cliSelection -join ',') -cne 'Briosa.Cli.dll,Briosa.Cli.exe,Briosa.Server.exe,Briosa.Worker.exe') {
        throw "Signing selection for the CLI package differs: $($cliSelection -join ',')."
    }
    # The release workflow requires the CLI's two files signed in the archive of both targets.
    # Unsigned, missing, or third-party, each is refused; a package without the CLI, such
    # as an earlier server package, still passes the common selection.
    $cliFiles = @('Briosa.Cli.exe', 'Briosa.Cli.dll')
    Assert-FailsWith { Assert-ReleaseFileSignatures $cliTree 'Fixture' $cliFiles } 'Missing, invalid, untimestamped, or unexpected-publisher signature: Briosa.Cli.exe' 'An unsigned CLI was accepted.'
    Assert-FailsWith { Assert-ReleaseFileSignatures $tree 'Fixture' $cliFiles } 'Missing first-party release file: Briosa.Cli.exe' 'A package without the CLI satisfied the CLI signature requirement.'
    Assert-FailsWith { Assert-ReleaseFileSignatures $cliTree 'Fixture' @('ModelContextProtocol.Core.dll') } 'Release file is not one Briosa signs: ModelContextProtocol.Core.dll' 'A third-party file was required to carry the Briosa signature.'
    Assert-FailsWith { Assert-ReleaseFileSignatures $cliTree 'Fixture' @('../Briosa.Cli.exe') } 'Missing first-party release file: ../Briosa.Cli.exe' 'A path outside the package satisfied the signature requirement.'
    if (@(Get-ReleaseSigningFiles $tree | Where-Object Name -Like 'Briosa.Cli*').Count -ne 0) { throw 'The package without the CLI selected a CLI file.' }
    Assert-Fails { & "$PSScriptRoot/Complete-SignedPackage.ps1" -PackageRoot (Join-Path $staging $name) -OutputDirectory (Join-Path $root 'signed') -ExpectedPublisher 'Fixture' } 'Unsigned product could be finalized.'
    # Exercise archive finalization separately from production certificate access.
    Import-Module "$PSScriptRoot/ReleasePackageSigning.psm1" -Force
    $repacked = Join-Path $root "repacked/$name.zip"
    $null = [IO.Directory]::CreateDirectory((Split-Path -Parent $repacked))
    New-ReleaseArchive -PackageRoot $tree -ArchivePath $repacked
    $archive = [IO.Compression.ZipFile]::OpenRead($repacked)
    try {
        if ($archive.Entries.Count -ne 7) { throw 'Repacked archive omitted files.' }
        $descriptorEntry = $archive.GetEntry("$name/descriptor/briosa.protoset")
        if (-not $descriptorEntry) { throw 'Repacked archive omitted the descriptor set.' }
        $descriptorStream = $descriptorEntry.Open()
        try {
            $copied = [IO.MemoryStream]::new()
            $descriptorStream.CopyTo($copied)
            if ([Convert]::ToHexString($copied.ToArray()) -cne [Convert]::ToHexString($descriptorBytes)) { throw 'Repacking changed the descriptor set.' }
        } finally { $descriptorStream.Dispose() }
        foreach ($entry in $archive.Entries) {
            if ($entry.LastWriteTime.ToString('yyyy-MM-dd HH:mm:ss') -cne '1980-01-01 00:00:00') { throw 'Archive timestamp is not normalized.' }
        }
        if (-not $archive.GetEntry("$name/support files/readme.txt")) { throw 'Nested archive path was not preserved.' }
    } finally { $archive.Dispose() }
    $repackedHash = (Get-FileHash -LiteralPath $repacked).Hash
    Assert-Fails { New-ReleaseArchive -PackageRoot $tree -ArchivePath $repacked } 'Existing archive was overwritten.'
    if ((Get-FileHash -LiteralPath $repacked).Hash -cne $repackedHash) { throw 'Existing archive changed after rejected overwrite.' }
    [IO.File]::WriteAllText("$repacked.sha256", "$repackedHash  $name.zip`n")
    [IO.File]::WriteAllText((Join-Path (Split-Path -Parent $repacked) "$name.provenance.json"), $manifest)
    & "$PSScriptRoot/Prepare-SignedPackage.ps1" -PackagePath $repacked -OutputDirectory (Join-Path $root 'repacked-verification')
    [IO.File]::AppendAllText((Join-Path $staging "$name/Briosa.Server.exe"), 'corruption')
    Import-Module "$PSScriptRoot/ReleasePackageSigning.psm1" -Force
    Assert-Fails { Assert-ReleaseChecksums (Join-Path $staging $name) } 'Corrupt internal payload accepted.'
    $malicious = Join-Path $root "bad/$name.zip"
    $null = [IO.Directory]::CreateDirectory((Split-Path -Parent $malicious))
    $archive = [IO.Compression.ZipFile]::Open($malicious, [IO.Compression.ZipArchiveMode]::Create)
    try { $null = $archive.CreateEntry("$name/../../escape.txt") } finally { $archive.Dispose() }
    [IO.File]::WriteAllText("$malicious.sha256", "$((Get-FileHash -LiteralPath $malicious).Hash)  $name.zip`n")
    Assert-Fails { & "$PSScriptRoot/Prepare-SignedPackage.ps1" -PackagePath $malicious -OutputDirectory (Join-Path $root 'bad-staging') } 'Archive traversal was accepted.'
    if (Test-Path -LiteralPath (Join-Path $root 'escape.txt')) { throw 'Unsafe archive wrote outside staging.' }
    Write-Host 'Signing adapter, pinned-key verification, failure preservation, expiry, checksums, archive round-trip and containment, CLI signing selection and required CLI signatures, and unsigned-release rejection passed.'
} finally {
    Remove-Item Function:\az
    $global:BriosaSigningFixtureKey.Dispose()
    $global:BriosaSigningWrongKey.Dispose()
    $resolvedRoot = [IO.Path]::GetFullPath($root)
    if (-not $resolvedRoot.StartsWith($temporaryBase, [StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe test cleanup path.' }
    Remove-Item -LiteralPath $resolvedRoot -Recurse -Force
}
