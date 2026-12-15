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

For offline deployment, place `vitex-legacy-single-session.tar`,
`itrack-a1-single-session.tar` and `collectors.env` in `/opt/tracknet`.
Run `sudo bash /opt/tracknet/start-collectors.sh`. The script verifies both
archives and image IDs, starts only Vitex Legacy and A1 and checks both health
endpoints. Update the API separately to pick up collector endpoints. Keep
the image tags, archive checksums and image IDs in sync when replacing offline builds. Include compose.collectors.yaml after
compose.maps.yaml on subsequent API deployments to preserve connection reporting.

Verify real devices in the monitoring UI and check the latest position time,
coordinates and distance for an assigned vehicle from each protocol. Container
health alone does not confirm device traffic.
