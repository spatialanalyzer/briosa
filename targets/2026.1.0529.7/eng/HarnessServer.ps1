function Start-HarnessServer {
    param(
        [Parameter(Mandatory)][hashtable]$ProcessArguments,
        [Parameter(Mandatory)][System.Collections.IDictionary]$EnvironmentValues
    )

    # Stage only the base settings. The explicit environment and content root
    # exclude developer secrets and settings files selected by the caller.
    $settingsRoot = Join-Path (Split-Path -Parent $ProcessArguments.RedirectStandardOutput) "server-settings"
    New-Item -ItemType Directory -Path $settingsRoot | Out-Null
    Copy-Item -LiteralPath (Join-Path $ProcessArguments.WorkingDirectory "appsettings.json") -Destination $settingsRoot
    $ProcessArguments.ArgumentList += @("--environment=Production", "--contentRoot=`"$settingsRoot`"")

    # .NET normalizes double underscores to colons and strips host prefixes.
    # Clear all inherited spellings before supplying the harness's own values.
    $childValues = @{}
    foreach ($name in [Environment]::GetEnvironmentVariables().Keys) {
        $configurationKey = $name -replace '^(DOTNET_|ASPNETCORE_)', '' -replace '__', ':'
        if ($configurationKey -match '^Briosa:SpatialAnalyzer:Identity:(ActivatedSdk|ConnectedSpatialAnalyzer):OperatorAttestation(?::|$)') {
            $childValues[$name] = $null
        }
    }
    foreach ($entry in $EnvironmentValues.GetEnumerator()) {
        $childValues[$entry.Key] = $entry.Value
    }

    # Use a scoped environment so this also works on PowerShell 7 versions
    # before Start-Process supported a child-specific environment parameter.
    $previousValues = @{}
    try {
        foreach ($entry in $childValues.GetEnumerator()) {
            $previousValues[$entry.Key] = [Environment]::GetEnvironmentVariable($entry.Key)
            if ($null -eq $entry.Value) {
                Remove-Item -LiteralPath "Env:$($entry.Key)" -ErrorAction SilentlyContinue
            } else {
                [Environment]::SetEnvironmentVariable($entry.Key, $entry.Value)
            }
        }
        Start-Process @ProcessArguments
    }
    finally {
        foreach ($entry in $previousValues.GetEnumerator()) {
            if ($null -eq $entry.Value) {
                Remove-Item -LiteralPath "Env:$($entry.Key)" -ErrorAction SilentlyContinue
            } else {
                [Environment]::SetEnvironmentVariable($entry.Key, $entry.Value)
            }
        }
    }
}

function Assert-HarnessConnectedIdentity {
    param(
        [Parameter(Mandatory)][System.Collections.IDictionary]$Report,
        [Parameter(Mandatory)][string]$ClientName,
        [switch]$AllowAttestation
    )

    $identity = $Report["connected_spatial_analyzer_identity"]
    if ($identity -is [System.Collections.IDictionary]) {
        $source = $identity["source"]
        if ($source -is [string] -and
            ([string]::Equals($source, "RUNTIME_VERIFICATION", [StringComparison]::Ordinal) -or
                ($AllowAttestation -and [string]::Equals($source, "OPERATOR_ATTESTATION", [StringComparison]::Ordinal)))) {
            return
        }
    }
    throw "The $ClientName did not report an accepted connected SpatialAnalyzer identity source."
}
