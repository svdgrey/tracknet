param(
    [Parameter(Mandatory)][string] $DatabaseContainer,
    [Parameter(Mandatory)][string] $IdentityContainer,
    [ValidatePattern('^[a-z][a-z0-9_]*$')][string] $Database = 'tracknet',
    [string] $IdentityVolume = 'tracknet-identity-data',
    [string] $DatabaseDataDirectory
)
$ErrorActionPreference = 'Stop'
# Local restored backup only. No plaintext export files, logging of records or password updates in PostgreSQL.
$databaseInfo = docker inspect $DatabaseContainer | ConvertFrom-Json
if ($LASTEXITCODE -ne 0 -or -not ($databaseInfo[0].Mounts | Where-Object { $_.Name -like 'tracknet.apphost-*-postgres-data' -or ($DatabaseDataDirectory -and $_.Type -eq 'bind' -and $_.Source -eq $DatabaseDataDirectory -and $_.Destination -eq '/var/lib/postgresql/data' -and $databaseInfo[0].Config.Labels.'tracknet.test') })) { throw 'Not a TrackNet test database.' }
$identity = docker inspect $IdentityContainer | ConvertFrom-Json
if ($LASTEXITCODE -ne 0 -or -not ($identity[0].Mounts | Where-Object { $_.Name -eq $IdentityVolume })) { throw 'Not the TrackNet local identity provider.' }
$adminPassword = ($identity[0].Config.Env | Where-Object { $_.StartsWith('KC_BOOTSTRAP_ADMIN_PASSWORD=') }).Substring('KC_BOOTSTRAP_ADMIN_PASSWORD='.Length)
$base = 'http://localhost:18080'
$stage = 'admin authentication'
try {
    $token = Invoke-RestMethod "$base/realms/master/protocol/openid-connect/token" -Method Post -Body @{
        grant_type='password'; client_id='admin-cli'; username='admin'; password=$adminPassword
    }
    $headers = @{ Authorization = 'Bearer ' + $token.access_token }
    $stage = 'profile configuration'
    # Users cannot change the immutable legacy link through the Keycloak account/profile API.
    $userProfileJson = @{
        attributes=@(
            @{ name='username'; required=@{roles=@('user','admin')}; permissions=@{view=@('admin','user');edit=@('admin')} },
            @{ name='firstName'; permissions=@{view=@('admin','user');edit=@('admin')} },
            @{ name='lastName'; permissions=@{view=@('admin','user');edit=@('admin')} },
            @{ name='email'; permissions=@{view=@('admin','user');edit=@('admin')} },
            @{ name='tracknet_user_id'; permissions=@{view=@('admin');edit=@('admin')} }
        )
    } | ConvertTo-Json -Depth 10
    Invoke-RestMethod "$base/admin/realms/tracknet/users/profile" -Method Put -Headers $headers -ContentType 'application/json' -Body ([Text.Encoding]::UTF8.GetBytes($userProfileJson)) | Out-Null
    $rows = docker exec $DatabaseContainer sh -c 'export PGPASSWORD="$POSTGRES_PASSWORD"; exec "$@"' -- psql -X -w -U postgres -d $Database -Atc "SELECT coalesce(json_agg(u),'[]'::json) FROM (SELECT id,username,password,firstname,lastname,enabled FROM public.principal ORDER BY id) u;"
    if ($LASTEXITCODE -ne 0) { throw 'Cannot read restored users.' }
    $users = ($rows -join "`n") | ConvertFrom-Json
    $stage = 'user import'
    if (($users | Group-Object { $_.username.ToLowerInvariant() } | Where-Object Count -gt 1)) { throw 'Duplicate usernames need manual resolution.' }
    $created = 0
    $skipped = 0
    foreach ($user in $users) {
        $existing = Invoke-RestMethod "$base/admin/realms/tracknet/users?username=$([Uri]::EscapeDataString($user.username))&exact=true" -Headers $headers
        if ($existing.Count -gt 0) {
            if ($existing.Count -ne 1 -or $existing[0].attributes.tracknet_user_id[0] -ne [string]$user.id) { throw 'Existing identity has a different legacy link.' }
            $skipped++
            continue # Never reset an existing user's password on rerun.
        }
        if ($user.password.StartsWith('!oidc:')) { throw 'Managed account has no legacy password. Restore the identity volume or reset its password through TrackNet.' }
        $payload = @{
            username=$user.username; enabled=$user.enabled; firstName=$user.firstname; lastName=$user.lastname
            attributes=@{ tracknet_user_id=@([string]$user.id) }
            credentials=@(@{type='password'; value=$user.password; temporary=$false})
            requiredActions=@()
        } | ConvertTo-Json -Depth 8
        Invoke-RestMethod "$base/admin/realms/tracknet/users" -Method Post -Headers $headers -ContentType 'application/json' -Body ([Text.Encoding]::UTF8.GetBytes($payload)) | Out-Null
        $created++
    }
    Write-Host "Imported $created identities; $skipped already linked identities unchanged. PostgreSQL was read-only."
}
catch {
    if ($stage -eq 'profile configuration') { Write-Host $_.ErrorDetails.Message }
    throw "Local identity import failed at $stage (HTTP $($_.Exception.Response.StatusCode), line $($_.InvocationInfo.ScriptLineNumber)). No credentials were logged."
}
finally { $rows=$null; $users=$null; $payload=$null; $token=$null; $headers=$null; $adminPassword=$null }
