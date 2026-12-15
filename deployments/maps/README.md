# Ukraine maps on srv4track03

This overlay extends the existing KVK deployment in /opt/tracknet. It needs compose.db.yaml, compose.preview.yaml and compose.maps.yaml, the existing maps/tiles renderer assets and a validated Planetiler output. It is specific to this server.

The original download and build scripts are maps/fetch-ukraine.sh and maps/tiles/build-ukraine.sh. The current Geofabrik Ukraine snapshot in maps/ukraine.osm.pbf has SHA-256 b9336e8c763928d9fe1260afbacd1bcb37984d6334fad613d0d659128e1ce79b. Keep this file immutable. OSRM uses a hard link to the same file and Nominatim uses a read-only mount. For a new snapshot build separate directories and a new Nominatim data directory before switching.

Place deployments/compose.maps.yaml in /opt/tracknet. Copy the contents of this directory into /opt/tracknet/maps, preserving existing data. Run from the SSH terminal during a short maintenance window for the API and frontend.

```bash
sudo systemd-run --unit=kvk-geo --collect -p StandardOutput=append:/opt/tracknet/maps/geo.log -p StandardError=inherit /bin/bash /opt/tracknet/maps/start.sh
tail -F /opt/tracknet/maps/geo.log
```

The script checks a raster tile before switching the frontend, then checks the frontend proxy, builds the car MLD graph and verifies a Kyiv route. Finally it starts the address import into a separate PostgreSQL 16 bind mount at /opt/tracknet/maps/nominatim/postgres and checks forward and reverse lookups. The first import can take hours. The API may report routing and geocoding unavailable until the corresponding checks pass. The application database is excluded from all up commands.

Use all three Compose files for subsequent application updates.

```bash
cd /opt/tracknet
dc=(sudo docker compose -f compose.db.yaml -f compose.preview.yaml -f compose.maps.yaml)
"${dc[@]}" ps
"${dc[@]}" logs --tail 30 ua-nominatim
curl -fsS -o /dev/null -w '%{content_type} %{size_download}\n' http://127.0.0.1:18420/tiles/12/2395/1381.png
```

Expect image/png. The routing and geocoding endpoints are internal to the Compose network. Keep maps/nominatim/geo.env private and backed up alongside a consistent PostgreSQL backup. Never use down -v. Inspect failures before restarting, especially if a partial import exists. To revert the frontend and API to the original preview configuration without deleting any data, use the following after the build job has stopped.

```bash
cd /opt/tracknet
sudo docker compose -f compose.db.yaml -f compose.preview.yaml up -d --no-deps api frontend
```
