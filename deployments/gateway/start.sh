#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
[[ $# == 0 ]] || { echo "Configure the gateway in .env and run without arguments" >&2; exit 2; }
# Use the same COMPOSE_FILE, project and profiles as ordinary Compose commands.
settings=$(docker compose config --format json | python3 -c '
import json,sys,re
s=json.load(sys.stdin)["services"]
for name in ("api","frontend","tiles","osrm","ua-osrm","nominatim","ua-nominatim","postgres"):
    if s.get(name,{}).get("ports"):
        sys.exit(name+" must not publish host ports")
g=s["gateway"]
e=g["environment"]
host=e["PUBLIC_HOST"]
if not re.fullmatch(r"[a-z0-9.-]+",host): sys.exit("Set PUBLIC_HOST to a lowercase hostname")
ports={p["target"]:p for p in g["ports"]}
if len(ports)!=len(g["ports"]) or set(ports) not in ({8080},{8080,8081}):
    sys.exit("Unexpected gateway port mappings")
port=ports[8080]
bind=port["host_ip"]
redirect=ports.get(8081)
native=e["TLS_TERMINATION"]=="gateway" and e["HTTPS_ENABLED"]=="true"
if native!=bool(redirect) or (redirect and (redirect["host_ip"]!=bind
    or str(port["published"])!=e["HTTPS_PORT"] or redirect["published"]==port["published"])):
    sys.exit("Check HTTP_PORT and HTTPS_PORT for the TLS gateway")
if e["TLS_TERMINATION"]=="proxy" and bind!="127.0.0.1":
    sys.exit("The HTTP listener behind a TLS proxy must bind to 127.0.0.1")
if e["HTTPS_ENABLED"] != s["api"]["environment"]["Authentication__RequireHttps"]:
    sys.exit("Cookie policy mismatch")
if bind=="0.0.0.0": bind="127.0.0.1"
print("https" if native else "http",host,port["published"],bind,redirect["published"] if redirect else "-")
')
read -r scheme host port bind redirect_port <<<"$settings"
docker compose pull gateway api frontend
docker compose run --rm --no-deps gateway nginx -t
# Keep the previous local images for recovery without changing the database or providers.
tag=before-gateway-$(date +%s)
for service in api frontend; do
  old=$(docker compose ps -q "$service")
  if [[ -n $old ]]; then
    docker tag "$(docker inspect -f '{{.Image}}' "$old")" "ghcr.io/svdgrey/tracknet/$service:$tag"
  fi
done
rollback() {
  trap - EXIT
  echo "Gateway checks failed. Stopping the listener and restoring previous web images if available." >&2
  docker compose stop gateway || true
  if docker image inspect "ghcr.io/svdgrey/tracknet/api:$tag" "ghcr.io/svdgrey/tracknet/frontend:$tag" >/dev/null 2>&1; then
    TRACKNET_VERSION="$tag" docker compose up -d --no-deps --pull never api frontend
  fi
}
trap rollback EXIT
docker compose up -d --no-deps --pull never api frontend
docker compose up -d --no-deps --pull never --force-recreate gateway
check() {
  local code
  code=$(curl --noproxy "*" --resolve "$host:$port:$bind" -sS --max-time 15 -o /dev/null -w '%{http_code}' "$scheme://$host:$port$1") || return 1
  [[ "$code" == "$2" ]] || { echo "$1 HTTP $code, expected $2" >&2; return 1; }
  echo "$1 HTTP $code"
}
for i in {1..40}; do
  if check /api/auth/csrf 204 2>/dev/null; then break; fi
  sleep 2
done
check /api/auth/csrf 204
if [[ $redirect_port != - ]]; then
  path='/api/docs/?check=redirect'
  suffix=":$port"
  if [[ $port == 443 ]]; then suffix=""; fi
  result=$(curl --noproxy "*" --resolve "$host:$redirect_port:$bind" -sS --max-time 10 -o /dev/null \
    -w '%{http_code} %{redirect_url}' "http://$host:$redirect_port$path")
  [[ $result == "308 https://$host$suffix$path" ]] || { echo "Invalid HTTPS redirect" >&2; exit 1; }
  echo "HTTP $redirect_port -> HTTPS $port OK"
fi
check / 200
check /login 200
check /api/auth/me 401
check /api/docs/ 200
check /api/openapi/scalar.json 200
check /api/openapi/v1.json 200
check /api/monitoring/config 401
check /api/monitoring/tiles/12/2395/1370.png 401
check /tiles/12/2395/1370.png 404
check /osrm/route 404
check /nominatim/search 404
check /internal/connections 404
trap - EXIT
docker compose ps gateway frontend api
echo "Gateway ready"
