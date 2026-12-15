$ErrorActionPreference = 'Stop'
$directory = Join-Path "$PSScriptRoot/../.local/image-release-tests" ([Guid]::NewGuid().ToString('N'))
$inputPath = Join-Path $directory 'parts'
$outputPath = Join-Path $directory 'release'
New-Item -ItemType Directory -Force -Path $inputPath | Out-Null
$services = @('api','frontend','vitex-proto2','vitex-legacy','teltonika','gl200','itrack-a1','automate')
$commit = 'a' * 40
$digest = 'sha256:' + ('b' * 64)
foreach ($service in $services) {
    @{service=$service;image="ghcr.io/example/tracknet/$service";digest=$digest;commit=$commit;platform='linux/amd64'} |
        ConvertTo-Json | Set-Content "$inputPath/$service.json" -Encoding utf8NoBOM
}
function Generate([string] $output) {
    & "$PSScriptRoot/New-ImageRelease.ps1" -InputDirectory $inputPath -OutputDirectory $output -Commit $commit -Version 'build-123-1' -RunUrl 'https://github.com/example/tracknet/actions/runs/123'
}
function Reject([string] $expected) {
    $rejected = $false
    try { Generate (Join-Path $directory 'invalid-output') } catch { $rejected = $_.Exception.Message -like $expected }
    if (!$rejected) { throw "Invalid release was not rejected: $expected" }
    if (Test-Path (Join-Path $directory 'invalid-output/images.env')) { throw 'An invalid release wrote a manifest.' }
}
Generate $outputPath
$release = Get-Content "$outputPath/images.json" -Raw | ConvertFrom-Json
if ($release.images.PSObject.Properties.Name.Count -ne $services.Count) { throw 'Not all services are present.' }
$envLines = Get-Content "$outputPath/images.env"
if (@($envLines | Where-Object {$_ -match '_IMAGE=ghcr.io/.+@sha256:[a-f0-9]{64}$'}).Count -ne $services.Count) { throw 'Images are not pinned by digest.' }
if ($envLines -notcontains 'API_PORT=8080') { throw 'Internal API port is missing.' }
foreach ($line in Get-Content "$outputPath/images.sha256") {
    $hash,$file = $line -split '  ',2
    if ((Get-FileHash "$outputPath/$file" -Algorithm SHA256).Hash.ToLowerInvariant() -ne $hash) { throw 'Invalid release checksum.' }
}

$api = Get-Content "$inputPath/api.json" -Raw | ConvertFrom-Json
$api.commit = 'c' * 40
$api | ConvertTo-Json | Set-Content "$inputPath/api.json"
Reject '*Mismatched commit/platform*'
$api.commit = $commit; $api.digest = 'latest'
$api | ConvertTo-Json | Set-Content "$inputPath/api.json"
Reject '*Invalid digest*'
$api.digest = $digest; $api.image = 'ghcr.io/other/tracknet/api'
$api | ConvertTo-Json | Set-Content "$inputPath/api.json"
Reject '*different release repositories*'
Rename-Item -LiteralPath "$inputPath/api.json" -NewName 'api.excluded'
Reject '*all eight*'
Write-Host 'PASS: complete eight-image release, immutable references, checksums, partial/mixed/invalid releases rejected.'
