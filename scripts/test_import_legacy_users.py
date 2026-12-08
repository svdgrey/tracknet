import copy
import json
import os
import subprocess
import tempfile
import time
import unittest
from pathlib import Path

from import_legacy_users import Compose, ImportFailure, Keycloak, identity_base, make_plan, migrate


def legacy(user_id=1, **changes):
    user = dict(id=user_id, username="driver-%s" % user_id, password="old-password",
                firstname="Іван", lastname="Водій", enabled=True)
    user.update(changes)
    return user


def identity(user):
    return dict(id="identity-%s" % user["id"], username=user["username"], enabled=user["enabled"],
                attributes={"tracknet_user_id": [str(user["id"])]})


class FakeKeycloak:
    def __init__(self, users=()):
        self.records = list(users)
        self.created = []

    def check_profile(self):
        pass

    def users(self):
        return self.records

    def create_user(self, user):
        self.created.append(copy.deepcopy(user))
        self.records.append(identity(user))


class ImportTests(unittest.TestCase):
    def test_dry_run_and_rerun_never_reset_existing_passwords(self):
        original = legacy()
        second = legacy(2, enabled=False)
        kc = FakeKeycloak([identity(original)])
        output = []
        migrate([original, second], kc, report=output.append)
        self.assertEqual([], kc.created)
        migrate([original, second], kc, apply=True, report=output.append)
        self.assertEqual([second], kc.created)
        original["password"] = "!oidc:cannot-be-used-as-password"
        migrate([original, second], kc, apply=True, report=output.append)
        self.assertEqual(1, len(kc.created))
        self.assertNotIn("old-password", "\n".join(output))
        self.assertNotIn(original["username"], "\n".join(output))

    def test_conflict_anywhere_prevents_all_writes(self):
        for bad in (legacy(2, username="DRIVER-1"), legacy(2, password="!oidc:abc"),
                    legacy(2, password=None), legacy(2, enabled=None), legacy(2, username=" x ")):
            kc = FakeKeycloak()
            with self.subTest(bad_id=bad["id"]), self.assertRaises(ImportFailure):
                migrate([legacy(), bad], kc, apply=True, report=lambda _: None)
            self.assertEqual([], kc.created)

    def test_does_not_adopt_or_relink_existing_user(self):
        for attrs in ({}, {"tracknet_user_id": ["2"]}):
            kc = FakeKeycloak([dict(id="x", username="DRIVER-1", enabled=True, attributes=attrs)])
            with self.assertRaises(ImportFailure):
                migrate([legacy()], kc, apply=True, report=lambda _: None)
            self.assertEqual([], kc.created)

    def test_duplicate_links_and_changed_state_are_rejected(self):
        with self.assertRaises(ImportFailure):
            make_plan([legacy()], [identity(legacy()), identity(legacy(username="other"))])
        with self.assertRaises(ImportFailure):
            make_plan([legacy()], [identity(legacy(enabled=False))])

    def test_https_origin_is_required(self):
        self.assertEqual("https://nav.in.ua/identity", identity_base("https://nav.in.ua/"))
        for value in ("http://nav.in.ua", "https://u:p@nav.in.ua", "https://nav.in.ua/path",
                      "https://nav.in.ua/?q=x", "https://nav.in.ua/#x"):
            with self.assertRaises(ImportFailure):
                identity_base(value)

    def test_token_refresh_and_redacted_http_failure(self):
        from unittest.mock import patch
        from urllib.error import HTTPError
        kc = Keycloak("https://example.invalid/identity", "private-client-secret")
        with patch.object(kc, "request", return_value={"access_token": "token", "expires_in": 60}) as request:
            kc.authenticate()
            kc.authenticate()
            self.assertEqual(1, request.call_count)
            kc.expires_at = 0
            kc.authenticate()
            self.assertEqual(2, request.call_count)
        with patch.object(kc.opener, "open", side_effect=HTTPError("secret-url", 400, "secret-body", {}, None)):
            with self.assertRaises(ImportFailure) as caught:
                kc.request("POST", "/admin/realms/tracknet/users", {"password": "secret"})
            self.assertNotIn("secret", str(caught.exception))


@unittest.skipUnless(os.environ.get("TRACKNET_IMPORT_INTEGRATION") == "1", "Opt-in isolated Docker integration")
class IntegrationTests(unittest.TestCase):
    def test_real_postgres_and_keycloak_import_and_password_preservation(self):
        root = Path(__file__).resolve().parents[1]
        temporary_root = root / ".local" / "user-import-tests"
        temporary_root.mkdir(parents=True, exist_ok=True)
        with tempfile.TemporaryDirectory(prefix="import-", dir=temporary_root) as directory:
            path = Path(directory)
            realm = json.loads((root / "identity/realm/tracknet-realm.json").read_text(encoding="utf-8"))
            realm.pop("loginTheme")
            realm["sslRequired"] = "none"
            realm["clients"].append(dict(clientId="test-login", publicClient=True,
                                         directAccessGrantsEnabled=True, enabled=True, protocol="openid-connect"))
            (path / "realm.json").write_text(json.dumps(realm), encoding="utf-8")
            model = {"name": path.name, "services": {
                "postgres": {"image": "postgres:17", "environment": {
                    "POSTGRES_USER": "postgres", "POSTGRES_PASSWORD": "isolated-test-only", "POSTGRES_DB": "tracknet"}},
                "identity": {"image": "quay.io/keycloak/keycloak:26.8.2",
                    "command": ["start-dev", "--import-realm", "--http-relative-path=/identity"],
                    "ports": ["127.0.0.1::8080"], "environment": {
                        "KC_BOOTSTRAP_ADMIN_USERNAME": "admin", "KC_BOOTSTRAP_ADMIN_PASSWORD": "isolated-test-only",
                        "TRACKNET_PUBLIC_ORIGIN": "https://example.invalid", "TRACKNET_CLIENT_SECRET": "test-web",
                        "TRACKNET_MANAGEMENT_SECRET": "test-management"},
                    "volumes": ["./realm.json:/opt/keycloak/data/import/tracknet.json:ro"]}}}
            (path / "compose.yaml").write_text(json.dumps(model), encoding="utf-8")

            def docker(*args):
                result = subprocess.run(["docker", "compose", *args], cwd=path,
                                        capture_output=True, text=True, encoding="utf-8", timeout=180)
                if result.returncode:
                    raise AssertionError("Isolated Docker command failed: " + result.stderr)
                return result.stdout.strip()

            try:
                docker("up", "-d")
                port = docker("port", "identity", "8080").rsplit(":", 1)[1]
                kc = Keycloak("http://127.0.0.1:%s/identity" % port, "test-management")
                deadline = time.monotonic() + 180
                while True:
                    try:
                        kc.check_profile()
                        break
                    except ImportFailure:
                        if time.monotonic() >= deadline:
                            raise
                        time.sleep(2)
                compose = Compose(path)
                compose.execute("postgres", "psql", "-U", "postgres", "-d", "tracknet", "-c", """
                    CREATE TABLE principal(id integer, username text, password text,
                        firstname text, lastname text, enabled boolean);
                    INSERT INTO principal VALUES
                        (1, 'old-driver', 'old-test-password', 'Іван', 'Водій', true),
                        (2, 'disabled-driver', 'disabled-test-password', '', '', false);
                """)
                users = compose.legacy_users()
                output = []
                migrate(users, kc, report=output.append)
                self.assertEqual([], [u for u in kc.users() if u.get("attributes", {}).get("tracknet_user_id")])
                migrate(users, kc, apply=True, report=output.append)
                records = kc.users()
                driver = next(u for u in records if u["username"] == "old-driver")
                disabled = next(u for u in records if u["username"] == "disabled-driver")
                self.assertFalse(disabled["enabled"])
                self.assertEqual("Іван", driver["firstName"])

                def login(password):
                    return kc.request("POST", "/realms/tracknet/protocol/openid-connect/token", {
                        "grant_type": "password", "client_id": "test-login", "username": "old-driver",
                        "password": password}, token_request=True)

                self.assertIn("access_token", login("old-test-password"))
                kc.request("PUT", "/admin/realms/tracknet/users/%s/reset-password" % driver["id"],
                           {"type": "password", "value": "changed-test-password", "temporary": False})
                migrate(users, kc, apply=True, report=output.append)
                self.assertIn("access_token", login("changed-test-password"))
                with self.assertRaises(ImportFailure):
                    login("old-test-password")
                self.assertEqual(users, compose.legacy_users())
                for password in ("old-test-password", "changed-test-password", "disabled-test-password"):
                    self.assertNotIn(password, "\n".join(output))
            finally:
                docker("down", "--volumes", "--remove-orphans")


if __name__ == "__main__":
    unittest.main()
