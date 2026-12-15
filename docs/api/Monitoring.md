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

## GET /api/monitoring/vehicles/{id}/history/address

Resolve a historical position

Supply the exact local timestamp of a stored position. Missing or ambiguous matches return a null address instead of an earlier point.

## GET /api/monitoring/vehicles/{id}/address

Resolve the current vehicle address

Reverse geocodes the latest stored coordinates of a visible vehicle. Address may be null when coordinates or a match are unavailable.

## GET /api/monitoring/vehicles/{id}/photo

Get a monitoring photo

Returns the visible vehicle image with map permissions, or 204 if no photo is available.
