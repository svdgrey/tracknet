# IntelliTrac A1

The KVK installation receives binary reports on TCP 20044. The Aspire project uses
Collectors__ITrackA1__Enabled (default false), Collectors__ITrackA1__Port (default 5032)
and Collectors__LegacyTimeZone (Europe/Kyiv for KVK). The HTTP status and trace
endpoint on 5192 stays inside the Compose network.

The receiver implements asynchronous binary position reports and heartbeat 0x00AB
from the IntelliTrac A1 Series Protocol Document 2.1.4 Rev02, pages 9–12.
It does not implement ASCII, text, AT commands or remote control.
The decimal modem identifier is looked up in module.imei as in the former KVK
receiver. Automatic registration requires 15 digits. Other identifiers require
a unique enabled existing module. A detached device can be acknowledged without
creating a vehicle position.

GPS time is UTC. The shared GPS store converts it to the legacy time zone. Motion
maps to state 8192. Trip distance is the positive change in the absolute odometer
in metres within a connection. The first reading after reconnect establishes a
baseline. Raw IO identifiers are the byte offsets of odometer, HDOP, IO flags,
vehicle flags and both analog channels. Retries may change transmission time.
The store checks the original odometer and reuses the saved distance on a retry.

## KVK startup

Set `COLLECTORS_KEY` in the private `/opt/tracknet/.env` and keep the existing
value when upgrading. The API and both collectors share this key.
Include `compose.collectors.yaml` in `COMPOSE_FILE`. Set `TRACKNET_VERSION`
to the common GHCR release tag for the API, frontend and both collectors
(for example, `0.1.14`). For offline deployment, load verified archives
with the matching GHCR tags first.

```bash
cd /opt/tracknet
sudo docker compose up -d vitex-legacy itrack-a1
sudo docker compose ps vitex-legacy itrack-a1
```

Check the internal HTTP endpoints on the Compose network at
`http://vitex-legacy:5189/health` and `http://itrack-a1:5192/health`.
Update the API separately if the collector endpoints change.

Verify real devices in the monitoring UI and check the latest position time,
coordinates and distance for an assigned vehicle from each protocol. Container
health alone does not confirm device traffic.
