param([string] $PbfPath, [string] $OutputDirectory = (Join-Path $PSScriptRoot '../.local/osrm'))
$ErrorActionPreference = 'Stop'
$output = [IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Force -Path $output | Out-Null
$target = Join-Path $output 'kyiv.osm.pbf'
if (Test-Path (Join-Path $output 'kyiv.osrm.partition')) { throw 'Prepared data already exists. Use a new OutputDirectory to rebuild without overwriting it.' }
if ($PbfPath) {
    $source = (Resolve-Path -LiteralPath $PbfPath).Path
    if ($source -ne $target) {
        if (Test-Path -LiteralPath $target) { throw 'Input already exists in the output directory. Use a new OutputDirectory.' }
        Copy-Item -LiteralPath $source -Destination $target
    }
} elseif (-not (Test-Path -LiteralPath $target)) {
    # OSM France daily city extract. No application coordinates are sent to a public routing service.
    Invoke-WebRequest 'https://download.openstreetmap.fr/extracts/europe/ukraine/kiev-latest.osm.pbf' -OutFile "$target.download" -TimeoutSec 300
    Move-Item -LiteralPath "$target.download" -Destination $target
}
$image = 'ghcr.io/project-osrm/osrm-backend:v6.0.0'
docker run --rm --mount "type=bind,source=$output,target=/data" $image osrm-extract -t 2 -p /opt/car.lua /data/kyiv.osm.pbf
if ($LASTEXITCODE -ne 0) { throw 'osrm-extract failed.' }
docker run --rm --mount "type=bind,source=$output,target=/data" $image osrm-partition -t 2 /data/kyiv.osrm
if ($LASTEXITCODE -ne 0) { throw 'osrm-partition failed.' }
docker run --rm --mount "type=bind,source=$output,target=/data" $image osrm-customize -t 2 /data/kyiv.osrm
if ($LASTEXITCODE -ne 0) { throw 'osrm-customize failed.' }
Write-Host "Prepared OSRM data in $output. Start Aspire with Routing__UseContainer=true."
