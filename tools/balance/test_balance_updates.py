#!/usr/bin/env python3
"""Balance posts routes (/api/balance-updates/*) and the apply announcement, against a fake API.

The real server runs as a subprocess; its command is a wrapper that records argv and runs real curl.
"""
import json
import os
import shutil
import socket
import sqlite3
import subprocess
import sys
import tempfile
import threading
import time
import unittest
import urllib.error
import urllib.request
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
from auth import AuthStore, hash_password  # noqa: E402

USER, PASSWORD = "balance", "correct horse battery staple"
POST_ID = "0123456789abcdef0123456789abcdef"
ROOT_PATH = "/admin/balance-updates"
PANEL = "/api/balance-updates"


class Fake:
    """Mutable state of the fake API; reset before every test."""

    def reset(self):
        self.calls = []
        self.replies = {}      # (method, path) -> (status, body bytes or JSON value)
        self.delay = 0
        self.boot = 1
        self.diff = "ready"
        self.store_error = None
        self.draft = None      # the auto-draft, or None
        self.after_restart = lambda: None


FAKE = Fake()
FAKE.reset()


class FakeApi(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def answer(self):
        length = int(self.headers.get("Content-Length") or 0)
        body = json.loads(self.rfile.read(length)) if length else None
        if self.path == "/_restart":
            FAKE.boot += 1
            FAKE.after_restart()
            return self.reply(200, {})
        path = self.path[len(ROOT_PATH):]
        FAKE.calls.append((self.command, path, body))
        time.sleep(FAKE.delay)
        if (self.command, path) in FAKE.replies:
            return self.reply(*FAKE.replies[(self.command, path)])
        if path == "/status":
            return self.reply(200, {
                "bootId": "boot-%d" % FAKE.boot, "diffState": FAKE.diff, "storeError": FAKE.store_error,
                "autoDraftId": FAKE.draft and FAKE.draft["id"], "hasNewChanges": bool(FAKE.draft), "notes": [],
            })
        if FAKE.draft and path == "/posts/" + FAKE.draft["id"]:
            return self.reply(200, FAKE.draft)
        return self.reply(200, {"echo": path})

    def reply(self, status, payload):
        data = payload if isinstance(payload, bytes) else json.dumps(payload).encode()
        try:
            self.send_response(status)
            self.send_header("Content-Length", str(len(data)))
            self.end_headers()
            self.wfile.write(data)
        except OSError:
            pass               # the client gave up (timeout tests)

    do_GET = do_POST = do_PUT = answer


def free_port():
    with socket.socket() as probe:
        probe.bind(("127.0.0.1", 0))
        return probe.getsockname()[1]


def draft(revision=1, changes=("a",), pending=None, post_id=POST_ID):
    return {"id": post_id, "revision": revision, "changes": list(changes),
            "pendingAuto": pending and {"changes": list(pending)}}


class BalanceUpdatesTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.tmp = Path(tempfile.mkdtemp(prefix="kf-balance-updates-"))
        cls.api = ThreadingHTTPServer(("127.0.0.1", 0), FakeApi)
        cls.api.daemon_threads = True
        threading.Thread(target=cls.api.serve_forever, daemon=True).start()
        api = "http://127.0.0.1:%d" % cls.api.server_address[1]

        cls.argv_log = cls.tmp / "argv.log"
        cls.slow_apply = cls.tmp / "slow-apply"
        cls.fail_apply = cls.tmp / "fail-apply"
        wrapper = cls.tmp / "fake-curl.py"
        wrapper.write_text(
            "import json, os, sys\n"
            "with open(%r, 'a') as log: log.write(json.dumps(sys.argv[1:]) + '\\n')\n"
            "os.execvp('curl', ['curl', '--noproxy', '*'] + sys.argv[1:])\n" % str(cls.argv_log))
        docker = cls.tmp / "bin" / "docker"     # `docker inspect` fails: start time unknown
        docker.parent.mkdir()
        docker.write_text("#!/bin/sh\nexit 1\n")
        docker.chmod(0o755)

        auth_db, secret = cls.tmp / "auth" / "auth.sqlite3", cls.tmp / "jwt-secret"
        auth_db.parent.mkdir(mode=0o700)
        secret.write_bytes(os.urandom(32))
        secret.chmod(0o600)
        AuthStore(auth_db, jwt_secret=secret.read_bytes())
        with sqlite3.connect(auth_db) as connection:
            connection.execute("INSERT INTO users(username,password_hash,created_at) VALUES(?,?,?)",
                               (USER, hash_password(PASSWORD), int(time.time())))

        cls.port = free_port()
        env = dict(os.environ)
        env.update({
            "KF_BALANCE_OVERRIDE_DIR": str(cls.tmp / "overrides"),
            "KF_BALANCE_BACKUP_DIR": str(cls.tmp / "backups"),
            "KF_BALANCE_AUTH_DB": str(auth_db),
            "KF_BALANCE_JWT_SECRET_FILE": str(secret),
            "KF_BALANCE_BASE_PATH": "/balance",
            "KF_BALANCE_UPDATES_CMD": "%s %s" % (sys.executable, wrapper),
            "KF_BALANCE_UPDATES_INTERNAL_URL": api + ROOT_PATH,
            "KF_BALANCE_UPDATES_TIMEOUT": "1.5",
            "KF_BALANCE_UPDATES_ANNOUNCE_TIMEOUT": "2",
            "KF_BALANCE_APPLY_CMD": "test ! -e %s || exit 3; while test -e %s; do sleep 0.1; done; "
                                    "curl -fsS --noproxy '*' -X POST %s/_restart >/dev/null"
                                    % (cls.fail_apply, cls.slow_apply, api),
            "KF_BALANCE_HEALTH_CMD": "true",
            "PATH": str(docker.parent) + os.pathsep + env.get("PATH", ""),
        })
        cls.server = subprocess.Popen(
            [sys.executable, str(HERE / "server.py"), "--host", "127.0.0.1", "--port", str(cls.port)],
            env=env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        for _ in range(100):
            try:
                socket.create_connection(("127.0.0.1", cls.port), 0.2).close()
                break
            except OSError:
                time.sleep(0.1)
        cls.cookie = None
        status, _, headers = cls.send(cls, "POST", "/api/login",
                                      {"username": USER, "password": PASSWORD})
        assert status == 200, status
        cls.cookie = headers["Set-Cookie"].split(";", 1)[0]

    @classmethod
    def tearDownClass(cls):
        cls.server.terminate()
        cls.server.wait(10)
        cls.api.shutdown()
        cls.api.server_close()
        shutil.rmtree(cls.tmp, ignore_errors=True)

    def setUp(self):
        FAKE.reset()
        for path in (self.argv_log, self.slow_apply, self.fail_apply):
            path.unlink(missing_ok=True)

    def send(self, method, path, body=None, *, auth=True, headers=None):
        data = body if isinstance(body, bytes) else None if body is None else json.dumps(body).encode()
        request = urllib.request.Request("http://127.0.0.1:%d/balance%s" % (self.port, path),
                                         data=data, method=method)
        sent = {}
        if method != "GET":
            sent = {"Content-Type": "application/json", "Origin": "http://127.0.0.1:%d" % self.port}
        if auth and self.cookie:
            sent["Cookie"] = self.cookie
        sent.update(headers or {})
        for key, value in sent.items():
            if value is not None:
                request.add_header(key, value)
        try:
            with urllib.request.urlopen(request, timeout=30) as response:
                return response.status, json.loads(response.read()), response.headers
        except urllib.error.HTTPError as failure:
            with failure:
                return failure.code, json.loads(failure.read()), failure.headers

    def panel(self, method, path, body=None, **kwargs):
        status, payload, _ = self.send(method, PANEL + path, body, **kwargs)
        return status, payload

    def test_publish_answers_with_the_public_page_address(self):
        status, payload = self.panel("POST", "/posts/%s/publish" % POST_ID, {"revision": 1})
        self.assertEqual((status, payload["publicUrl"]), (200, "https://kick-flight-fenix.us.ci/updates/balance"))
        status, payload = self.panel("POST", "/posts/%s/unpublish" % POST_ID, {"revision": 1})
        self.assertNotIn("publicUrl", payload)

    def apply(self):
        status, payload, _ = self.send("POST", "/api/apply", {})
        return status, payload

    # -- routes ------------------------------------------------------------ #

    def every_route(self):
        post, lang = "/posts/" + POST_ID, "/posts/%s/translations/ja" % POST_ID
        routes = [("GET", path, None) for path in ("/status", "/entities", "/posts", post)]
        routes += [("POST", "/posts", ("title", "body", "sourceLang")),
                   ("PUT", post, ("revision", "title", "body", "sourceLang"))]
        routes += [("POST", post + "/" + name, ("revision",))
                   for name in ("publish", "unpublish", "dismiss", "delete", "merge-auto")]
        # a preview not tied to a post says what language its text is written in
        routes += [("POST", "/preview", ("lang", "title", "body", "sourceLang")),
                   ("POST", post + "/preview", ("lang", "title", "body"))]
        routes += [("PUT", lang, ("revision", "title", "body")), ("POST", lang + "/accept", ("revision",)),
                   ("POST", lang + "/retry", ())]
        return routes

    def test_every_route_maps_and_filters_fields(self):
        full = {"revision": 3, "title": "T", "body": "B", "sourceLang": "es", "lang": "pt",
                "actor": "mallory", "url": "http://evil", "extra": 1}
        for method, path, fields in self.every_route():
            with self.subTest(method=method, path=path):
                FAKE.reset()
                status, _ = self.panel(method, path, None if method == "GET" else full)
                self.assertEqual(status, 200)
                expected = None
                if fields is not None:
                    expected = {name: full[name] for name in fields}
                    if not path.endswith("preview"):
                        expected["actor"] = USER      # the browser's value is ignored
                self.assertEqual(FAKE.calls, [(method, path, expected)])

    def test_post_text_never_reaches_the_command_line(self):
        secret = "SECRET-TEXT $(touch /nonexistent) ' \" ; @/etc/passwd \u3042"
        status, _ = self.panel("POST", "/posts", {"title": secret, "body": secret})
        self.assertEqual(status, 200)
        self.assertEqual(FAKE.calls[0][2]["body"], secret)
        argv = json.loads(self.argv_log.read_text().splitlines()[0])
        self.assertNotIn("SECRET-TEXT", " ".join(argv))
        self.assertIn("@-", argv)

    def test_every_route_requires_login_and_origin(self):
        for method, path, _ in self.every_route():
            body = None if method == "GET" else {}
            with self.subTest(method=method, path=path):
                self.assertEqual(self.panel(method, path, body, auth=False)[0], 401)
                self.assertEqual(self.panel(method, path, body, headers={"Host": "evil.example"})[0], 403)
                self.assertEqual(self.panel(method, path, body,
                                            headers={"Origin": "https://evil.example"})[0], 403)
                if method != "GET":
                    self.assertEqual(self.panel(method, path, body, headers={"Origin": None})[0], 403)
                    self.assertEqual(self.panel(method, path, body,
                                                headers={"Content-Type": "text/plain"})[0], 415)
        self.assertEqual(FAKE.calls, [])

    def test_bad_ids_langs_paths_and_bodies_are_rejected(self):
        not_found = ["/posts/abc", "/posts/" + POST_ID.upper(), "/posts/..", "/posts/%2e%2e",
                     "/posts/" + POST_ID + "%2F..", "/posts/../status", "/status/", "/unknown",
                     "/posts/%s/publish/x" % POST_ID]
        for path in not_found:
            with self.subTest(path=path):
                self.assertEqual(self.panel("GET", path), (404, {"errors": [{"code": "not_found"}]}))
        self.assertEqual(self.panel("POST", "/status", {})[0], 404)
        self.assertEqual(self.panel("POST", "/posts/abc/publish", {"revision": 1})[0], 404)
        unsupported = (422, {"errors": [{"code": "unsupported_language"}]})
        for lang in ("fr", "..", "%65n"):
            with self.subTest(lang=lang):
                self.assertEqual(self.panel("PUT", "/posts/%s/translations/%s" % (POST_ID, lang), {}),
                                 unsupported)
        self.assertEqual(self.panel("POST", "/preview", {"lang": "fr"}), unsupported)
        self.assertEqual(self.panel("POST", "/posts", {"sourceLang": ["en"]}), unsupported)
        for body in (b"[1]", b"not json"):
            self.assertEqual(self.panel("POST", "/posts", body), (422, {"errors": [{"code": "invalid_json"}]}))
        big = json.dumps({"body": "x" * (128 * 1024)}).encode()
        for method, path in (("POST", "/posts"), ("PUT", "/posts/" + POST_ID)):
            self.assertEqual(self.panel(method, path, big),
                             (413, {"errors": [{"code": "request_too_large"}]}))
        self.assertEqual(FAKE.calls, [])

    def test_put_elsewhere_is_still_refused(self):
        self.assertEqual(self.send("PUT", "/api/apply", {})[0], 405)

    def test_api_status_and_json_pass_through(self):
        cases = ((409, {"currentRevision": 4, "savedBy": "ana"}),
                 (422, {"errors": [{"code": "unknown_name"}], "unknownNames": [{"name": "x"}]}),
                 (413, {"errors": [{"code": "request_too_large"}]}),
                 (404, {"errors": [{"code": "not_found"}]}),
                 (503, {"errors": [{"code": "store_unwritable"}]}))
        for status, body in cases:
            FAKE.replies[("POST", "/posts")] = (status, body)
            self.assertEqual(self.panel("POST", "/posts", {}), (status, body))
        FAKE.replies[("GET", "/posts")] = (404, b"")
        self.assertEqual(self.panel("GET", "/posts"), (404, {"errors": [{"code": "not_found"}]}))
        FAKE.replies[("GET", "/posts")] = (200, b"<html>")
        self.assertEqual(self.panel("GET", "/posts"), (503, {"errors": [{"code": "api_bad_response"}]}))

    def test_timeout_is_503(self):
        FAKE.delay = 2.5
        self.assertEqual(self.panel("GET", "/posts"), (503, {"errors": [{"code": "api_timeout"}]}))

    # -- apply announcement ------------------------------------------------ #

    def announce(self, before, after):
        FAKE.draft = before
        FAKE.after_restart = lambda: setattr(FAKE, "draft", after)
        status, payload = self.apply()
        self.assertEqual(status, 200, payload)
        self.assertTrue(payload["ok"])
        self.assertLessEqual({"command", "output", "health", "elapsedSeconds", "pending"}, set(payload))
        return payload["announcement"]

    def test_announcement_states(self):
        other = "f" * 32
        ready = {"state": "draft_ready", "postId": POST_ID, "code": None}
        unchanged = {"state": "draft_unchanged", "postId": POST_ID, "code": None}
        self.assertEqual(self.announce(None, None), {"state": "no_changes", "postId": None, "code": None})
        self.assertEqual(self.announce(None, draft()), ready)
        self.assertEqual(self.announce(draft(), draft()), unchanged)
        self.assertEqual(self.announce(draft(), draft(revision=2)), unchanged)
        self.assertEqual(self.announce(draft(), draft(changes=("a", "b"))), ready)
        self.assertEqual(self.announce(draft(), draft(pending=("a", "b"))), ready)
        self.assertEqual(self.announce(draft(pending=("b",)), draft(pending=("b",))), unchanged)
        self.assertEqual(self.announce(draft(post_id=other), draft()), ready)

    def test_announcement_unavailable_never_fails_the_apply(self):
        def unavailable(code, post_id=None):
            return {"state": "unavailable", "postId": post_id, "code": code}

        def run(setup):
            FAKE.reset()
            setup()
            status, payload = self.apply()
            self.assertEqual((status, payload["ok"]), (200, True), payload)
            return payload["announcement"]

        def diff(state):
            return lambda: setattr(FAKE, "after_restart", lambda: setattr(FAKE, "diff", state))

        self.assertEqual(run(diff("failed")), unavailable("diff_failed"))
        self.assertEqual(run(diff("pending")), unavailable("diff_pending"))
        self.assertEqual(run(lambda: setattr(FAKE, "after_restart", lambda: setattr(FAKE, "boot", 1))),
                         unavailable("no_new_boot"))
        self.assertEqual(run(lambda: FAKE.replies.update({("GET", "/status"): (404, b"")})),
                         unavailable("not_found"))
        self.assertEqual(run(lambda: FAKE.replies.update({("GET", "/status"): (200, [1])})),
                         unavailable("api_bad_response"))
        self.assertEqual(run(lambda: FAKE.replies.update({("GET", "/status"): (500, b"")})),
                         unavailable("api_error"))

        def broken_draft():
            FAKE.draft = draft()
            FAKE.replies[("GET", "/posts/" + POST_ID)] = (500, b"")
        self.assertEqual(run(broken_draft), unavailable("draft_unreadable", POST_ID))

    def test_failed_apply_has_no_announcement(self):
        self.fail_apply.touch()
        status, payload = self.apply()
        self.assertEqual((status, payload["ok"]), (502, False))
        self.assertNotIn("announcement", payload)
        self.fail_apply.unlink()
        self.assertEqual(self.apply()[0], 200)       # the lock was released

    def test_concurrent_apply_is_refused(self):
        self.slow_apply.touch()
        first = []
        worker = threading.Thread(target=lambda: first.append(self.apply()))
        worker.start()
        try:
            time.sleep(1.0)
            self.assertEqual(self.apply(),
                             (409, {"ok": False, "code": "apply_in_progress", "by": USER}))
        finally:
            self.slow_apply.unlink()
            worker.join(20)
        self.assertEqual(first[0][0], 200)
        self.assertEqual(self.apply()[0], 200)


if __name__ == "__main__":
    unittest.main()
