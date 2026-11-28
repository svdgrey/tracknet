param([Parameter(Mandatory)][string] $Container)
$ErrorActionPreference = 'Stop'
$info = docker inspect $Container | ConvertFrom-Json
if ($LASTEXITCODE -ne 0) { throw 'Container not found.' }
if (-not ($info[0].Mounts | Where-Object { $_.Type -eq 'volume' -and $_.Name -like 'tracknet.apphost-*-postgres-data' })) {
    throw 'Only the restored TrackNet Aspire container is allowed.'
}
Get-Content -Raw (Join-Path $PSScriptRoot 'sql/001-gps-io.sql') | docker exec -i $Container sh -c 'PGPASSWORD="$POSTGRES_PASSWORD" exec psql -w -U postgres -d tracknet -v ON_ERROR_STOP=1'
if ($LASTEXITCODE -ne 0) { throw 'GPS telemetry schema preparation failed.' }
Get-Content -Raw (Join-Path $PSScriptRoot 'sql/002-fuel-calibration.sql') | docker exec -i $Container sh -c 'PGPASSWORD="$POSTGRES_PASSWORD" exec psql -w -U postgres -d tracknet -v ON_ERROR_STOP=1'
if ($LASTEXITCODE -ne 0) { throw 'Fuel calibration schema preparation failed.' }
