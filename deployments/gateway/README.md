# KVK HTTP gateway

Run from /opt/tracknet. Copy compose.gateway.yaml to this directory and the
gateway directory next to it. Keep the deployed compose.collectors.yaml
with both release images pinned by digest. The offline collector overlay
in the repository references a different pair of locally loaded tags.

```bash
cd /opt/tracknet
sudo bash gateway/start.sh
```

The script pulls the web release from GHCR (default 0.1.14, configurable via `TRACKNET_WEB_VERSION` in .env) and the pinned Nginx image, validates Nginx and updates only
api, frontend and gateway. The API runs its normal database migrations.
If startup checks fail the previous web images and port mapping are restored.
Database migrations are not reverted.

## Temporary HTTP demo

Copy `compose.demo-http.yaml` next to `compose.gateway.yaml` and run
`bash gateway/launch-demo.sh` from /opt/tracknet. This adds the LAN listener
at http://srv4track03.kvk.lan and sets `Authentication__RequireHttps=false`
only on this installation. HTTP exposes credentials and session cookies to
network interception. Use a limited demo account. Keep API keys off HTTP.
Run `sudo bash gateway/start.sh --ssh` to remove the LAN listener and restore
the production cookie policy. Sign out demo sessions before switching.

Use the following file order for subsequent Compose operations. Append `-f compose.demo-http.yaml` during the demo. Omitting the
gateway overlay would give the frontend the port already held by the gateway.

```bash
sudo docker compose -f compose.db.yaml -f compose.preview.yaml -f compose.maps.yaml -f compose.collectors.yaml -f compose.gateway.yaml ps
```

Keep the HTTP port on loopback. From a workstation use
`ssh -N -L 127.0.0.1:18420:127.0.0.1:18420 admin@srv4track03.kvk.lan`
and open http://localhost:18420/. The forwarding header preserves the existing
Secure cookie configuration for the localhost SSH preview. Use a trusted TLS
certificate before serving the LAN hostname.

| Path | Destination |
| --- | --- |
| / | Angular frontend |
| /api/ | TrackNet API |
| /api/docs/ | Scalar after browser login |
| /api/openapi/v1.json | Authenticated OpenAPI document |
| /tiles/{z}/{x}/{y}.png | TileServer GL |
| /api/routing/route | Authorized POST via API to OSRM |
| /api/geocoding/search | Authorized POST via API to Nominatim |

The tile renderer retains its loopback-only maintenance port for the map build
script. Tracker TCP ports remain separate. Browser traffic uses one origin.
