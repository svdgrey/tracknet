param(
    [Parameter(Mandatory)][string] $Config,
    [string] $SecretsFile,
    [string] $OutputDirectory,
    [switch] $PublishOnly,
    [string] $ReuseImagesFrom,
    [switch] $BuildImages
)
$ErrorActionPreference = 'Stop'
if ($PublishOnly -and $ReuseImagesFrom) { throw 'Choose PublishOnly or ReuseImagesFrom.' }
if ($BuildImages -and ($PublishOnly -or $ReuseImagesFrom)) { throw 'BuildImages cannot be combined with PublishOnly or ReuseImagesFrom.' }
$root = [IO.Path]::GetFullPath("$PSScriptRoot/..")
$profilePath = (Resolve-Path -LiteralPath $Config).Path
$profile = Get-Content -LiteralPath $profilePath -Raw | ConvertFrom-Json -AsHashtable
$name = $profile.Name
if ($name -cnotmatch '^[a-z][a-z0-9-]{0,39}$') { throw 'Name must start with a lowercase letter and contain only lowercase letters, digits or hyphens (max 40).' }
if ($profile.Settings -isnot [System.Collections.IDictionary]) { throw 'Settings must be a JSON object.' }
if (!$SecretsFile) { $SecretsFile = Join-Path (Split-Path $profilePath) "$name.secrets.json" }
$SecretsFile = [IO.Path]::GetFullPath($SecretsFile)
if (!$OutputDirectory) { $OutputDirectory = Join-Path $root "outputs/compose/$name" }
$output = [IO.Path]::GetFullPath($OutputDirectory)

function Merge-Settings($target, $overlay) {
    foreach ($key in $overlay.Keys) {
        if ($overlay[$key] -is [System.Collections.IDictionary]) {
            if ($target[$key] -isnot [System.Collections.IDictionary]) { $target[$key] = @{} }
            Merge-Settings $target[$key] $overlay[$key]
        }
        else { $target[$key] = $overlay[$key] }
    }
}
function Read-EnvFile([string] $path) {
    $values = @{}
    foreach ($line in Get-Content -LiteralPath $path) {
        if ($line -match '^([A-Z][A-Z0-9_]*)=(.*)$') {
            $key = $matches[1]; $value = $matches[2]
            if ($value.StartsWith("'") -and $value.EndsWith("'")) { $value = $value.Substring(1, $value.Length - 2).Replace("\'", "'") }
            elseif ($value.StartsWith('"') -and $value.EndsWith('"')) { $value = $value.Substring(1, $value.Length - 2) }
            $values[$key] = $value
        }
    }
    return $values
}

$settings = Get-Content "$root/deployments/defaults.json" -Raw | ConvertFrom-Json -AsHashtable
Merge-Settings $settings $profile.Settings
$settings.Deployment = @{ Name = $name }
$registryImages = !$BuildImages -and !$PublishOnly -and !$ReuseImagesFrom
$previous = @{}
if ($registryImages) {
    $repository = [string]$settings.Images.Repository
    $tag = [string]$settings.Images.Tag
    if ($repository -cnotmatch '^ghcr\.io/[a-z0-9._-]+/[a-z0-9._-]+$' -or $tag -cnotmatch '^[a-zA-Z0-9_][a-zA-Z0-9_.-]{0,127}$') { throw 'Invalid Images:Repository or Images:Tag.' }
    foreach ($service in 'api','frontend','identity','vitex-proto2','vitex-legacy','teltonika','gl200','automate') {
        $previous[$service.Replace('-','_').ToUpperInvariant() + '_IMAGE'] = "$repository/${service}:$tag"
    }
    $previous.API_PORT = '8080'
    $settings.Deployment.PullLatest = $tag -eq 'last'
}
if (!$settings.Parameters) { $settings.Parameters = @{} }
if ($settings.ConnectionStrings -or @($settings.Parameters.Keys | Where-Object { $_ -match 'password|secret|key$|^tracknet$' }).Count) {
    throw 'Keep credentials in the separate secrets JSON, not in the installation profile.'
}
$origin = $null
if (![Uri]::TryCreate($settings.Parameters['public-origin'], [UriKind]::Absolute, [ref]$origin) -or $origin.Scheme -ne 'https' -or $origin.AbsolutePath -ne '/' -or $origin.Query -or $origin.Fragment -or $origin.UserInfo) {
    throw 'Parameters:public-origin must be an HTTPS origin without a path, query or credentials.'
}
$settings.Parameters['public-origin'] = $origin.GetLeftPart([UriPartial]::Authority)
$ports = @([int]$settings.Frontend.Port)
foreach ($collector in 'VitexLegacy','VitexProto2','Teltonika','Gl200') {
    if ($settings.Collectors[$collector].Enabled) {
        if (!$settings.Collectors.LegacyTimeZone) { throw 'Set Collectors:LegacyTimeZone to the confirmed legacy database time zone.' }
        [TimeZoneInfo]::FindSystemTimeZoneById($settings.Collectors.LegacyTimeZone) | Out-Null
        $ports += [int]$settings.Collectors[$collector].Port
    }
}
if ($settings.Collectors.Automate.Enabled) {
    if (!$settings.Collectors.Automate.DeviceTimeZone) { throw 'Set Collectors:Automate:DeviceTimeZone explicitly.' }
    [TimeZoneInfo]::FindSystemTimeZoneById($settings.Collectors.Automate.DeviceTimeZone) | Out-Null
    if ($settings.Collectors.Automate.WireProfile -cnotin 'V2p','Specification') { throw 'Invalid Automate WireProfile.' }
    $ports += [int]$settings.Collectors.Automate.Port
}
if (@($ports | Where-Object { $_ -lt 1 -or $_ -gt 65535 }).Count -or @($ports | Sort-Object -Unique).Count -ne $ports.Count) {
    throw 'Published ports must be distinct integers between 1 and 65535.'
}

$secrets = if (Test-Path -LiteralPath $SecretsFile) { Get-Content -LiteralPath $SecretsFile -Raw | ConvertFrom-Json -AsHashtable } else { @{} }
if (!$secrets.Parameters) { $secrets.Parameters = @{} }
if (@($secrets.Keys | Where-Object { $_ -notin 'Parameters','ConnectionStrings' }).Count) { throw 'Secrets file supports only Parameters and ConnectionStrings.' }
$generated = @('collector-connection-key')
if ($settings.Database.UseContainer) { $generated += 'postgres-password' }
elseif (!$secrets.ConnectionStrings.tracknet -and !$secrets.Parameters.tracknet) { throw 'External database requires ConnectionStrings:tracknet in the secrets file.' }
if ($settings.Identity.UseContainer) { $generated += 'identity-admin-password','identity-client-secret','identity-management-secret','identity-db-password' }
else {
    foreach ($key in 'auth-authority','identity-client-secret','identity-management-secret') {
        if (!$settings.Parameters[$key] -and !$secrets.Parameters[$key]) { throw "External identity requires Parameters:$key." }
    }
}
if ($settings.Geocoding.UseContainer -and !$settings.Geocoding.ExternalVolumeName) { $generated += 'geocoding-db-password' }
$changed = $false
foreach ($key in $generated) {
    if (!$secrets.Parameters[$key]) {
        $secrets.Parameters[$key] = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32)).ToLowerInvariant()
        $changed = $true
    }
}
if ($changed) {
    New-Item -ItemType Directory -Force -Path (Split-Path $SecretsFile) | Out-Null
    $secrets | ConvertTo-Json -Depth 30 | Set-Content -LiteralPath $SecretsFile -Encoding utf8NoBOM
}
Merge-Settings $settings $secrets

# High-priority JSON configuration overrides developer settings. The private
# file stays outside Git; only its path is passed through the process environment.
$privateDirectory = Join-Path $root ".local/deployments/$name"
New-Item -ItemType Directory -Force -Path $privateDirectory | Out-Null
$hostConfig = Join-Path $privateDirectory 'apphost.json'
$settings | ConvertTo-Json -Depth 30 | Set-Content -LiteralPath $hostConfig -Encoding utf8NoBOM
$oldConfig = [Environment]::GetEnvironmentVariable('TRACKNET_DEPLOYMENT_CONFIG', 'Process')
[Environment]::SetEnvironmentVariable('TRACKNET_DEPLOYMENT_CONFIG', $hostConfig, 'Process')
Push-Location "$root/backend/TrackNet.AppHost"
try {
    if (!$BuildImages) {
        & aspire publish --environment $name --output-path $output --non-interactive
    }
    else {
        & aspire do prepare-compose --environment $name --output-path $output --non-interactive
    }
    if ($LASTEXITCODE -ne 0) { throw 'Compose preparation failed.' }
}
finally {
    Pop-Location
    [Environment]::SetEnvironmentVariable('TRACKNET_DEPLOYMENT_CONFIG', $oldConfig, 'Process')
}

if ($ReuseImagesFrom -or $registryImages) {
    if ($ReuseImagesFrom) { $previous = Read-EnvFile (Resolve-Path -LiteralPath $ReuseImagesFrom).Path }
    $values = @{}
    foreach ($key in $settings.Parameters.Keys) { $values[$key.Replace('-', '_').ToUpperInvariant()] = [string]$settings.Parameters[$key] }
    if ($settings.ConnectionStrings.tracknet) { $values['TRACKNET'] = $settings.ConnectionStrings.tracknet }
    $lines = foreach ($line in Get-Content (Join-Path $output '.env')) {
        if ($line -notmatch '^([A-Z][A-Z0-9_]*)=') { $line; continue }
        $key = $matches[1]
        if ($key -match '_(IMAGE|PORT)$') { $value = $previous[$key] }
        else { $value = $values[$key] }
        if ([string]::IsNullOrEmpty($value)) { throw "No value for $key. The source release must include every image required by this installation." }
        if ($value.Contains("`n") -or $value.Contains("`r")) { throw "Multiline value is not supported: $key" }
        "$key='$($value.Replace("'", "\'"))'"
    }
    $lines | Set-Content -LiteralPath (Join-Path $output ".env.$name") -Encoding utf8NoBOM
}

if (!$PublishOnly) {
    & docker compose --env-file (Join-Path $output ".env.$name") -f (Join-Path $output 'docker-compose.yaml') config --quiet
    if ($LASTEXITCODE -ne 0) { throw 'Generated Compose is invalid.' }
}
Write-Host "Installation: $name; Compose: $output; secrets: $SecretsFile"
