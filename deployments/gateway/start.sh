#!/usr/bin/env bash
set -euo pipefail
cd /opt/tracknet
base=(docker compose -f compose.db.yaml -f compose.preview.yaml -f compose.maps.yaml -f compose.collectors.yaml)
dc=("${base[@]}" -f compose.gateway.yaml)
mode=${1:---ssh}
case "$mode" in
  --demo-http) dc+=(-f compose.demo-http.yaml) ;;
  --ssh) ;;
  *) echo "Usage: $0 [--ssh|--demo-http]" >&2; exit 2 ;;
esac
"${dc[@]}" config -q
"${dc[@]}" config --format json | python3 -c '
import json,sys
s=json.load(sys.stdin)["services"]
assert not s["frontend"].get("ports") and not s["api"].get("ports")
assert all(not s[k].get("ports") for k in ("postgres","ua-nominatim","ua-osrm"))
ports={(p["host_ip"],str(p["published"])) for p in s["gateway"]["ports"]}
expected={("127.0.0.1","18420")}
if sys.argv[1]=="--demo-http":
    expected.add(("192.168.99.56","80"))
    assert s["api"]["environment"]["Authentication__RequireHttps"]=="false"
    assert s["gateway"]["environment"]["TRACKNET_PROXY_PROTO"]=="http"
assert ports==expected
assert not s["frontend"].get("volumes")
' "$mode"
"${dc[@]}" pull gateway api frontend
"${dc[@]}" run --rm --no-deps gateway nginx -t
old_api=$(docker inspect -f '{{.Image}}' "$("${base[@]}" ps -q api)")
old_web=$(docker inspect -f '{{.Image}}' "$("${base[@]}" ps -q frontend)")
docker tag "$old_api" tracknet/kvk-api:before-gateway
docker tag "$old_web" tracknet/kvk-frontend:before-gateway
rollback() {
  trap - EXIT
  echo "Gateway checks failed, restoring previous web containers"
  "${dc[@]}" stop gateway || true
  "${base[@]}" -f - up -d --no-deps --pull never api frontend <<'YAML'
services:
  api:
    image: tracknet/kvk-api:before-gateway
  frontend:
    image: tracknet/kvk-frontend:before-gateway
YAML
}
trap rollback EXIT
"${dc[@]}" up -d --no-deps --pull never api frontend
"${dc[@]}" up -d --no-deps --pull never --force-recreate gateway
url=http://127.0.0.1:18420
check() {
  local code
  code=$(curl -sS --max-time 15 -o /dev/null -w '%{http_code}' "$url$1") || return 1
  [[ "$code" == "$2" ]] || { echo "$1 HTTP $code, expected $2"; return 1; }
  echo "$1 HTTP $code"
}
for i in {1..40}; do
  if check /api/auth/csrf 204 2>/dev/null; then break; fi
  sleep 2
done
check /api/auth/csrf 204
check / 200
check /login 200
check /api/auth/me 401
check /api/docs/ 401
check /api/openapi/v1.json 401
check /tiles/unknown 404
check /internal/connections 404
curl -fsS --max-time 25 "$url/tiles/12/2395/1370.png" | python3 -c 'import sys; b=sys.stdin.buffer.read(); assert b.startswith(b"\x89PNG\r\n\x1a\n") and len(b)>1000'
echo "Kyiv PNG OK"
if [[ "$mode" == --demo-http ]]; then
  url=http://192.168.99.56
  check / 200
  check /api/docs/ 401
  curl -fsS -D - -o /dev/null "$url/api/auth/csrf" | python3 -c '
import sys
cookies=[line.lower() for line in sys.stdin if line.lower().startswith("set-cookie:")]
assert len(cookies)==2 and all("; secure" not in line for line in cookies)
print("HTTP CSRF cookies OK")'
fi
trap - EXIT
"${dc[@]}" ps gateway frontend api
echo "Gateway ready"
