#!/usr/bin/env bash
set -Eeuo pipefail
if (( $# > 1 )) || [[ $# == 1 && $1 != --tiles-only ]]; then
  echo "Usage: $0 [--tiles-only]" >&2
  exit 2
fi
cd /opt/tracknet
exec 9>maps/geo.lock
flock -n 9 || { echo "Map build already running"; exit 1; }
trap 'echo "Failed at line $LINENO" >&2' ERR
dc=(docker compose -f compose.db.yaml -f compose.preview.yaml -f compose.maps.yaml)
(cd maps && sha256sum -c ukraine.sha256)
test -s maps/tiles/ukraine.mbtiles
mkdir -p maps/osrm maps/nominatim/postgres
pbf=maps/osrm/ukraine.osm.pbf
if [[ ! -e $pbf ]]; then ln maps/ukraine.osm.pbf "$pbf"; fi
[[ maps/ukraine.osm.pbf -ef $pbf ]] || { echo "Different OSRM input"; exit 1; }
if [[ ! -e maps/nominatim/geo.env ]]; then
  password=$(openssl rand -hex 32)
  (umask 077; set -C; printf 'NOMINATIM_PASSWORD=%s\n' "$password" >maps/nominatim/geo.env)
  unset password
fi
"${dc[@]}" config -q
image=ghcr.io/project-osrm/osrm-backend:v6.0.0
build() {
  docker run --rm --memory=11g --cpus=4 --network=none \
    -v "$PWD/maps/osrm:/data" "$image" "$@"
}
check_space() {
  (( $(df --output=avail -BG maps | tail -1 | tr -dc '0-9') >= $1 )) || { echo "Need $1 GiB available"; exit 1; }
}
# Only switch the frontend when TileServer GL serves a real PNG.
png() {
  curl -fsS --max-time 25 "$1" | python3 -c 'import sys; b=sys.stdin.buffer.read(); assert b.startswith(b"\x89PNG\r\n\x1a\n") and len(b)>1000'
}
wait_for() {
  local deadline=$((SECONDS+$1))
  shift
  until "$@" 2>/dev/null; do
    if (( SECONDS >= deadline )); then echo "Timed out: $*"; return 1; fi
    sleep 5
  done
}
echo "Starting Ukraine tiles"
"${dc[@]}" up -d --no-deps tiles
wait_for 150 png http://127.0.0.1:1234/styles/osm-bright/256/12/2395/1370.png
"${dc[@]}" up -d --no-deps api frontend
wait_for 90 png http://127.0.0.1:18420/tiles/12/2395/1370.png
echo "TrackNet PNG OK"
if [[ ${1:-} == --tiles-only ]]; then exit 0; fi
if [[ ! -f maps/osrm/ready.sha256 ]]; then
  check_space 95
  "${dc[@]}" pull ua-osrm ua-nominatim
  echo "Building OSRM"
  build osrm-extract -t 3 -p /opt/car.lua /data/ukraine.osm.pbf
  build osrm-partition -t 3 /data/ukraine.osrm
  build osrm-customize -t 3 /data/ukraine.osrm
  cp maps/ukraine.sha256 maps/osrm/ready.sha256
fi
cmp maps/ukraine.sha256 maps/osrm/ready.sha256
"${dc[@]}" up -d --no-deps ua-osrm
ip() {
  docker inspect -f '{{range .NetworkSettings.Networks}}{{.IPAddress}}{{end}}' "$("${dc[@]}" ps -q "$1")"
}
route() {
  curl -fsS --max-time 10 "http://$(ip ua-osrm):5000/route/v1/driving/30.5234,50.4501;30.511,50.443?overview=false" |
    python3 -c 'import sys,json; d=json.load(sys.stdin); assert d["code"]=="Ok" and d["routes"][0]["distance"]>0'
}
wait_for 180 route
echo "Kyiv route OK"
if [[ ! -f maps/nominatim/source.sha256 ]]; then
  check_space 80
  cp maps/ukraine.sha256 maps/nominatim/source.sha256
fi
cmp maps/ukraine.sha256 maps/nominatim/source.sha256
echo "Starting Nominatim import or reusing existing database"
"${dc[@]}" up -d --no-deps ua-nominatim
geocode() {
  local url="http://$(ip ua-nominatim):8080"
  curl -fsS --max-time 12 "$url/search?format=jsonv2&q=Kyiv&countrycodes=ua" |
    python3 -c 'import sys,json; assert any(abs(float(p["lat"])-50.45)<0.2 and abs(float(p["lon"])-30.52)<0.2 for p in json.load(sys.stdin))' || return 1
  curl -fsS --max-time 12 "$url/reverse?format=jsonv2&lat=50.45&lon=30.52" |
    python3 -c 'import sys,json; assert json.load(sys.stdin)["address"]["country_code"]=="ua"'
}
wait_for 86400 geocode
echo "Kyiv search and reverse geocoding OK"
