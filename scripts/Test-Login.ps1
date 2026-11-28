param([Parameter(Mandatory)][string] $DatabaseContainer)
$ErrorActionPreference = 'Stop'
$info = docker inspect $DatabaseContainer | ConvertFrom-Json
if ($LASTEXITCODE -ne 0 -or -not ($info[0].Mounts | Where-Object { $_.Name -like 'tracknet.apphost-*-postgres-data' })) { throw 'Only the restored TrackNet container is allowed.' }
$row = docker exec $DatabaseContainer sh -c 'export PGPASSWORD="$POSTGRES_PASSWORD"; exec "$@"' -- psql -X -w -U postgres -d tracknet -Atc "SELECT row_to_json(u) FROM (SELECT p.username,p.password FROM principal p JOIN user_group g ON g.id=p.group_id WHERE p.enabled AND g.system AND p.password NOT LIKE '!oidc:%' ORDER BY p.id LIMIT 1) u;"
if ($LASTEXITCODE -ne 0) { throw 'Could not select test account.' }
$account = ($row -join "`n") | ConvertFrom-Json
if (-not $account) { throw 'No unchanged development administrator available for browser tests.' }
$previousUsername = $env:TRACKNET_LOGIN_USERNAME
$previousPassword = $env:TRACKNET_LOGIN_PASSWORD
try {
    $env:TRACKNET_LOGIN_USERNAME = $account.username
    $env:TRACKNET_LOGIN_PASSWORD = $account.password
    Push-Location (Join-Path $PSScriptRoot '..')
    try { npx playwright test; if ($LASTEXITCODE -ne 0) { throw 'Browser tests failed.' } }
    finally { Pop-Location }
}
finally {
    $env:TRACKNET_LOGIN_USERNAME = $previousUsername
    $env:TRACKNET_LOGIN_PASSWORD = $previousPassword
    $row=$null; $account=$null
}
