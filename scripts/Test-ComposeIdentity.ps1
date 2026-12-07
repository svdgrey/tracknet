param(
    [Parameter(Mandatory)][string] $OutputDirectory,
    [string] $Environment = 'identity-check'
)
$ErrorActionPreference = 'Stop'
$output = (Resolve-Path $OutputDirectory).Path
$project = 'tracknet-identity-test-' + [Guid]::NewGuid().ToString('N').Substring(0, 10)
$frontend = "$project-frontend"
$compose = @('compose', '-p', $project, '--env-file', (Join-Path $output ".env.$Environment"), '-f', (Join-Path $output 'docker-compose.yaml'))
$modelText = & docker @compose config --format json
if ($LASTEXITCODE -ne 0) { throw 'Invalid Compose configuration.' }
$model = $modelText | ConvertFrom-Json
$modelText = $null
if (-not $model.services.identity -or -not $model.services.'identity-db') { throw 'Bundled identity is missing.' }
if ($model.services.identity.ports -or $model.services.'identity-db'.ports) { throw 'Identity ports must remain private.' }
foreach ($volume in $model.volumes.PSObject.Properties.Value) {
    if ($volume.external -or -not $volume.name.StartsWith("${project}_")) { throw 'Test requires isolated Compose volumes.' }
}
if ($model.services.identity.volumes) { throw 'Unexpected identity mounts: refusing to use existing identity data.' }
$origin = $model.services.identity.environment.TRACKNET_PUBLIC_ORIGIN
if ($origin -ne 'https://tracknet.example.invalid') { throw 'Generate test artifacts with public-origin=https://tracknet.example.invalid.' }

function Wait-Identity([string] $base) {
    $until = [DateTime]::UtcNow.AddSeconds(120)
    do {
        $identityId = & docker @compose ps -aq identity
        if ($identityId -and (& docker inspect $identityId --format '{{.State.Running}}') -ne 'true') {
            throw 'Test Keycloak exited before becoming ready; inspect its startup configuration.'
        }
        try {
            return Invoke-RestMethod "$base/realms/tracknet/.well-known/openid-configuration" -TimeoutSec 3
        } catch { Start-Sleep -Seconds 1 }
    } while ([DateTime]::UtcNow -lt $until)
    throw 'Identity did not become ready within 120 seconds.'
}

try {
    & docker @compose up -d identity
    if ($LASTEXITCODE -ne 0) { throw 'Cannot start isolated identity containers.' }
    & docker run -d --name $frontend --network "${project}_aspire" -p '127.0.0.1::8080' --env 'API_URL=http://127.0.0.1:9' --env 'IDENTITY_URL=http://identity:8080' $model.services.frontend.image | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Cannot start test frontend.' }
    $port = (& docker port $frontend 8080).Split(':')[-1]
    $base = "http://127.0.0.1:$port/identity"
    $metadata = Wait-Identity $base
    if ($metadata.issuer -ne "$origin/identity/realms/tracknet") { throw 'Wrong public OIDC issuer.' }
    $spa = Invoke-WebRequest "http://127.0.0.1:$port/monitoring"
    if ($spa.Content -notmatch '<app-root') { throw 'Angular SPA fallback is broken.' }
    Write-Host 'Nginx SPA and identity proxy: OK; public HTTPS issuer: OK.'

    $admin = Invoke-RestMethod "$base/realms/master/protocol/openid-connect/token" -Method Post -Body @{
        grant_type='password'; client_id='admin-cli'; username='admin'; password=$model.services.identity.environment.KC_BOOTSTRAP_ADMIN_PASSWORD
    }
    $headers = @{ Authorization = 'Bearer ' + $admin.access_token }
    $adminBase = "$base/admin/realms/tracknet"
    $web = (Invoke-RestMethod "$adminBase/clients?clientId=tracknet-web" -Headers $headers)[0]
    if ($web.redirectUris.Count -ne 1 -or $web.redirectUris[0] -ne "$origin/signin-oidc" -or
        $web.attributes.'post.logout.redirect.uris' -ne "$origin/signout-callback-oidc" -or
        $web.attributes.'pkce.code.challenge.method' -ne 'S256' -or $web.directAccessGrantsEnabled -or $web.serviceAccountsEnabled) {
        $safeDetails = $web | Select-Object redirectUris, directAccessGrantsEnabled, serviceAccountsEnabled, @{n='pkce';e={$_.attributes.'pkce.code.challenge.method'}}, @{n='logout';e={$_.attributes.'post.logout.redirect.uris'}} | ConvertTo-Json -Compress
        throw "Web client redirects or authentication restrictions are wrong: $safeDetails"
    }
    $profile = Invoke-RestMethod "$adminBase/users/profile" -Headers $headers
    $link = $profile.attributes | Where-Object name -eq tracknet_user_id
    if (-not $link -or $link.permissions.edit.Count -ne 1 -or $link.permissions.edit[0] -ne 'admin') { throw 'Legacy user link is not admin-only.' }
    Write-Host 'Imported redirect/logout URLs, PKCE and admin-only user link: OK.'

    $service = Invoke-RestMethod "$base/realms/tracknet/protocol/openid-connect/token" -Method Post -Body @{
        grant_type='client_credentials'; client_id='tracknet-management'; client_secret=$model.services.identity.environment.TRACKNET_MANAGEMENT_SECRET
    }
    $serviceHeaders = @{ Authorization = 'Bearer ' + $service.access_token }
    $username = 'compose-smoke-' + [Guid]::NewGuid().ToString('N')
    $body = @{username=$username;enabled=$true;attributes=@{tracknet_user_id=@('987654321')}} | ConvertTo-Json -Depth 5
    Invoke-RestMethod "$adminBase/users" -Headers $serviceHeaders -Method Post -ContentType application/json -Body $body | Out-Null
    $user = (Invoke-RestMethod "$adminBase/users?username=$username&exact=true" -Headers $serviceHeaders)[0]
    if ($user.attributes.tracknet_user_id[0] -ne '987654321') { throw 'Management client cannot persist the legacy user link.' }
    # The service may manage users, but must not administer realm configuration.
    $denied = Invoke-WebRequest "$adminBase" -Headers $serviceHeaders -Method Put -ContentType application/json -Body '{"displayName":"must-not-change"}' -SkipHttpErrorCheck
    if ([int]$denied.StatusCode -ne 403) { throw 'Management client has unexpected realm-admin access.' }
    Write-Host 'Management client can create/read linked users; realm administration denied: OK.'

    & docker @compose restart identity | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Cannot restart test identity.' }
    $null = Wait-Identity $base
    $persisted = Invoke-RestMethod "$adminBase/users/$($user.id)" -Headers $headers
    if ($persisted.username -ne $username) { throw 'Identity data did not survive restart.' }
    Invoke-RestMethod "$adminBase/users/$($user.id)" -Headers $headers -Method Delete | Out-Null
    Write-Host 'User and realm persisted through Keycloak restart: OK.'
} finally {
    & docker rm -f $frontend 2>$null | Out-Null
    & docker @compose down --volumes --remove-orphans | Out-Null
    $model=$null; $admin=$null; $service=$null; $headers=$null; $serviceHeaders=$null
}
