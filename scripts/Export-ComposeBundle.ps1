param(
    [string] $ComposeDirectory = "$PSScriptRoot/../backend/TrackNet.AppHost/aspire-output",
    [string] $EnvironmentName,
    [string] $OutputDirectory = "$PSScriptRoot/../outputs/production-$(Get-Date -Format yyyyMMdd-HHmmss)"
)
$ErrorActionPreference = 'Stop'
$source = (Resolve-Path -LiteralPath $ComposeDirectory).Path
$yaml = Join-Path $source 'docker-compose.yaml'
if (!$EnvironmentName) {
    $candidates = @(Get-ChildItem -LiteralPath $source -Force -File | Where-Object Name -Like '.env.*')
    if ($candidates.Count -ne 1) { throw 'Specify EnvironmentName when the directory does not contain exactly one .env.<environment> file.' }
    $EnvironmentName = $candidates[0].Name.Substring(5)
}
$envFile = Join-Path $source ".env.$EnvironmentName"
if (!(Test-Path -LiteralPath $envFile)) { throw "Missing parameters file: $envFile" }
$modelText = & docker compose --env-file $envFile -f $yaml config --format json
if ($LASTEXITCODE -ne 0) { throw 'Invalid Compose configuration.' }
$model = $modelText | ConvertFrom-Json
$modelText = $null
$images = @($model.services.PSObject.Properties.Value.image | Sort-Object -Unique)
foreach ($image in $images) {
    & docker image inspect $image --format '{{.Os}}/{{.Architecture}}' | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Image is missing locally: $image. Build or pull it before export." }
}
$destination = [IO.Path]::GetFullPath($OutputDirectory)
if ((Test-Path -LiteralPath $destination) -and (Get-ChildItem -LiteralPath $destination -Force)) {
    throw 'Use an empty output directory; an existing deployment must not be overwritten.'
}
New-Item -ItemType Directory -Path $destination -Force | Out-Null
$archive = Join-Path $destination 'images.tar.gz'

# Stream binary Docker output directly into gzip: no PowerShell text conversion,
# no second uncompressed archive, and no credentials passed to the process.
$start = [Diagnostics.ProcessStartInfo]::new('docker')
$start.UseShellExecute = $false
$start.CreateNoWindow = $true
$start.RedirectStandardOutput = $true
$start.RedirectStandardError = $true
$start.ArgumentList.Add('save')
foreach ($image in $images) { $start.ArgumentList.Add($image) }
$process = [Diagnostics.Process]::Start($start)
$errors = $process.StandardError.ReadToEndAsync()
$file = [IO.File]::Create($archive)
$gzip = [IO.Compression.GZipStream]::new($file, [IO.Compression.CompressionLevel]::Fastest)
try {
    $process.StandardOutput.BaseStream.CopyToAsync($gzip).GetAwaiter().GetResult() | Out-Null
    $process.WaitForExit()
    if ($process.ExitCode -ne 0) { throw "Docker export failed: $($errors.GetAwaiter().GetResult())" }
}
finally {
    $gzip.Dispose()
    $file.Dispose()
    $process.Dispose()
}

Copy-Item -LiteralPath $yaml -Destination $destination
Copy-Item -LiteralPath $envFile -Destination $destination
$images | Set-Content -LiteralPath (Join-Path $destination 'images.txt') -Encoding utf8NoBOM
$digestChecks = @('#!/bin/sh', 'set -eu')
foreach ($image in $images | Where-Object { $_ -match '@sha256:' }) {
    if ($image -notmatch '^[a-zA-Z0-9./:_-]+@sha256:[a-f0-9]{64}$') { throw 'Unsupported digest image reference.' }
    # Docker save/load may preserve image bytes without restoring the registry
    # digest reference. Existing server images need no pull; otherwise register
    # the exact manifest from the registry, never a floating latest tag.
    $digestChecks += "docker image inspect '$image' >/dev/null 2>&1 || docker pull '$image'"
}
[IO.File]::WriteAllText((Join-Path $destination 'ensure-digest-images.sh'), ($digestChecks -join "`n") + "`n", [Text.UTF8Encoding]::new($false))
$ports = foreach ($service in $model.services.PSObject.Properties) {
    foreach ($port in $service.Value.ports) {
        "$($service.Name): $($port.published)/$($port.protocol) -> $($port.target)"
    }
}
$ports | Set-Content -LiteralPath (Join-Path $destination 'ports.txt') -Encoding utf8NoBOM
$hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
"$hash  images.tar.gz" | Set-Content -LiteralPath (Join-Path $destination 'images.sha256') -Encoding ascii
$instructions = @'
TrackNet Docker Compose deployment
=================================
This folder contains secrets in ENV_FILE. Transfer it securely.

On the Linux server, from this folder:
  chmod 600 ENV_FILE
  sha256sum -c images.sha256
  docker load -i images.tar.gz
  sh ensure-digest-images.sh
  docker compose --env-file ENV_FILE config --quiet

Database preparation (before starting API or collectors):
  docker compose --env-file ENV_FILE up -d postgres

PostgreSQL 17 initializes ./data next to docker-compose.yaml. Restore the legacy
database first. API and collectors apply versioned TrackNet schema migrations
automatically before accepting requests/devices; inspect tracknet_schema_migration
and startup logs to verify the update. A dump file
is not a PostgreSQL data directory. This bundle does not contain database data.

Configure an HTTPS reverse proxy for the public origin, forwarding all paths
(including /identity) to frontend port 4200. The API container must also reach
that public HTTPS origin. Set up/import TrackNet users in Keycloak separately.

After the database and HTTPS are ready:
  docker compose --env-file ENV_FILE up -d
  docker compose --env-file ENV_FILE ps

Published ports are listed in ports.txt (taken from this exact Compose).
Only expose ports for the protocols you use. PostgreSQL and collector status
HTTP ports are internal. Identity data uses a separate named Docker volume.
For updates keep ./data, the identity volume, the same Compose project name,
and matching secrets. Do not use "down -v" for an ordinary update.

Maps: transfer/reuse the directories referenced by OSRM and Nominatim bind mounts.
The image archive contains no map datasets and no Nominatim database. External
volumes must already exist on the destination host. Stop any old Nominatim
container before starting a new one against that same volume. Match its image
and PostgreSQL major version to the existing database; upgrades are separate work.
The old collectors must also be stopped before binding their TCP ports here.

Docker load may not restore registry digest references. ensure-digest-images.sh
checks them and pulls the exact digest only if missing (requires registry access).
'@
$instructions.Replace('ENV_FILE', ".env.$EnvironmentName") |
    Set-Content -LiteralPath (Join-Path $destination 'README.txt') -Encoding utf8NoBOM
[pscustomobject]@{ Directory = $destination; Images = $images.Count; ArchiveMB = [math]::Round((Get-Item $archive).Length / 1MB, 1) }
