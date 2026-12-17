#!/usr/bin/env bash
set -euo pipefail
cd -- "$(dirname -- "$0")"
if [[ $# != 1 || ! $1 =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]]; then
    echo "Usage: sudo ./update.sh X.Y.Z" >&2
    exit 2
fi
exec 9<.
flock -n 9 || { echo 'Another update is running.' >&2; exit 1; }
services=(api frontend vitex-legacy itrack-a1)
previous=$(sed -n 's/^TRACKNET_VERSION=//p' .env)
[[ $previous =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo 'Check TRACKNET_VERSION in .env' >&2; exit 1; }
export TRACKNET_VERSION="$1"
echo "TrackNet $previous -> $TRACKNET_VERSION"
docker compose config -q
docker compose pull "${services[@]}"

# Keep ownership and permissions when invoked via sudo.
tmp=$(mktemp .env.update.XXXXXXXX)
trap 'rm -f -- "$tmp"' EXIT
cp -p .env "$tmp"
sed "s/^TRACKNET_VERSION=.*/TRACKNET_VERSION=$TRACKNET_VERSION/" .env > "$tmp"
apply() {
    docker compose up -d --no-deps --pull never --wait --wait-timeout 90 "${services[@]}"
}
if apply && mv -fT "$tmp" .env; then
    docker compose ps "${services[@]}"
    echo "TrackNet $TRACKNET_VERSION running"
else
    echo "Update failed. Restoring TrackNet $previous" >&2
    export TRACKNET_VERSION="$previous"
    apply
    exit 1
fi
