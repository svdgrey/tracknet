param(
    [Parameter(Mandatory)][string] $InputDirectory,
    [Parameter(Mandatory)][string] $OutputDirectory,
    [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{40}$')][string] $Commit,
    [Parameter(Mandatory)][ValidatePattern('^[a-zA-Z0-9._-]+$')][string] $Version,
    [Parameter(Mandatory)][string] $RunUrl
)
$ErrorActionPreference = 'Stop'
$services = @('api','frontend','vitex-proto2','vitex-legacy','teltonika','gl200','itrack-a1','automate')
$parts = @(Get-ChildItem -LiteralPath $InputDirectory -Filter '*.json' -File | ForEach-Object {
    Get-Content -LiteralPath $_.FullName -Raw | ConvertFrom-Json
})
if ($parts.Count -ne $services.Count) { throw 'A release requires all eight service images.' }
$images = [ordered]@{}
foreach ($service in $services) {
    $matches = @($parts | Where-Object service -CEQ $service)
    if ($matches.Count -ne 1) { throw "Expected exactly one image for $service." }
    $part = $matches[0]
    if ($part.commit -cne $Commit -or $part.platform -ne 'linux/amd64') { throw "Mismatched commit/platform for $service." }
    if ($part.image -cnotmatch '^ghcr\.io/[a-z0-9._/-]+$' -or !$part.image.EndsWith("/$service")) { throw "Invalid repository for $service." }
    if ($part.digest -cnotmatch '^sha256:[a-f0-9]{64}$') { throw "Invalid digest for $service." }
    $images[$service] = "$($part.image)@$($part.digest)"
}
$prefixes = @($parts.image | ForEach-Object { $_.Substring(0, $_.LastIndexOf('/')) } | Sort-Object -Unique)
if ($prefixes.Count -ne 1) { throw 'Images belong to different release repositories.' }

New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$envLines = @('# Shared release images only. Never store installation secrets here.', 'API_PORT=8080')
foreach ($service in $services) { $envLines += "$($service.Replace('-','_').ToUpperInvariant())_IMAGE=$($images[$service])" }
$envLines | Set-Content -LiteralPath (Join-Path $OutputDirectory 'images.env') -Encoding utf8NoBOM
[ordered]@{ version=$Version; commit=$Commit; platform='linux/amd64'; workflow=$RunUrl; images=$images } |
    ConvertTo-Json -Depth 10 | Set-Content -LiteralPath (Join-Path $OutputDirectory 'images.json') -Encoding utf8NoBOM
$hashes = foreach ($file in 'images.env','images.json') {
    "$((Get-FileHash -LiteralPath (Join-Path $OutputDirectory $file) -Algorithm SHA256).Hash.ToLowerInvariant())  $file"
}
$hashes | Set-Content -LiteralPath (Join-Path $OutputDirectory 'images.sha256') -Encoding ascii
Write-Host "Release ${Version}: eight images pinned by digest."
