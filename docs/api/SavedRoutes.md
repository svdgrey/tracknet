# Saved routes

## GET /api/saved-routes

List saved routes

Returns route IDs and names ordered by name. A route is hidden if any vehicle referenced by its data is outside your visibility.

## GET /api/saved-routes/{id}

Read a route or creation template

Use ID 0 for a new route. Data is a JSON string containing waypoints, a GPS track or a composed route. Keep the version for saving or deleting.

## PUT /api/saved-routes/{id}

Save a route

Use ID 0 to create or the existing ID to replace. Send the serialized data and version from the corresponding read. Returns the saved ID.

## DELETE /api/saved-routes/{id}

Delete a saved route

Send the version from the route card in If-Match. This removes the saved definition.
