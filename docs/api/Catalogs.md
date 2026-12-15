# Catalogs

## GET /api/catalog/search

Suggest search tags

Requires map or vehicles view permission. Searches visible data using a trimmed query of up to 200 characters. Blank input returns an empty array.

## GET /api/catalogs

List reference catalogs

Returns catalog IDs, localization metadata and whether the caller can administer catalog entries.

## GET /api/catalogs/{catalog}

List catalog values

Returns the values and opaque versions for a catalog. Keep each version with its item for updates or deletion.

## PUT /api/catalogs/{catalog}/{id}

Save a catalog value

System administrators can use ID 0 to add a value without a version. To rename an item include its current version. Returns the saved value and new version.

## DELETE /api/catalogs/{catalog}/{id}

Delete a catalog value

Send the item version from the catalog list in If-Match. Values still in use may not be removable.
