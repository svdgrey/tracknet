$ErrorActionPreference = 'Stop'
function Version([string] $requested, [string] $release) {
    & "$PSScriptRoot/Get-ImageVersion.ps1" -RequestedVersion $requested -ReleaseTag $release -RunNumber 123 -RunAttempt 2
}
if ((Version 'v1.2.3' '') -cne '1.2.3') { throw 'Manual version failed.' }
if ((Version '' 'v2.0.0-rc.1') -cne '2.0.0-rc.1') { throw 'Release version failed.' }
if ((Version '9.9.9' 'v1.2.3') -cne '1.2.3') { throw 'Git tag must take precedence over manual input.' }
$base = (Get-Content "$PSScriptRoot/../VERSION" -Raw).Trim()
if ((Version '' '') -cne "$base-ci.123.2") { throw 'Automatic version failed.' }
foreach ($invalid in @('last', '.last', '1.2', '1.2.3/other', '1.2.3+build', "1.2.3`nlast", '01.2.3')) {
    $rejected = $false
    try { Version $invalid '' | Out-Null } catch { $rejected = $true }
    if (!$rejected) { throw "Invalid version accepted: $invalid" }
}
Write-Host 'PASS: automatic, manual and release versions; unsafe/reserved tags rejected.'
