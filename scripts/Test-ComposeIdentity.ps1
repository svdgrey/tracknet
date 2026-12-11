param(
    [Parameter(Mandatory)][string] $OutputDirectory,
    [string] $Environment = 'identity-check'
)
$ErrorActionPreference = 'Stop'
$output = (Resolve-Path $OutputDirectory).Path
$modelText = & docker compose --env-file (Join-Path $output ".env.$Environment") -f (Join-Path $output 'docker-compose.yaml') config --format json
if ($LASTEXITCODE -ne 0) { throw 'Invalid Compose configuration.' }
$model = $modelText | ConvertFrom-Json
$modelText = $null
if ($model.services.PSObject.Properties.Name -contains 'identity' -or $model.services.PSObject.Properties.Name -contains 'identity-db') {
    throw 'Keycloak services must not be present in a new deployment.'
}
if (!$model.services.api -or !$model.services.frontend) { throw 'API and frontend are required.' }
if ($model.services.api.environment.PSObject.Properties.Name -contains 'Authentication__Authority') {
    throw 'Obsolete OIDC configuration is still present.'
}
foreach ($service in $model.services.PSObject.Properties.Value) {
    if ($service.depends_on -and @($service.depends_on.PSObject.Properties.Name | Where-Object { $_ -in 'identity','identity-db' }).Count) {
        throw 'Obsolete Keycloak dependency is still present.'
    }
}
Write-Host 'PASS: local Identity deployment; no Keycloak services, authority or dependencies. Login/import/session integration is covered by LocalIdentityTests and ServerSessionTests.'
