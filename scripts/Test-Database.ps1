param([Parameter(Mandatory)][string] $Container, [switch] $ManagementWrites, [int] $VitexPort = 0, [int] $TeltonikaPort = 0)
$ErrorActionPreference = 'Stop'
$info = docker inspect $Container | ConvertFrom-Json
if ($LASTEXITCODE -ne 0) { throw 'Container not found.' }
if (-not ($info[0].Mounts | Where-Object { $_.Type -eq 'volume' -and $_.Name -like 'tracknet.apphost-*-postgres-data' })) {
    throw 'Only the restored TrackNet Aspire container is allowed.'
}
$binding = $info[0].NetworkSettings.Ports.'5432/tcp' | Select-Object -First 1
if (-not $binding -or $binding.HostIp -notin @('127.0.0.1', '0.0.0.0')) { throw 'No local PostgreSQL port published.' }
$password = ($info[0].Config.Env | Where-Object { $_.StartsWith('POSTGRES_PASSWORD=') }).Substring('POSTGRES_PASSWORD='.Length)
$previous = $env:TRACKNET_TEST_CONNECTION
$previousWrites = $env:TRACKNET_TEST_WRITES
$previousVitexPort = $env:TRACKNET_TEST_VITEX_PORT
$previousTeltonikaPort = $env:TRACKNET_TEST_TELTONIKA_PORT
try {
    $env:TRACKNET_TEST_CONNECTION = 'Host=127.0.0.1;Port=' + $binding.HostPort + ';Database=tracknet;Username=postgres;Password="' + $password.Replace('"','""') + '"'
    $env:TRACKNET_TEST_WRITES = if ($ManagementWrites) { '1' } else { '0' }
    $env:TRACKNET_TEST_VITEX_PORT = if ($VitexPort -gt 0) { [string]$VitexPort } else { $null }
    $env:TRACKNET_TEST_TELTONIKA_PORT = if ($TeltonikaPort -gt 0) { [string]$TeltonikaPort } else { $null }
    dotnet test (Join-Path $PSScriptRoot '../tests/TrackNet.Api.Tests/TrackNet.Api.Tests.csproj') --no-build
    if ($LASTEXITCODE -ne 0) { throw 'Database tests failed.' }
}
finally { $env:TRACKNET_TEST_CONNECTION = $previous; $env:TRACKNET_TEST_WRITES = $previousWrites; $env:TRACKNET_TEST_VITEX_PORT = $previousVitexPort; $env:TRACKNET_TEST_TELTONIKA_PORT = $previousTeltonikaPort }
