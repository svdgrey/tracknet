# Modules

## GET /api/modules/{id}/positions/deletion

Preview history removal by module

Requires system group membership and a single assigned vehicle. Check its name and ID before using the returned token within ten minutes.

## DELETE /api/modules/{id}/positions

Erase positions by module

Requires system group membership. Permanently deletes all positions for the assigned vehicle. Send the preview token, confirmation DELETE and acknowledge=true. An assignment change invalidates the preview.

## GET /api/modules

List tracking modules

Includes linked visible vehicles, firmware and connection state. Check canManage before offering administrative actions.

## GET /api/modules/{id}/edit

Get module edit data

Requires GPS modules view and edit. Select a module attached to a visible vehicle. Returns editable fields, firmware, eligible vehicles and an edit version.

## PUT /api/modules/{id}

Save a tracking module

Collectors register devices automatically. Update an existing visible module. Supply data and version from the edit form. Vehicle assignment and data ingestion are controlled by vehicleId and acceptData.

## GET /api/modules/{id}/deletion

Preview module deletion

Requires GPS modules view and delete permissions. All assigned vehicles must be visible. Review the serial number and obtain a deletion version. The version from the edit form is not interchangeable.

## DELETE /api/modules/{id}

Delete a module

Requires GPS modules view and delete permissions. For API keys, disable GET-only mode. Pass the deletion preview version in If-Match. Deletion detaches the module and preserves vehicles and their position history. Refresh the preview if the assignment or device changed.
