#!/usr/bin/env python3
"""Tests for the KotH settings endpoints of tools/balance/server.py (temp directories only)."""

from __future__ import annotations

import hashlib
import json
import os
import socket
import sqlite3
import subprocess
import sys
import time
import urllib.error
import urllib.request
from pathlib import Path

import pytest

REPO = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(REPO / "tools" / "balance"))
from auth import AuthStore, hash_password  # noqa: E402

PASSWORD = "valid-test-password-12345"
# Deliberately compact and reordered hidden values: the server must keep them.
SEED = b'{"capture_ms": 91000, "radius_cm": 600, "speed_permille": 700, "lead_percent": 2, "overtime_max_ms": 61000}\n'
URL = "/api/koth/settings"


class Panel:
    def __init__(self, tmp: Path):
        self.base = tmp / "config"
        self.overrides = tmp / "overrides"
        self.backups = tmp / "backups"
        self.base.mkdir()
        self.overrides.mkdir()
        self.seed = self.base / "koth_settings.json"
        self.seed.write_bytes(SEED)
        self.file = self.overrides / "koth_settings.json"
        # Unrelated override files which no KotH request may touch.
        self.others = {name: ('[{"id": 1, "key": "%s"}]\r\n' % name).encode()
                       for name in ("masters_translation.json", "bot_ai_profiles.json")}
        for name, data in self.others.items():
            (self.overrides / name).write_bytes(data)
        auth_dir = tmp / "auth"
        auth_dir.mkdir(mode=0o700)
        secret = auth_dir / "jwt-secret"
        secret.write_bytes(os.urandom(32))
        secret.chmod(0o600)
        database = auth_dir / "auth.sqlite3"
        AuthStore(database, jwt_secret=secret.read_bytes())
        with sqlite3.connect(database) as connection:
            connection.execute("INSERT INTO users(username,password_hash,created_at) VALUES(?,?,?)",
                               ("koth", hash_password(PASSWORD), int(time.time())))
        with socket.socket() as probe:
            probe.bind(("127.0.0.1", 0))
            port = probe.getsockname()[1]
        self.origin = "http://127.0.0.1:%d" % port
        env = dict(os.environ, KF_BALANCE_BASE_DIR=str(self.base), KF_BALANCE_OVERRIDE_DIR=str(self.overrides),
                   KF_BALANCE_BACKUP_DIR=str(self.backups), KF_BALANCE_AUTH_DB=str(database),
                   KF_BALANCE_JWT_SECRET_FILE=str(secret), KF_BALANCE_BASE_PATH="",
                   PYTHONDONTWRITEBYTECODE="1")
        # A fake docker so the panel can read an API container start time.
        fake_bin = tmp / "bin"
        fake_bin.mkdir()
        self.started = tmp / "started-at"
        self.started_at("2000-01-01T00:00:00Z")
        (fake_bin / "docker").write_text('#!/bin/sh\ncat "%s"\n' % self.started)
        (fake_bin / "docker").chmod(0o755)
        env["PATH"] = str(fake_bin) + os.pathsep + env["PATH"]
        self.proc = subprocess.Popen(
            [sys.executable, str(REPO / "tools/balance/server.py"), "--host", "127.0.0.1", "--port", str(port)],
            env=env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        self.cookie = None
        deadline = time.time() + 10
        while True:
            try:
                urllib.request.urlopen(self.origin + "/login", timeout=1).close()
                break
            except OSError:
                if time.time() > deadline:
                    self.proc.kill()
                    raise
                time.sleep(0.05)
        status, _, headers = self.call("/api/login", json.dumps({"username": "koth", "password": PASSWORD}))
        assert status == 200
        self.cookie = headers["Set-Cookie"].split(";", 1)[0]

    def started_at(self, value):
        self.started.write_text(value + "\n")

    def pending(self):
        status, state = self.call("/api/apply")[:2]
        assert status == 200
        return state["pending"], state["overrides"]

    def call(self, path, body=None, origin=None, cookie=True):
        headers = {}
        if cookie and self.cookie:
            headers["Cookie"] = self.cookie
        if body is not None:
            headers.update({"Content-Type": "application/json", "Origin": origin or self.origin})
        request = urllib.request.Request(self.origin + path, data=None if body is None else body.encode(),
                                         headers=headers)
        try:
            with urllib.request.urlopen(request, timeout=5) as response:
                return response.status, json.loads(response.read()), response.headers
        except urllib.error.HTTPError as error:
            return error.code, json.loads(error.read()), error.headers

    def save(self, radius="6.00", speed="70.0", extra=""):
        return self.call(URL, '{"radius_m": %s, "speed_percent": %s%s}' % (radius, speed, extra))[:2]

    def check_others(self):
        assert self.seed.read_bytes() == SEED
        for name, data in self.others.items():
            assert (self.overrides / name).read_bytes() == data

    def backup_contents(self):
        return sorted(path.read_bytes() for path in self.backups.glob("koth_settings-*.json"))


@pytest.fixture
def panel(tmp_path):
    fixture = Panel(tmp_path)
    yield fixture
    fixture.proc.terminate()
    fixture.proc.wait(timeout=5)


def test_save_and_reload(panel):
    status, body = panel.call(URL)[:2]
    assert (status, body["radius_m"], body["speed_percent"], body["source"]) == (200, 6.0, 70.0, "seed")
    assert body["hash"] == hashlib.sha256(SEED).hexdigest()
    assert panel.save("6.35", "70.5", ', "expectedHash": "%s"' % body["hash"])[0] == 200
    stored = json.loads(panel.file.read_text())
    assert list(stored.items()) == [("capture_ms", 91000), ("radius_cm", 635), ("speed_permille", 705),
                                    ("lead_percent", 2), ("overtime_max_ms", 61000)]
    status, body = panel.call(URL)[:2]
    assert (status, body["radius_m"], body["speed_percent"], body["source"]) == (200, 6.35, 70.5, "override")
    assert panel.backup_contents() == [SEED]
    first = panel.file.read_bytes()
    assert panel.save("7", "100")[0] == 200
    assert first in panel.backup_contents()
    panel.check_others()


@pytest.mark.parametrize("radius,speed,cm,permille", [
    ("5.00", "30.0", 500, 300), ("10.00", "100.0", 1000, 1000), ("6.35", "70.5", 635, 705),
    ("5", "100", 500, 1000), ("6.3500", "70.50", 635, 705), ("8.2", "57.3", 820, 573)])
def test_exact_conversion(panel, radius, speed, cm, permille):
    assert panel.save(radius, speed)[0] == 200
    stored = json.loads(panel.file.read_text())
    assert (stored["radius_cm"], stored["speed_permille"]) == (cm, permille)
    assert type(stored["radius_cm"]) is int and type(stored["speed_permille"]) is int


INVALID = [
    '{"radius_m": %s, "speed_percent": 70}' % value
    for value in ("4.99", "10.01", "0", "-6", "6.355", "6.3500000000000000000000000000000000001",
                  "9.999999999999999999999999999999999999", "NaN", "Infinity", "-Infinity", "1e999999999",
                  "1e99999999999999999999", "true", "false", "null", '"6"', "[6]", "{}")
] + [
    '{"radius_m": 6, "speed_percent": %s}' % value
    for value in ("29.9", "100.1", "70.55", "70.000000000000000000000000000000001", "NaN", "true", '"70"')
] + [
    '{}', '{"radius_m": 6}', '{"speed_percent": 70}', '[]', '6', 'not json', '{"radius_m": 6, "radius_m": 7, "speed_percent": 70}',
    '{"radius_m": 6, "speed_percent": 70, "capture_ms": 91000}',
    '{"radius_m": 6, "speed_percent": 70, "lead_percent": 1}',
    '{"radius_m": 6, "speed_percent": 70, "overtime_max_ms": 1}',
    '{"radius_m": 6, "speed_percent": 70, "radius_cm": 600}',
    '{"radius_m": 6, "speed_percent": 70, "bogus": 1}',
]


def test_rejects_invalid_requests_without_writing(panel):
    for body in INVALID:
        status, reply, _ = panel.call(URL, body)
        assert status == 400, (body, status, reply)
    assert not panel.file.exists() and not panel.backups.exists()
    assert panel.save("6.00", "70.0")[0] == 200
    before = panel.file.read_bytes()
    backups = panel.backup_contents()
    for body in INVALID:
        assert panel.call(URL, body)[0] == 400, body
    assert panel.save(extra=', "expectedHash": "stale"')[0] == 409
    assert panel.file.read_bytes() == before and panel.backup_contents() == backups
    panel.check_others()


@pytest.mark.parametrize("content", [
    b"{", b"[]", b"\xff", b'{"radius_cm": 600}',
    SEED.replace(b"91000", b'"91000"'), SEED.replace(b"91000", b"91000.0"),
    SEED.replace(b"91000", b"NaN"), SEED.replace(b"}", b', "extra": 1}'),
])
def test_malformed_stored_file(panel, content):
    panel.file.write_bytes(content)
    status, reply = panel.call(URL)[:2]
    assert status == 500 and "malformed" in reply["error"]
    status, reply = panel.save()
    assert status == 409 and "malformed" in reply["error"]
    assert panel.file.read_bytes() == content and not panel.backups.exists()
    panel.check_others()


def test_malformed_seed_is_not_copied_into_override(panel):
    panel.seed.write_bytes(b"{")
    assert panel.call(URL)[0] == 500
    assert panel.save()[0] == 409
    assert not panel.file.exists()


@pytest.mark.parametrize("stored,shown", [
    (b"499", 5.0), (b"500", 5.0), (b"600", 6.0), (b"1000", 10.0), (b"1001", 10.0),
    (b"1500", 10.0), (b"300", 5.0),  # saved under the old 3-15 m range
    (b'"800"', 6.0), (b"800.5", 6.0), (b"null", 6.0), (None, 6.0)])
def test_stored_radius_is_read_clamped_or_defaulted(panel, stored, shown):
    content = (SEED.replace(b' "radius_cm": 600,', b"") if stored is None
               else SEED.replace(b'"radius_cm": 600', b'"radius_cm": ' + stored))
    panel.file.write_bytes(content)
    status, body = panel.call(URL)[:2]
    assert (status, body["radius_m"]) == (200, shown)
    assert panel.file.read_bytes() == content  # reading never rewrites the file
    assert panel.save("7.00", "70.0")[0] == 200
    assert json.loads(panel.file.read_text())["radius_cm"] == 700


def test_submitted_out_of_range_radius_is_rejected_with_the_new_limits(panel):
    for radius in ("4.99", "10.01", "3.00", "15.00"):
        status, reply = panel.save(radius)
        assert status == 400 and reply["error"].endswith("radius_m must be between 5.00 and 10.00"), reply


def test_revert(panel):
    assert panel.call(URL + "/revert", "{}")[0] == 404
    assert panel.save("9.00", "50.0")[0] == 200
    saved = panel.file.read_bytes()
    status, reply = panel.call(URL + "/revert", "{}")[:2]
    assert status == 200 and reply["source"] == "seed"
    assert not panel.file.exists() and saved in panel.backup_contents()
    assert panel.call(URL)[1]["radius_m"] == 6.0
    panel.check_others()


def test_save_and_revert_are_pending_until_restart(panel):
    # bot_ai_profiles.json hot-reloads and is never listed.
    assert panel.pending() == (["translation"], ["translation"])
    assert panel.save("9.00", "50.0")[0] == 200
    assert panel.pending() == (["translation", "koth_settings"], ["translation"])
    panel.started_at("2099-01-01T00:00:00Z")
    assert panel.pending()[0] == []
    panel.started_at("2000-01-01T00:00:00Z")
    assert panel.call(URL + "/revert", "{}")[0] == 200
    assert panel.pending() == (["translation", "koth_settings"], ["translation"])
    panel.started_at("2099-01-01T00:00:00Z")
    assert panel.pending()[0] == []


def test_revert_keeps_malformed_text_in_backup(panel):
    panel.file.write_bytes(b"{broken\r\n")
    assert panel.call(URL + "/revert", "{}")[0] == 200
    assert panel.backup_contents() == [b"{broken\r\n"]


def test_symlink_is_not_written(panel, tmp_path):
    target = tmp_path / "target.json"
    target.write_bytes(SEED)
    panel.file.symlink_to(target)
    assert panel.save()[0] == 409
    assert panel.call(URL + "/revert", "{}")[0] == 409
    assert panel.file.is_symlink() and target.read_bytes() == SEED


@pytest.mark.parametrize("stored_value,saved_value", [
    (0, 0), (120000, 120000), (120001, 120000), (180000, 120000), (-1, 0)])
def test_out_of_range_stored_overtime_is_clamped_on_read_and_saved_clamped(panel, stored_value, saved_value):
    stored = json.loads(SEED)
    stored["overtime_max_ms"] = stored_value
    panel.file.write_text(json.dumps(stored))
    before = panel.file.read_bytes()
    status, reply = panel.call(URL)[:2]
    assert (status, reply["hash"]) == (200, hashlib.sha256(before).hexdigest()), reply
    assert panel.file.read_bytes() == before  # a read never rewrites
    # overtime is not editable: an explicit value is refused, in range or not
    for value in (120001, 120000):
        assert panel.call(URL, '{"radius_m": 6, "speed_percent": 70, "overtime_max_ms": %d}' % value)[0] == 400
    assert panel.file.read_bytes() == before
    assert panel.save("6", "70", ', "expectedHash": "%s"' % reply["hash"])[0] == 200
    assert json.loads(panel.file.read_text())["overtime_max_ms"] == saved_value
    assert before in panel.backup_contents()


def test_auth_and_origin(panel):
    body = '{"radius_m": 6, "speed_percent": 70}'
    assert panel.call(URL, cookie=False)[0] == 401
    assert panel.call(URL, body, cookie=False)[0] == 401
    assert panel.call(URL + "/revert", "{}", cookie=False)[0] == 401
    assert panel.call(URL, body, origin="https://evil.example")[0] == 403
    assert panel.call(URL + "/revert", "{}", origin="https://evil.example")[0] == 403
    assert not panel.file.exists()


def test_tracked_seed_matches_contract():
    assert json.loads((REPO / "config" / "koth_settings.json").read_text()) == {
        "capture_ms": 90000, "radius_cm": 600, "speed_permille": 700, "lead_percent": 1, "overtime_max_ms": 60000}
