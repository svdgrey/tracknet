# TrackNet gateway

Use the same `compose.gateway.yaml` and `gateway/` directory on each Linux host.
Merge [the example](../.env.example) into the private `/opt/tracknet/.env`.
Keep the existing Compose project name, database settings, passwords and collector versions.
Set `TRACKNET_WEB_VERSION` to a published version including the protected tile endpoint and Scalar schema.
Configure `COMPOSE_FILE` with the installation's existing base files followed by `compose.gateway.yaml`.
For a generated stack this can be `docker-compose.yaml:compose.gateway.yaml`.
The base must provide api, frontend and the aspire network. Remove old public proxy routes and provider port mappings.

## Listener

Set `PUBLIC_HOST` to a lowercase DNS name without scheme or port. Requests with other Host values return 421.

| HTTPS_ENABLED | TLS_TERMINATION | GATEWAY_BIND and GATEWAY_PORT | Configuration |
| --- | --- | --- | --- |
| true | gateway | LAN address, 443 | Mount fullchain.pem and privkey.pem from ./certs. The host must trust the issuer for startup checks. |
| true | proxy | 127.0.0.1, 18420 | Existing HTTPS reverse proxy forwards all paths to the HTTP listener and preserves Host. |
| false | gateway | VPN address, 80 | Temporary HTTP demo only. Use a distinct SESSION_COOKIE_NAME. |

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
