#!/usr/bin/env python3
"""Import legacy TrackNet credentials into bundled Keycloak. Dry-run by default.

Run on the Docker host: python3 import_legacy_users.py --compose-directory /opt/tracknet
Add --apply after reviewing the plan. Requires Python 3.8+ and Docker Compose v2.
No third-party Python dependencies. No password files or PostgreSQL writes.
"""

import argparse
import json
import subprocess
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
from pathlib import Path


class ImportFailure(Exception):
    """A message safe to display without credentials or HTTP response bodies."""


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, request, response, code, message, headers, new_url):
        # Never forward credentials to another endpoint, including HTTP downgrades.
        return None


class Compose:
    def __init__(self, directory):
        self.directory = directory

    def execute(self, service, *arguments):
        try:
            result = subprocess.run(
                ["docker", "compose", "exec", "-T", service, *arguments],
                cwd=self.directory, capture_output=True, encoding="utf-8", timeout=120,
            )
        except (OSError, subprocess.TimeoutExpired):
            raise ImportFailure("Cannot execute Docker Compose; check Docker and the selected directory.") from None
        if result.returncode:
            # stderr may contain SQL/credentials; do not relay it to the console.
            raise ImportFailure("Docker command failed for service %s (exit %s)." % (service, result.returncode))
        return result.stdout

    def identity_setting(self, name):
        value = self.execute("identity", "printenv", name).rstrip("\r\n")
        if not value:
            raise ImportFailure("Required identity setting is empty: " + name)
        return value

    def legacy_users(self):
        sql = """
            SELECT coalesce(json_agg(u), '[]'::json)
            FROM (SELECT id, username, password, firstname, lastname, enabled
                  FROM public.principal ORDER BY id) u;
        """
        raw = self.execute(
            "postgres", "sh", "-c",
            'export PGPASSWORD="$POSTGRES_PASSWORD"; '
            'export PGOPTIONS="-c default_transaction_read_only=on"; '
            'exec psql -X -w -U "$POSTGRES_USER" -d "$POSTGRES_DB" '
            '-v ON_ERROR_STOP=1 -Atc "$1"', "sh", sql,
        )
        return json.loads(raw)


def identity_base(origin):
    parsed = urllib.parse.urlsplit(origin)
    if (parsed.scheme != "https" or not parsed.hostname or parsed.username or parsed.password
            or parsed.query or parsed.fragment or parsed.path not in ("", "/")):
        raise ImportFailure("TRACKNET_PUBLIC_ORIGIN must be an HTTPS origin without a path or credentials.")
    return origin.rstrip("/") + "/identity"


class Keycloak:
    def __init__(self, base, secret):
        self.base = base
        self.secret = secret
        self.token = None
        self.expires_at = 0
        self.opener = urllib.request.build_opener(NoRedirect())

    def request(self, method, path, payload=None, token_request=False):
        headers = {"Accept": "application/json"}
        data = None
        if token_request:
            data = urllib.parse.urlencode(payload).encode("utf-8")
            headers["Content-Type"] = "application/x-www-form-urlencoded"
        else:
            self.authenticate()
            headers["Authorization"] = "Bearer " + self.token
            if payload is not None:
                data = json.dumps(payload, ensure_ascii=False).encode("utf-8")
                headers["Content-Type"] = "application/json"
        request = urllib.request.Request(self.base + path, data=data, headers=headers, method=method)
        try:
            with self.opener.open(request, timeout=60) as response:
                raw = response.read()
                return json.loads(raw) if raw else None
        except urllib.error.HTTPError as error:
            status = error.code
            error.close()
            raise ImportFailure("Keycloak %s failed (HTTP %s). Check service-account permissions, conflicts and policy."
                                % (method, status)) from None
        except (urllib.error.URLError, TimeoutError, OSError):
            raise ImportFailure("Cannot reach Keycloak over verified HTTPS. Check DNS, certificate and proxy.") from None

    def authenticate(self):
        if self.token and time.monotonic() < self.expires_at:
            return
        result = self.request("POST", "/realms/tracknet/protocol/openid-connect/token", {
            "grant_type": "client_credentials", "client_id": "tracknet-management",
            "client_secret": self.secret,
        }, token_request=True)
        self.token = result["access_token"]
        self.expires_at = time.monotonic() + max(1, int(result["expires_in"]) - 30)

    def check_profile(self):
        profile = self.request("GET", "/admin/realms/tracknet/users/profile")
        links = [a for a in profile.get("attributes", []) if a.get("name") == "tracknet_user_id"]
        if len(links) != 1 or set(links[0].get("permissions", {}).get("edit", [])) != {"admin"}:
            raise ImportFailure("tracknet_user_id is missing or is not admin-only. Import the TrackNet realm configuration.")

    def users(self):
        users = []
        while True:
            query = urllib.parse.urlencode({"first": len(users), "max": 100, "briefRepresentation": "false"})
            page = self.request("GET", "/admin/realms/tracknet/users?" + query)
            if not page:
                return users
            users.extend(page)

    def create_user(self, user):
        payload = {
            "username": user["username"], "enabled": user["enabled"],
            "firstName": user.get("firstname") or "", "lastName": user.get("lastname") or "",
            "attributes": {"tracknet_user_id": [str(user["id"])]},
            "credentials": [{"type": "password", "value": user["password"], "temporary": False}],
            "requiredActions": [],
        }
        self.request("POST", "/admin/realms/tracknet/users", payload)


def make_plan(legacy_users, identities):
    """Validate the entire set before the first write. Never adopt an unlinked identity."""
    by_name = {}
    by_link = {}
    for identity in identities:
        name = identity.get("username", "").casefold()
        if name in by_name:
            raise ImportFailure("Duplicate usernames in Keycloak; resolve before import.")
        by_name[name] = identity
        links = identity.get("attributes", {}).get("tracknet_user_id", [])
        if not isinstance(links, list) or len(links) > 1:
            raise ImportFailure("Invalid legacy link in Keycloak; resolve before import.")
        if links:
            if links[0] in by_link:
                raise ImportFailure("Multiple identities share a legacy ID; resolve before import.")
            by_link[links[0]] = identity

    plan = []
    seen_ids = set()
    seen_names = set()
    for user in legacy_users:
        user_id = user.get("id")
        if type(user_id) is not int or user_id <= 0 or user_id in seen_ids:
            raise ImportFailure("Invalid or duplicate legacy user ID.")
        seen_ids.add(user_id)
        username = user.get("username")
        if not isinstance(username, str) or not username.strip() or username != username.strip():
            raise ImportFailure("Invalid username for principal.id=%s." % user_id)
        name = username.casefold()
        if name in seen_names:
            raise ImportFailure("Case-insensitive duplicate legacy username at principal.id=%s." % user_id)
        seen_names.add(name)
        if type(user.get("enabled")) is not bool:
            raise ImportFailure("Invalid enabled flag for principal.id=%s." % user_id)
        existing = by_link.get(str(user_id))
        same_name = by_name.get(name)
        if existing:
            if (existing.get("username", "").casefold() != name
                    or existing.get("serviceAccountClientId")
                    or existing.get("enabled") != user["enabled"]):
                raise ImportFailure("Existing identity differs from principal.id=%s; manual review required." % user_id)
            plan.append(("SKIP", user))
            continue
        if same_name:
            raise ImportFailure("Username already exists without the correct link for principal.id=%s."
                                " No account was overwritten." % user_id)
        password = user.get("password")
        if not isinstance(password, str) or not password or password.startswith("!oidc:"):
            raise ImportFailure("No legacy password for principal.id=%s; restore its identity or reset it manually." % user_id)
        plan.append(("CREATE", user))
    return plan


def migrate(legacy_users, keycloak, apply=False, report=print):
    keycloak.check_profile()
    plan = make_plan(legacy_users, keycloak.users())
    for action, user in plan:
        # IDs and counts only: names might contain control characters or private data.
        report("%s principal.id=%s enabled=%s" % (action, user["id"], user["enabled"]))
    pending = sum(action == "CREATE" for action, _ in plan)
    report("Plan: %s to create, %s already linked. PostgreSQL is read-only." % (pending, len(plan) - pending))
    if not apply:
        report("DRY RUN: no users changed. Run again with --apply to import.")
        return
    created = 0
    for action, user in plan:
        if action == "SKIP":
            continue
        # Detect another operator/import linking this ID after preflight.
        current = make_plan([user], keycloak.users())
        if current[0][0] == "SKIP":
            continue
        report("Creating principal.id=%s" % user["id"])
        keycloak.create_user(user)
        created += 1
        verified = make_plan([user], keycloak.users())
        if verified[0][0] != "SKIP":
            raise ImportFailure("Created identity could not be verified; stop and inspect its legacy link.")
    report("Import complete: %s created. Existing passwords and PostgreSQL were not changed." % created)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--compose-directory", type=Path, default=Path.cwd())
    parser.add_argument("--apply", action="store_true", help="Create missing users; default is dry-run")
    args = parser.parse_args()
    try:
        compose = Compose(args.compose_directory.resolve())
        origin = compose.identity_setting("TRACKNET_PUBLIC_ORIGIN")
        base = identity_base(origin)
        secret = compose.identity_setting("TRACKNET_MANAGEMENT_SECRET")
        print("Target: %s, realm tracknet" % base)
        migrate(compose.legacy_users(), Keycloak(base, secret), apply=args.apply)
        return 0
    except ImportFailure as error:
        print("ERROR: " + str(error), file=sys.stderr)
    except KeyboardInterrupt:
        print("Interrupted. Completed accounts remain; rerun the dry-run before continuing.", file=sys.stderr)
    except Exception:
        # Do not emit a traceback containing records, tokens or response bodies.
        print("ERROR: unexpected response or data format. No credentials were logged.", file=sys.stderr)
    print("Import stopped. Earlier creations, if any, remain; reruns never reset their passwords.", file=sys.stderr)
    return 1


if __name__ == "__main__":
    sys.exit(main())
