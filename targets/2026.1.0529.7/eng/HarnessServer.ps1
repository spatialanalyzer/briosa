function Remove-HarnessFileAttestations {
    param(
        [System.Text.Json.Nodes.JsonObject]$Settings,
        [string[]]$Parents = @()
    )

    # The JSON provider joins nested property names with colons. It also
    # treats a colon already in a property name as a configuration delimiter.
    foreach ($entry in @($Settings.GetEnumerator())) {
        $segments = $Parents + $entry.Key
        $key = $segments -join ':'
        if ($key -match '^Briosa:SpatialAnalyzer:Identity:(ActivatedSdk|ConnectedSpatialAnalyzer):OperatorAttestation:(Version|Reference)(?::|\z)') {
            $null = $Settings.Remove($entry.Key)
        } elseif ($entry.Value -is [System.Text.Json.Nodes.JsonObject]) {
            Remove-HarnessFileAttestations -Settings $entry.Value -Parents $segments
        }
    }
}

function Start-HarnessServer {
    param(
        [Parameter(Mandatory)][hashtable]$ProcessArguments,
        [Parameter(Mandatory)][System.Collections.IDictionary]$EnvironmentValues
    )

    # Stage only the base settings. The explicit environment and content root
    # exclude developer secrets and settings files selected by the caller.
    $settingsRoot = Join-Path (Split-Path -Parent $ProcessArguments.RedirectStandardOutput) "server-settings"
    try {
        $json = Get-Content -LiteralPath (Join-Path $ProcessArguments.WorkingDirectory "appsettings.json") -Raw -ErrorAction Stop
        $jsonOptions = [System.Text.Json.JsonDocumentOptions]::new()
        $jsonOptions.AllowTrailingCommas = $true
        $jsonOptions.CommentHandling = [System.Text.Json.JsonCommentHandling]::Skip
        $settings = [System.Text.Json.Nodes.JsonNode]::Parse($json, $null, $jsonOptions).AsObject()
        Remove-HarnessFileAttestations -Settings $settings
        New-Item -ItemType Directory -Path $settingsRoot -ErrorAction Stop | Out-Null
        [IO.File]::WriteAllText((Join-Path $settingsRoot "appsettings.json"), $settings.ToJsonString())
    }
    catch {
        throw "Could not stage the harness server settings."
    }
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

function Get-HarnessGeneration {
    param(
        [Parameter(Mandatory)][System.Collections.IDictionary]$Report,
        [Parameter(Mandatory)][string]$Key
    )

    $generation = $Report[$Key]
    if (($generation -isnot [int] -and $generation -isnot [long]) -or
        $generation -le 0 -or $generation -gt [int]::MaxValue) {
        throw "The lifecycle report did not contain a valid $Key."
    }
    return [int]$generation
}
