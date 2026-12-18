param([string] $ImagesFile = "$PSScriptRoot/../outputs/nav-20261207/.env.production")
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath("$PSScriptRoot/..")
$ImagesFile = (Resolve-Path -LiteralPath $ImagesFile).Path
$id = [Guid]::NewGuid().ToString('N').Substring(0, 8)
$directory = Join-Path $root ".local/deployment-tests/$id"
New-Item -ItemType Directory -Path $directory -Force | Out-Null
function Assert($condition, [string] $message) { if (!$condition) { throw $message } }
function Write-Json($path, $value) { $value | ConvertTo-Json -Depth 30 | Set-Content -LiteralPath $path -Encoding utf8NoBOM }
function Prepare([string] $profile, [string] $output) {
    & "$PSScriptRoot/Prepare-Compose.ps1" -Config $profile -OutputDirectory $output -ReuseImagesFrom $ImagesFile *> "$output.log"
}
function Read-Model([string] $output, [string] $name) {
    $json = & docker compose --profile routing --env-file "$output/.env.$name" -f "$output/docker-compose.yaml" config --format json
    Assert ($LASTEXITCODE -eq 0) 'Compose config failed.'
    return ($json | ConvertFrom-Json)
}

$nameA = "test-a-$id"; $nameB = "test-b-$id"
$profileA = @{ Name=$nameA; Settings=@{
    Parameters=@{'public-origin'='https://a.example.invalid'}
    Frontend=@{Port=14400}
    Collectors=@{LegacyTimeZone='UTC'; VitexProto2=@{Enabled=$true;Port=16086}}
    Geocoding=@{UseContainer=$false;BaseUrl='http://geocoder-a:8080'}
} }
$profileB = @{ Name=$nameB; Settings=@{
    Parameters=@{'public-origin'='https://b.example.invalid';'auth-authority'='https://login.example.invalid/realms/other';
        'gps-track-gap-minutes'='180';'gps-habitat-enabled'='true';'gps-habitat-top-left'='50.65,30.20';'gps-habitat-bottom-right'='50.20,31.10'}
    Frontend=@{Port=14401}; Database=@{UseContainer=$false}; Identity=@{UseContainer=$false}
    Collectors=@{LegacyTimeZone='Europe/Kyiv'; CreatePartitions=$false; VitexLegacy=@{Enabled=$true;Port=16085}}
    Routing=@{UseContainer=$false;BaseUrl='http://routing-b:5000'}
    Geocoding=@{UseContainer=$false;BaseUrl='http://geocoder-b:8080'}
} }
Write-Json "$directory/a.json" $profileA
Write-Json "$directory/b.json" $profileB
# Deliberately exercise dotenv quote/dollar/backslash handling without real secrets.
$password = 'test-$dollar-quote''-backslash\end'
$connection = "Host=db-b;Database=other;Username=test;Password=$password"
Write-Json "$directory/$nameB.secrets.json" @{
    Parameters=@{'collector-connection-key'=$password}
    ConnectionStrings=@{tracknet=$connection}
}
$oldConfig = [Environment]::GetEnvironmentVariable('TRACKNET_DEPLOYMENT_CONFIG','Process')
$oldCollector = [Environment]::GetEnvironmentVariable('Collectors__Gl200__Enabled','Process')
$oldDigest = [Environment]::GetEnvironmentVariable('Routing__ImageSha256','Process')
try {
    [Environment]::SetEnvironmentVariable('Collectors__Gl200__Enabled','true','Process')
    [Environment]::SetEnvironmentVariable('Routing__ImageSha256','invalid-inherited-digest','Process')
    Prepare "$directory/a.json" "$directory/a"
    Prepare "$directory/b.json" "$directory/b"
    Assert ([string][Environment]::GetEnvironmentVariable('TRACKNET_DEPLOYMENT_CONFIG','Process') -ceq [string]$oldConfig) 'Deployment environment was not restored.'
    $a = Read-Model "$directory/a" $nameA
    $b = Read-Model "$directory/b" $nameB
    Assert ($a.name -eq $nameA -and $b.name -eq $nameB) 'Compose project names are not isolated.'
    Assert (!$a.services.gl200 -and !$b.services.gl200) 'Inherited collector setting leaked into installation.'
    Assert ($a.services.osrm.image -eq 'ghcr.io/project-osrm/osrm-backend:v6.0.0') 'Inherited image digest leaked through JSON null.'
    Assert ($a.services.'vitex-proto2'.ports[0].published -eq '16086') 'Wrong A collector port.'
    Assert ($b.services.'vitex-legacy'.ports[0].published -eq '16085') 'Wrong B collector port.'
    Assert ($a.services.'vitex-proto2'.environment.Gps__CreatePartitions -ieq 'true') 'Partition creation should default to true.'
    Assert ($a.services.api.environment.Gps__TrackGapMinutes -eq '60' -and $a.services.'vitex-proto2'.environment.Gps__TrackGapMinutes -eq '60') 'Default track gap must be 60 minutes for API and collector.'
    Assert ($b.services.api.environment.Gps__TrackGapMinutes -eq '180' -and $b.services.'vitex-legacy'.environment.Gps__TrackGapMinutes -eq '180') 'Custom track gap must reach API and collector.'
    Assert ($b.services.'vitex-legacy'.environment.Gps__CreatePartitions -ieq 'false') 'Explicit partition creation opt-out was ignored.'
    Assert ($a.services.'vitex-proto2'.environment.Gps__Quality__HabitatArea__Enabled -ieq 'false') 'A inherited another installation habitat.'
    Assert ($b.services.'vitex-legacy'.environment.Gps__Quality__HabitatArea__Enabled -ieq 'true') 'B habitat was not enabled.'
    Assert ($b.services.'vitex-legacy'.environment.Gps__Quality__HabitatArea__TopLeft -ceq '50.65,30.20') 'Top-left corner was not passed from .env.'
    Assert ($b.services.'vitex-legacy'.environment.Gps__Quality__HabitatArea__BottomRight -ceq '50.20,31.10') 'Bottom-right corner was not passed from .env.'
    Assert (!$b.services.postgres -and !$b.services.identity -and !$b.services.osrm) 'External services unexpectedly added containers.'
    # Compose config escapes literal dollars for round-tripping its rendered model.
    Assert ($b.services.api.environment.ConnectionStrings__tracknet.Replace('$$','$') -ceq $connection) 'External database connection string changed.'
    Assert ($b.services.api.environment.Connections__Key.Replace('$$','$') -ceq $password) 'Secret changed during dotenv encoding.'
    Assert ($b.services.'vitex-legacy'.environment.Connections__Key -ceq $b.services.api.environment.Connections__Key) 'Collector and API keys differ.'
    Assert ($a.services.api.image -eq $b.services.api.image) 'Reuse rebuilt or changed the API image.'
    Assert ($a.services.api.environment.Connections__Key -cne $b.services.api.environment.Connections__Key) 'Secrets are shared across installations.'
    $before = Get-FileHash "$directory/$nameA.secrets.json"
    Prepare "$directory/a.json" "$directory/a"
    Assert ((Get-FileHash "$directory/$nameA.secrets.json").Hash -eq $before.Hash) 'Repeated preparation rotated secrets.'
    & "$PSScriptRoot/Prepare-Compose.ps1" -Config "$directory/a.json" -OutputDirectory "$directory/last" *> "$directory/last.log"
    $last = Read-Model "$directory/last" $nameA
    Assert (!$last.services.identity) 'Unexpected external identity service with local authentication.'
    foreach ($service in 'api','frontend','vitex-proto2') {
        Assert ($last.services.$service.image -ceq "ghcr.io/svdgrey/tracknet/${service}:last") "Missing last image: $service"
        Assert ($last.services.$service.pull_policy -ceq 'always') "Missing pull policy: $service"
    }
    Assert (!$last.services.postgres.pull_policy -and !$last.services.osrm.pull_policy) 'Third-party image pull policy changed.'
    Assert ($last.services.osrm.image -ceq $a.services.osrm.image) 'OSRM version changed.'
    Assert ((Get-FileHash "$directory/$nameA.secrets.json").Hash -eq $before.Hash) 'Switching to registry rotated secrets.'
    $profileA.Settings.Frontend.Port = 16086
    Write-Json "$directory/invalid.json" $profileA
    $rejected = $false
    try { Prepare "$directory/invalid.json" "$directory/invalid" } catch { $rejected = $_.Exception.Message -like '*Published ports*' }
    Assert $rejected 'Duplicate ports were not rejected.'
    Write-Host 'PASS: two isolated installations, external services, secret escaping/persistence, image reuse, inherited configuration isolation, duplicate port rejection.'
}
finally {
    [Environment]::SetEnvironmentVariable('Collectors__Gl200__Enabled',$oldCollector,'Process')
    [Environment]::SetEnvironmentVariable('Routing__ImageSha256',$oldDigest,'Process')
}
