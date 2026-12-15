# API keys

## GET /api/management/api-keys

List integration keys

Requires a system group session with Users view permission. Lists access rights, vehicle group IDs, expiry, revocation and last use. The server records usage at most once per minute. Secrets and hashes are never returned.

## POST /api/management/api-keys

Issue an independent integration key

Requires Users edit permission and a system group session with a CSRF token. Supply a name, validDays (1–365), rights and vehicleGroupIds. An empty list grants no vehicles. Use map, vehicles, reports, modules, geozones and routes with view, edit and delete flags. Set users to an empty object. Only grants within your own permissions are accepted. ReadOnly defaults to true and blocks all non-GET requests.

Save the secret immediately. Send the full value over HTTPS in X-API-Key. GET /api/auth/me returns an integration identity with a negative ID and no user group.

## PUT /api/management/api-keys/{keyId}

Update integration permissions

Replace the name, rights, readOnly mode and vehicleGroupIds of an active key. Requires the same permissions as issuance. The secret and expiry remain unchanged. Access changes apply on the next request.

## DELETE /api/management/api-keys/{keyId}

Revoke an integration key

Requires a system group session with Users delete permission and a CSRF token. Revocation is permanent. The record stays available for review.
