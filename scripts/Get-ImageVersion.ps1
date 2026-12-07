param(
    [string] $RequestedVersion,
    [string] $ReleaseTag,
    [string] $VersionFile = "$PSScriptRoot/../VERSION",
    [Parameter(Mandatory)][ValidatePattern('^[0-9]+$')][string] $RunNumber,
    [Parameter(Mandatory)][ValidatePattern('^[0-9]+$')][string] $RunAttempt
)
$ErrorActionPreference = 'Stop'
$version = if ($ReleaseTag) { $ReleaseTag } elseif ($RequestedVersion) { $RequestedVersion } else {
    "$( (Get-Content -LiteralPath $VersionFile -Raw).Trim() )-ci.$RunNumber.$RunAttempt"
}
$version = $version -creplace '^v', ''
if ($version.Length -gt 128 -or $version -cnotmatch '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(-[0-9A-Za-z]+([.-][0-9A-Za-z]+)*)?$') {
    throw 'Use a version such as 1.2.3 or 1.2.3-rc.1 (an optional v prefix is accepted).'
}
$version
