#!/usr/bin/env bash
set -euo pipefail
cd /opt/tracknet
dc=(docker compose -f compose.db.yaml -f compose.preview.yaml -f compose.maps.yaml -f compose.collectors.yaml)
"${dc[@]}" config -q
[[ $(docker inspect -f '{{.State.Health.Status}}' "$("${dc[@]}" ps -q postgres)") == healthy ]]
load_receiver() {
  local archive="$1-single-session.tar" image="tracknet/$1:single-session"
  printf '%s  %s\n' "$2" "$archive" | sha256sum -c -
  docker load -i "$archive"
  [[ $(docker image inspect -f '{{.Id}}' "$image") == "sha256:$3" ]] || { echo "Unexpected $1 image"; exit 1; }
}
load_receiver vitex-legacy 50fe80056e2c69a9543e5d5f06f87833431844c9e4c4594e6d5e24255a15bf96 61968e43955cbda619f4ca6b2ba03dc8e56aa6cbffd243bd5637947abe73d5f3
load_receiver itrack-a1 313983d54a928fab86728436b243e8d9df11748ff72a151f9ae828f3df86c9fb a4753602ec2695abe730a988ae30d7319ca6a2a4acc9e937f635eb9f152d75b7
start_receiver() {
  local service=$1 port=$2 id ip
  "${dc[@]}" up -d --no-deps "$service"
  for attempt in {1..45}; do
    id=$("${dc[@]}" ps -q "$service")
    ip=$(docker inspect -f '{{range .NetworkSettings.Networks}}{{.IPAddress}}{{end}}' "$id" 2>/dev/null || true)
    if [[ -n "$ip" ]] && curl -fs --max-time 3 "http://$ip:$port/health" >/dev/null; then
      echo "$service healthy"
      return 0
    fi
    sleep 2
  done
  echo "$service health check failed. Inspect docker logs --tail 50 kvk-$service-1" >&2
  return 1
}
start_receiver vitex-legacy 5189
start_receiver itrack-a1 5192

"${dc[@]}" ps api vitex-legacy itrack-a1
