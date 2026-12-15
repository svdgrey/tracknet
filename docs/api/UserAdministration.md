# User administration

## GET /api/management/users

List user accounts

Requires Users view permission. Returns profile, enabled state and group membership ordered by username. Passwords are excluded.

## GET /api/management/options

Get account and group options

Requires Users view permission. Returns permission groups, their rights and the vehicle groups available for assignment.

## GET /api/management/users/{id}/visibility

Get vehicle group visibility

Requires Users view permission. Returns distinct vehicle group IDs assigned to this user.

## PUT /api/management/users/{id}

Create or update a user

Requires Users view and edit. Use ID 0 to create. Supply a 12–128 character password on creation, or omit it to retain an existing password. Submit the complete vehicleGroupIds list. You cannot edit yourself.

## DELETE /api/management/users/{id}

Delete a user

Requires Users view and delete. Removes the account, identity and visibility assignments. You cannot delete your own account.

## PUT /api/management/groups/{id}

Save a permission group

Requires Users view and edit. Use ID 0 to create. Submit the name, vehicle label pattern and rights for map, vehicles and users.

## DELETE /api/management/groups/{id}

Delete a permission group

Requires Users view and delete. Reassign users before deleting their group. System groups are protected.
