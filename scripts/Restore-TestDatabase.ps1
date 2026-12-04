param(
    [Parameter(Mandatory)][string] $Container,
    [ValidatePattern('^[a-z][a-z0-9_]*$')][string] $Database = 'tracknet',
    [string] $Backup = (Join-Path $PSScriptRoot '../db-backup/tracknet-2024-06-24.dmp')
)
$ErrorActionPreference = 'Stop'

function Invoke-Postgres([string[]] $Arguments) {
    # Read the Aspire-generated password inside the container; never print or persist it on the host.
    & docker exec $Container sh -c 'export PGPASSWORD="$POSTGRES_PASSWORD"; exec "$@"' -- @Arguments
    if ($LASTEXITCODE -ne 0) { throw "PostgreSQL command failed (exit $LASTEXITCODE)." }
}

$backupPath = (Resolve-Path -LiteralPath $Backup).Path
$mountJson = & docker inspect $Container --format '{{json .Mounts}}'
if ($LASTEXITCODE -ne 0) { throw 'Container was not found.' }
$mounts = $mountJson | ConvertFrom-Json
if (-not ($mounts | Where-Object { $_.Type -eq 'volume' -and $_.Name -like 'tracknet.apphost-*-postgres-data' })) {
    throw 'Refusing restore: container does not use the TrackNet AppHost PostgreSQL volume.'
}
if ($Database -ne 'tracknet') {
    $exists = Invoke-Postgres -Arguments @('psql','-X','-w','-U','postgres','-d','postgres','-Atc',"SELECT 1 FROM pg_database WHERE datname='$Database';")
    if ($exists) { throw 'Target database already exists; refusing to overwrite it.' }
    Invoke-Postgres -Arguments @('createdb','-w','-U','postgres','-T','template0',$Database)
}
$count = Invoke-Postgres -Arguments @('psql', '-X', '-w', '-U', 'postgres', '-d', $Database, '-Atc',
    "SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace WHERE n.nspname='public';")
if ([int]$count -ne 0) { throw 'Refusing restore: public schema is not empty. Existing data will not be overwritten.' }

$listPath = Join-Path ([IO.Path]::GetTempPath()) ("tracknet-restore-" + [guid]::NewGuid().ToString('N') + '.list')
try {
    & docker cp $backupPath "${Container}:/tmp/tracknet-restore.dmp"
    if ($LASTEXITCODE -ne 0) { throw 'Could not copy backup.' }
    $toc = & docker exec $Container pg_restore --list /tmp/tracknet-restore.dmp
    if ($LASTEXITCODE -ne 0) { throw 'Could not read backup contents.' }
    # PostgreSQL 17 already has public; retain all other schema objects and data.
    $toc | Where-Object { $_ -notmatch '^\d+;\s+\d+\s+\d+\s+SCHEMA - public ' } |
        Set-Content -LiteralPath $listPath -Encoding utf8
    & docker cp $listPath "${Container}:/tmp/tracknet-restore.list"
    if ($LASTEXITCODE -ne 0) { throw 'Could not copy restore list.' }
    Invoke-Postgres -Arguments @('pg_restore', '-w', '-U', 'postgres', '-d', $Database,
        '--no-owner', '--no-privileges', '--exit-on-error', '--single-transaction',
        '--use-list=/tmp/tracknet-restore.list', '/tmp/tracknet-restore.dmp')
    Invoke-Postgres -Arguments @('psql', '-X', '-w', '-U', 'postgres', '-d', $Database,
        '-v', 'ON_ERROR_STOP=1', '-c', 'ANALYZE;')
    Write-Host 'Restore completed. Existing databases outside this container were not modified.'
}
finally {
    if (Test-Path -LiteralPath $listPath) { Remove-Item -LiteralPath $listPath }
    & docker exec $Container rm -f /tmp/tracknet-restore.dmp /tmp/tracknet-restore.list
}
