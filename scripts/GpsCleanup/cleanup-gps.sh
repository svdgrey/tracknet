#!/bin/sh
# Run from the TrackNet Compose directory with the published GpsCleanup files together.
set -eu
if [ "$#" -eq 0 ]; then set -- --preview; fi
case "$1" in
    --preview) [ "$#" -eq 1 ] || exit 2 ;;
    --apply) [ "$#" -eq 4 ] || { echo 'Usage: --apply DELETE NORMALIZE REFRESH' >&2; exit 2; } ;;
    *) echo 'Usage: --preview | --apply DELETE NORMALIZE REFRESH' >&2; exit 2 ;;
esac
dir=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
test -f "$dir/GpsCleanup.dll" || { echo 'Use the published GpsCleanup directory.' >&2; exit 1; }
pg=$(docker compose ps -q postgres)
test -n "$pg" || { echo 'PostgreSQL service not found.' >&2; exit 1; }
test "$(docker exec "$pg" printenv POSTGRES_DB)" = tracknet || exit 1
PGPASSWORD=$(docker exec "$pg" printenv POSTGRES_PASSWORD)
export PGPASSWORD
exec docker run --rm --network "container:$pg" -v "$dir:/app:ro" \
    -e PGPASSWORD -e GPS_LEGACY_TIME_ZONE -e GPS_MAX_FUTURE_SECONDS -e GPS_MAX_SPEED_KMH \
    -e 'TRACKNET_CLEANUP_CONNECTION=Host=127.0.0.1;Port=5432;Username=postgres;Database=tracknet' \
    mcr.microsoft.com/dotnet/aspnet:11.0 dotnet /app/GpsCleanup.dll tracknet "$@"
