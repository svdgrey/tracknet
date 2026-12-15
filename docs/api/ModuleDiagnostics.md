# Module diagnostics

## GET /api/modules/{id}/trace

Check trace access

Verifies live diagnostics access and returns the device identity before opening a stream.

## GET /api/modules/{id}/trace/events

Stream diagnostic packets

Open a Server-Sent Events connection. Listen for ready, packet and heartbeat events. Close on denied and recheck access before reconnecting.
