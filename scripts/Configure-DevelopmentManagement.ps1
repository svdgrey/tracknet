param([Parameter(Mandatory)][string] $IdentityContainer, [string] $IdentityVolume = 'tracknet-identity-data')
$ErrorActionPreference = 'Stop'
$identity = docker inspect $IdentityContainer | ConvertFrom-Json
if ($LASTEXITCODE -ne 0 -or -not ($identity[0].Mounts | Where-Object { $_.Name -eq $IdentityVolume })) { throw 'Not the TrackNet local identity provider.' }
$adminPassword = ($identity[0].Config.Env | Where-Object { $_.StartsWith('KC_BOOTSTRAP_ADMIN_PASSWORD=') }).Substring('KC_BOOTSTRAP_ADMIN_PASSWORD='.Length)
$secretEntry = $identity[0].Config.Env | Where-Object { $_.StartsWith('TRACKNET_MANAGEMENT_SECRET=') }
if (-not $secretEntry) { throw 'Restart the updated Aspire AppHost first.' }
$secret = $secretEntry.Substring('TRACKNET_MANAGEMENT_SECRET='.Length)
$base = 'http://localhost:18080'
try {
    $token = Invoke-RestMethod "$base/realms/master/protocol/openid-connect/token" -Method Post -Body @{ grant_type='password';client_id='admin-cli';username='admin';password=$adminPassword }
    $headers = @{ Authorization = 'Bearer ' + $token.access_token }
    $admin = "$base/admin/realms/tracknet"
    # Only admin can edit username in the existing profile configuration. The realm must allow renames.
    Invoke-RestMethod $admin -Method Put -Headers $headers -ContentType 'application/json' -Body '{"editUsernameAllowed":true}' | Out-Null
    $client = Invoke-RestMethod "$admin/clients?clientId=tracknet-management" -Headers $headers
    $body = @{clientId='tracknet-management';enabled=$true;publicClient=$false;secret=$secret;serviceAccountsEnabled=$true;standardFlowEnabled=$false;directAccessGrantsEnabled=$false;implicitFlowEnabled=$false;fullScopeAllowed=$false} | ConvertTo-Json
    if ($client.Count -eq 0) { Invoke-RestMethod "$admin/clients" -Method Post -Headers $headers -ContentType 'application/json' -Body $body | Out-Null }
    else { Invoke-RestMethod "$admin/clients/$($client[0].id)" -Method Put -Headers $headers -ContentType 'application/json' -Body $body | Out-Null }
    $client = Invoke-RestMethod "$admin/clients?clientId=tracknet-management" -Headers $headers
    $account = Invoke-RestMethod "$admin/clients/$($client[0].id)/service-account-user" -Headers $headers
    # Keycloak 26.8.2 requires the realm Admin API audience, supplied by this built-in scope.
    $scopes = Invoke-RestMethod "$admin/client-scopes" -Headers $headers
    $adminScope = $scopes | Where-Object name -eq 'kc-admin-api'
    if (-not $adminScope) { throw 'Required kc-admin-api scope missing.' }
    Invoke-RestMethod "$admin/clients/$($client[0].id)/default-client-scopes/$($adminScope.id)" -Method Put -Headers $headers | Out-Null
    $realmClient = Invoke-RestMethod "$admin/clients?clientId=realm-management" -Headers $headers
    $roles = @('manage-users','view-users','query-users') | ForEach-Object { Invoke-RestMethod "$admin/clients/$($realmClient[0].id)/roles/$_" -Headers $headers }
    $rolesJson = ConvertTo-Json -InputObject @($roles) -Depth 10
    Invoke-RestMethod "$admin/users/$($account.id)/role-mappings/clients/$($realmClient[0].id)" -Method Post -Headers $headers -ContentType 'application/json' -Body $rolesJson | Out-Null
    Invoke-RestMethod "$admin/clients/$($client[0].id)/scope-mappings/clients/$($realmClient[0].id)" -Method Post -Headers $headers -ContentType 'application/json' -Body $rolesJson | Out-Null
    Write-Host 'TrackNet management service account configured. No user passwords changed.'
}
catch { throw "Management setup failed (HTTP $($_.Exception.Response.StatusCode), line $($_.InvocationInfo.ScriptLineNumber))." }
finally { $adminPassword=$null; $secret=$null; $secretEntry=$null; $token=$null; $headers=$null; $body=$null }
