param([Parameter(Mandatory)][string] $DatabaseContainer, [switch] $Routing, [switch] $Geocoding, [string] $TestFilter)
$ErrorActionPreference = 'Stop'
$deadline = [DateTime]::UtcNow.AddSeconds(45)
$ready = $false
do {
    try {
        $apiReady = Invoke-WebRequest 'http://localhost:4200/api/auth/me' -SkipHttpErrorCheck -TimeoutSec 2
        $identityReady = Invoke-WebRequest 'http://localhost:18080/realms/tracknet/.well-known/openid-configuration' -SkipHttpErrorCheck -TimeoutSec 2
        $ready = $apiReady.StatusCode -eq 401 -and $identityReady.StatusCode -eq 200
    } catch { $ready = $false }
    if (-not $ready) { Start-Sleep -Milliseconds 500 }
} while (-not $ready -and [DateTime]::UtcNow -lt $deadline)
if (-not $ready) { throw 'Aspire frontend/API/identity are not ready for browser tests.' }
$info = docker inspect $DatabaseContainer | ConvertFrom-Json
if ($LASTEXITCODE -ne 0 -or -not ($info[0].Mounts | Where-Object { $_.Name -like 'tracknet.apphost-*-postgres-data' })) { throw 'Only the restored TrackNet container is allowed.' }
$row = docker exec $DatabaseContainer sh -c 'export PGPASSWORD="$POSTGRES_PASSWORD"; exec "$@"' -- psql -X -w -U postgres -d tracknet -Atc "SELECT row_to_json(u) FROM (SELECT p.username,p.password FROM principal p JOIN user_group g ON g.id=p.group_id WHERE p.enabled AND g.system AND p.password NOT LIKE '!oidc:%' ORDER BY p.id LIMIT 1) u;"
if ($LASTEXITCODE -ne 0) { throw 'Could not select test account.' }
$account = ($row -join "`n") | ConvertFrom-Json
if (-not $account) { throw 'No unchanged development administrator available for browser tests.' }
$previousUsername = $env:TRACKNET_LOGIN_USERNAME
$previousPassword = $env:TRACKNET_LOGIN_PASSWORD
$previousVehicle = $env:TRACKNET_EDIT_VEHICLE_ID
$previousGroup = $env:TRACKNET_EDIT_GROUP_ID
$previousRouting = $env:TRACKNET_TEST_OSRM
$previousGeocoding = $env:TRACKNET_TEST_NOMINATIM
$fixtureName = 'browser-edit-' + [Guid]::NewGuid().ToString('N')
$fixture = $null
try {
    $env:TRACKNET_TEST_OSRM = if ($Routing) { '1' } else { '0' }
    $env:TRACKNET_TEST_NOMINATIM = if ($Geocoding) { '1' } else { '0' }
    $env:TRACKNET_LOGIN_USERNAME = $account.username
    $env:TRACKNET_LOGIN_PASSWORD = $account.password
    $fixtureRows = docker exec $DatabaseContainer sh -c 'export PGPASSWORD="$POSTGRES_PASSWORD"; exec "$@"' -- psql -X -w -U postgres -d tracknet -v ON_ERROR_STOP=1 -Atc "WITH g AS (INSERT INTO public.vehicle_group(name) VALUES ('$fixtureName') RETURNING id), v AS (INSERT INTO public.vehicle(name,image_id,latitude,longitude,speed) VALUES ('$fixtureName',1,50,30,19) RETURNING id), l AS (INSERT INTO public.vehicle_group_link(vehicle_id,group_id) SELECT v.id,g.id FROM v,g) SELECT json_build_object('vehicle',v.id,'group',g.id) FROM v,g;"
    if ($LASTEXITCODE -ne 0) { throw 'Could not create temporary editing fixture.' }
    $fixture = ($fixtureRows -join "`n") | ConvertFrom-Json
    $env:TRACKNET_EDIT_VEHICLE_ID = [string]$fixture.vehicle
    $env:TRACKNET_EDIT_GROUP_ID = [string]$fixture.group
    $historyVehicleId = [int]$fixture.vehicle
    docker exec $DatabaseContainer sh -c 'export PGPASSWORD="$POSTGRES_PASSWORD"; exec "$@"' -- psql -X -w -U postgres -d tracknet -v ON_ERROR_STOP=1 -qc "INSERT INTO public.position(time,mobile_id,state,latitude,longitude,speed,distance,digital_im,digital_is,digital_os,analog_is1,analog_is2,analog_is3) SELECT '2001-12-15'::timestamp + n * interval '1 second',$historyVehicleId,0,50 + (n % 86400)::numeric / 100000,30 + (n % 86400)::numeric / 100000,CASE WHEN n IN (120,300,720,86520) THEN 0 ELSE 20 END,100,0,0,0,0,0,0 FROM unnest(ARRAY[0,60,120,180,240,300,660,720,86400,86460,86520]) n;"
    if ($LASTEXITCODE -ne 0) { throw 'Could not create temporary history fixture.' }
    Push-Location (Join-Path $PSScriptRoot '..')
    try { if ($TestFilter) { npx playwright test --grep $TestFilter } else { npx playwright test }; if ($LASTEXITCODE -ne 0) { throw 'Browser tests failed.' } }
    finally { Pop-Location }
}
finally {
    $env:TRACKNET_TEST_OSRM = $previousRouting
    $env:TRACKNET_TEST_NOMINATIM = $previousGeocoding
    $env:TRACKNET_LOGIN_USERNAME = $previousUsername
    $env:TRACKNET_LOGIN_PASSWORD = $previousPassword
    $env:TRACKNET_EDIT_VEHICLE_ID = $previousVehicle
    $env:TRACKNET_EDIT_GROUP_ID = $previousGroup
    if ($fixture) {
        # IDs originate from this script's inserts; original records are never edited or deleted.
        $vehicleId = [int]$fixture.vehicle; $groupId = [int]$fixture.group
        docker exec $DatabaseContainer sh -c 'export PGPASSWORD="$POSTGRES_PASSWORD"; exec "$@"' -- psql -X -w -U postgres -d tracknet -v ON_ERROR_STOP=1 -qc "BEGIN; DO 'BEGIN IF to_regclass(''public.report_job'') IS NOT NULL THEN DELETE FROM public.report_job WHERE request->''vehicles'' = jsonb_build_array($vehicleId); END IF; END'; DELETE FROM public.position_y2001m12 WHERE mobile_id=$vehicleId; DELETE FROM public.vehicle_group_link WHERE vehicle_id=$vehicleId; DELETE FROM public.vehicle WHERE id=$vehicleId; DELETE FROM public.vehicle_group WHERE id=$groupId; COMMIT;"
        if ($LASTEXITCODE -ne 0) { throw 'Temporary editing fixture cleanup failed.' }
    }
    $row=$null; $account=$null
}
