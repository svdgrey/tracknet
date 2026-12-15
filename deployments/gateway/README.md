# TrackNet gateway

Use the same `compose.gateway.yaml` and `gateway/` directory on each Linux host.
Merge [the example](../.env.example) into the private `/opt/tracknet/.env`.
Keep the existing Compose project name, database settings, passwords and collector versions.
Rename `TRACKNET_WEB_VERSION` to `TRACKNET_VERSION` in .env when upgrading the Compose files.
Use a published tag without the leading v, for example `TRACKNET_VERSION=0.1.14`.
The API, frontend and both collectors use that tag. Changing .env alone does not restart containers.
Use `compose.yaml` for PostgreSQL, API and frontend. It replaces the separate database and preview files.
Set `COMPOSE_PROJECT_NAME` to the existing project name and keep `./data` in place.
Configure `COMPOSE_FILE` with the base file, any provider and collector overlays, then `compose.gateway.yaml`.
For a generated stack this can be `docker-compose.yaml:compose.gateway.yaml`.
The base must provide api, frontend and the aspire network. Remove old public proxy routes and provider port mappings.

## Listener

Set `PUBLIC_HOST` to a lowercase DNS name without scheme or port. Requests with other Host values return 421.

Keep `compose.gateway.yaml` last in `COMPOSE_FILE`. Remove any old HTTPS overlay
from that list. Replace `GATEWAY_PORT` with `HTTP_PORT` and `HTTPS_PORT`.
Set `PUBLIC_ORIGIN` to the browser URL, including a nonstandard port if applicable.

| HTTPS_ENABLED | TLS_TERMINATION | Published ports |
| --- | --- | --- |
| false | gateway | Only HTTP_PORT (default 80) on GATEWAY_BIND |
| true | gateway | HTTPS_PORT (default 443) and HTTP_PORT for a 308 redirect |
| true | proxy | Only HTTP_PORT on 127.0.0.1. Use 18420 behind a host TLS proxy that preserves Host. |

For native HTTPS, install `certs/fullchain.pem` and `certs/privkey.pem`.
The host must trust the issuer for startup checks. Set `HTTPS_ENABLED=true`
and run `sudo bash gateway/start.sh` to apply the new listener and cookie policy.
The redirect preserves the path and query. Use HTTPS directly for credentials.

HTTP exposes cookies, passwords and keys to interception. Use HTTPS for real credentials.
After the demo, revoke demo sessions and replace the cookie name.

## Map providers

Only the API uses `TILES_URL`, `OSRM_URL` and `NOMINATIM_URL`. Empty disables the corresponding provider.
Use a complete PNG XYZ template for tiles and HTTP(S) base URLs for routing and address search.
The API returns only the same-origin tile template and caches PNGs after checking map.read.
With this overlay, the single configured tile template takes precedence over legacy Map:Sources.
Preserve provider attribution and use providers that permit server-side requests.
Access control covers TrackNet. Restrict access to separately hosted providers at their own network boundary.

`COMPOSE_PROFILES` controls local services independently of the URLs.
Use `tiles,osrm,nominatim` for all three services in [compose.maps.yaml](../compose.maps.yaml).
For an existing standalone geocoder, keep its existing service name, database volume, image and profiles.
For example, set `NOMINATIM_URL=http://nominatim:8080`, leave `OSRM_URL=` empty
and set `TILES_URL=https://tiles.example.org/{z}/{x}/{y}.png` for a remote renderer.
Do not add the Ukraine overlay to an existing geocoder simply to change its URL.
Changing profiles alone does not stop old containers.

## Start

```bash
cd /opt/tracknet
sudo docker compose config -q
sudo bash gateway/start.sh
```

The script updates api, frontend and gateway only. Start prepared providers separately.
When migrating from the old local tile overlay, recreate only the renderer with
`sudo docker compose up -d --no-deps tiles` to remove the old loopback port.
Do not run the import script again for an existing database.
A failed startup check stops the listener and attempts to restore the previous web images.
Restore the previous configuration separately if necessary. Database migrations are retained.

| Path | Access |
| --- | --- |
| /login | TrackNet browser login |
| /api/docs/, /api/openapi/scalar.json | Public reference. Scalar tests use X-API-Key only. |
| /api/openapi/v1.json | Full public contract, including browser session metadata |
| /api/monitoring/tiles/{z}/{x}/{y}.png | map.read |
| /api/routing/route | routes.read |
| /api/geocoding/search | map.read |
| /tiles/, /osrm/, /nominatim/ | 404 |

TrackNet API keys and sessions retain their existing permissions. Read-only keys cannot send POST requests.
Tracker TCP ports are independent of the HTTP gateway.
