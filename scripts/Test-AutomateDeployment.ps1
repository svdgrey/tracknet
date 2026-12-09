$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath("$PSScriptRoot/..")
$id = [Guid]::NewGuid().ToString('N').Substring(0, 8)
$directory = Join-Path $root ".local/automate-deployment-tests/$id"
New-Item -ItemType Directory -Path $directory -Force | Out-Null
$profile = @{
    Name = "automate-test-$id"
    Settings = @{
        Parameters = @{'public-origin'='https://automate.example.invalid'}
        Collectors = @{Automate=@{Enabled=$true;Port=15031;DeviceTimeZone='Europe/Kyiv';WireProfile='Specification';OutputControlModels=@(2)}}
    }
}
function Write-Profile {
    $profile | ConvertTo-Json -Depth 20 | Set-Content "$directory/profile.json" -Encoding utf8NoBOM
}
function Prepare([string] $name) {
    & "$PSScriptRoot/Prepare-Compose.ps1" -Config "$directory/profile.json" -OutputDirectory "$directory/$name" *> "$directory/$name.log"
    $json = & docker compose --env-file "$directory/$name/.env.$($profile.Name)" -f "$directory/$name/docker-compose.yaml" config --format json
    if ($LASTEXITCODE -ne 0) { throw 'Compose validation failed.' }
    return ($json | ConvertFrom-Json)
}
function Assert($condition, [string] $message) { if (!$condition) { throw $message } }
Write-Profile
$model = Prepare 'enabled'
$collector = $model.services.automate
Assert ($collector.image -eq 'ghcr.io/svdgrey/tracknet/automate:last') 'Automate image missing.'
Assert ($collector.pull_policy -eq 'always') 'Automate update policy missing.'
Assert ($collector.ports.Count -eq 1 -and $collector.ports[0].published -eq '15031') 'Only device TCP should be published.'
Assert ($collector.environment.Automate__DeviceTimeZone -eq 'Europe/Kyiv') 'Device timezone missing.'
Assert ($collector.environment.Automate__WireProfile -eq 'Specification') 'Explicit wire profile missing.'
Assert ($collector.environment.Automate__OutputControlModels__0 -eq '2') 'Model allowlist missing.'
Assert ($collector.environment.ConnectionStrings__tracknet) 'Registry database missing.'
Assert ($collector.environment.Connections__Key -eq $model.services.api.environment.Connections__Key) 'Presence key differs.'
Assert ($model.services.api.environment.Connections__Collectors__0 -eq 'http://automate:5191') 'API cannot query Automate presence.'
Assert (!$collector.environment.Gps__CreatePartitions) 'Automate must not create GPS partitions.'
Assert (!$model.services.'vitex-legacy') 'Enabling Automate enabled GPS Legacy.'
$profile.Settings.Collectors.Automate.Enabled = $false
Write-Profile
$disabled = Prepare 'disabled'
Assert (!$disabled.services.automate) 'Disabled collector is present.'
$profile.Settings.Collectors.Automate.Enabled = $true
$profile.Settings.Collectors.Automate.DeviceTimeZone = $null
Write-Profile
$rejected = $false
try { Prepare 'invalid' | Out-Null } catch { $rejected = $_.Exception.Message -like '*DeviceTimeZone explicitly*' }
Assert $rejected 'Missing device timezone was accepted.'
Write-Host 'PASS: Automate Compose enabled/disabled, package image, isolated TCP, database, presence, profile and model configuration.'
