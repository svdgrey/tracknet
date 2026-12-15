# Local Ukraine map providers

Use [the shared gateway configuration](../gateway/README.md) with compose.maps.yaml.
The build requires existing renderer assets, the legacy MBTiles mount and a validated Planetiler output.
Keep maps/nominatim/geo.env private. Back it up together with a consistent PostgreSQL backup.

The original download and build scripts are maps/fetch-ukraine.sh and maps/tiles/build-ukraine.sh. The current Geofabrik Ukraine snapshot in maps/ukraine.osm.pbf has SHA-256 b9336e8c763928d9fe1260afbacd1bcb37984d6334fad613d0d659128e1ce79b. Keep this file immutable. OSRM uses a hard link to the same file and Nominatim uses a read-only mount. For a new snapshot build separate directories and a new Nominatim data directory before switching.

For the first import, enable all three profiles and run the following commands from /opt/tracknet.

```bash
sudo systemd-run --unit=tracknet-geo --collect -p StandardOutput=append:/opt/tracknet/maps/geo.log -p StandardError=inherit /bin/bash /opt/tracknet/maps/start.sh
tail -F /opt/tracknet/maps/geo.log
```

The build checks a PNG, a Kyiv route and forward and reverse geocoding over the local Docker bridge.
It leaves the web stack and application database alone. The first import can take hours.
Verify the import before using the gateway. Inspect failures before restarting a partial import.

```bash
sudo docker compose ps
sudo docker compose logs --tail 30 ua-nominatim
```

After deployment, use Scalar with an API key that grants map.read to test a tile.
The raw provider paths are closed. Never use down -v on the deployment.
