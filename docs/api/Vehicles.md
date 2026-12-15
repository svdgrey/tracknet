# Vehicles

## GET /api/vehicles/{id}/positions/deletion

Preview vehicle history removal

Check the target vehicle name and ID. The confirmation token is bound to your account and expires in ten minutes.

## DELETE /api/vehicles/{id}/positions

Erase vehicle positions

Permanently removes all positions for this vehicle. Send the preview token, confirmation DELETE and acknowledge=true. Returns the number of deleted rows.

## GET /api/vehicles/{id}/edit

Get vehicle edit data

Use ID 0 for a creation template. Returns editable data, visible groups, modules, catalog choices and an opaque version.

## GET /api/vehicle-groups/{id}/edit

Get vehicle group edit data

Use ID 0 for a new group. Keep the version with the group name for saving.

## PUT /api/vehicles/{id}

Save a vehicle

Send the complete data and version from the edit endpoint. Use ID 0 to create. Omit photo to preserve it, set remove=true to clear it or supply a PNG data URL.

## PUT /api/vehicle-groups/{id}

Save a vehicle group

Use ID 0 to create or a group ID to rename. Include the version returned by the matching edit endpoint.

Example request body

```json
{
  "name": "Service vehicles",
  "version": "<version from GET /api/vehicle-groups/0/edit>"
}
```

## GET /api/vehicles/{id}/fuel-calibration

Read fuel calibration

Returns the assigned module, calibration curves and version. Each point relates a raw sensor reading to litres.

## PUT /api/vehicles/{id}/fuel-calibration

Save fuel calibration

Submit the curves with the version from the latest read. Use the returned card for subsequent edits.

Use up to 16 curves with distinct sensor IDs (1–65535), names of up to 100 characters and 2–200 points per curve.

## GET /api/vehicles/{id}/photo

Download a vehicle photo

Returns the stored image bytes or 204 when the vehicle has no photo.

## GET /api/vehicles/{id}/deletion

Preview vehicle deletion

Review the vehicle name and use this deletion version in If-Match. An edit version cannot be used for deletion.

## GET /api/vehicle-groups/{id}/deletion

Preview vehicle group deletion

Returns the group name and a deletion version tied to the current group state.

## DELETE /api/vehicles/{id}

Delete a vehicle

Pass the version obtained from the vehicle deletion preview in If-Match. Review linked records before confirming.

## DELETE /api/vehicle-groups/{id}

Delete a vehicle group

Pass the group deletion preview version in If-Match. Repeat the preview if membership changes.

## GET /api/vehicles

List visible vehicles

Optionally filter by a visible vehicle group. A hidden or unknown group returns 404.

## GET /api/vehicles/{id}

Get a vehicle

Returns the visible fleet record for one vehicle. Use the edit endpoint for writable fields and a concurrency token.

## GET /api/vehicle-groups

List visible vehicle groups

Use the returned IDs to filter vehicles or retrieve group membership.

## GET /api/vehicle-groups/{id}/vehicles

List vehicles in a group

Returns the visible members of the specified group. A hidden or nonexistent group returns 404.
