# Monitoring

## GET /api/monitoring/vehicles/{id}/fuel-history

Read fuel history

Returns sensor choices, calibrated readings and detected fuel changes over the selected dates. Omit sensor to use the default selection.

## GET /api/monitoring/vehicles/{id}/sensors

Get current sensor readings

Returns the latest sensor time, active profile and decoded values for a visible vehicle.

## GET /api/monitoring

Load the monitoring map

Returns visible vehicles with last positions and display labels, groups, membership links and geozones. Missing telemetry may be null.

## GET /api/monitoring/vehicles/{id}/history

Read GPS history

Returns trips, tracks, distances in metres and counts of invalid points and gaps. Select up to 31 inclusive calendar days.

## GET /api/monitoring/vehicles/{id}/geozone-history

Read geozone history

Returns crossing events and point quality counts for a visible vehicle. Omit zoneId to evaluate all applicable zones.

## GET /api/monitoring/config

List map tile sources

Returns the default source and configured tile providers used by the monitoring map.

## GET /api/monitoring/tiles/{z}/{x}/{y}.png

Read a raster map tile

Use the XYZ template returned by the map configuration. Zoom levels range from 0 to 19. Both coordinates must be integers from 0 through 2^z − 1. For example, request `/api/monitoring/tiles/12/2395/1370.png` for Kyiv. A successful response contains a PNG image. A missing or disabled tile returns 404. An invalid provider response returns 502 and a provider timeout returns 504.

## GET /api/monitoring/vehicles/{id}/history/address

Resolve a historical position

Supply the exact local timestamp of a stored position. Missing or ambiguous matches return a null address instead of an earlier point.

## GET /api/monitoring/vehicles/{id}/address

Resolve the current vehicle address

Reverse geocodes the latest stored coordinates of a visible vehicle. Address may be null when coordinates or a match are unavailable.

## GET /api/monitoring/vehicles/{id}/photo

Get a monitoring photo

Returns the visible vehicle image with map permissions, or 204 if no photo is available.
