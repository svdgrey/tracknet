# Geozones

## GET /api/geozones

List geozones

Returns names and IDs ordered by name. Read an individual geozone to retrieve geometry.

## GET /api/geozones/{id}

Read geozone geometry

Use ID 0 for a new zone template. Shapes is a serialized GeoJSON FeatureCollection. Keep the version for editing or deleting.

## PUT /api/geozones/{id}

Save a geozone

Submit the name, serialized FeatureCollection and version from the read endpoint. Use ID 0 to create a zone.

## DELETE /api/geozones/{id}

Delete a geozone

Pass the version from the geozone read endpoint in If-Match. Refresh the zone if its geometry or name has changed.
