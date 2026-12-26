#!/usr/bin/env python3
"""King of the Hill bot profiles (mode "KingOfTheHill") in the balance panel server."""

from __future__ import annotations

import copy
import json
import sys
import urllib.error
import urllib.request
from pathlib import Path

import pytest

REPO = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(REPO / "tools" / "balance"))
import server as balance_server  # noqa: E402
from test_bot_ai import ServerFixture  # noqa: E402

KOTH = "KingOfTheHill"


def seed():
    base = json.loads((REPO / "config" / "bot_ai_profiles.json").read_text(encoding="utf-8"))
    koth = json.loads((REPO / "config" / "koth_bot_profiles.json").read_text(encoding="utf-8"))
    base["profiles"] = base["profiles"] + koth["profiles"]
    return base


def entry(config, mode, kicker):
    return next(p for p in config["profiles"] if p["mode"] == mode and p["kickerId"] == kicker)


def without_koth(config):
    config["profiles"] = [p for p in config["profiles"] if p["mode"] != KOTH]
    return config


def test_seed_is_valid_and_matches_the_gap_defaults():
    valid, errors, normalized = balance_server.validate_bot_ai_profiles(seed())
    assert valid, errors
    koth = [p for p in normalized["profiles"] if p["mode"] == KOTH]
    assert len(koth) == 14 and len(normalized["profiles"]) == 56
    assert koth == balance_server.with_koth_profiles(without_koth(seed())["profiles"])[42:]


@pytest.mark.parametrize("field,value,ok", [
    ("capture", 0, True), ("fight", 100, True), ("decisionIntervalMs", 500, True),
    ("decisionIntervalMs", 8000, True), ("capture", -1, False), ("defend", 101, False),
    ("block", 50.5, False), ("fight", "50", False), ("fight", True, False), ("fight", None, False),
    ("decisionIntervalMs", 0, False), ("decisionIntervalMs", 750, False),
    ("decisionIntervalMs", 8500, False), ("speed", 50, False),
])
def test_limits(field, value, ok):
    config = seed()
    entry(config, KOTH, 3)["koth"][field] = value
    valid, errors, _ = balance_server.validate_bot_ai_profiles(config)
    assert valid is ok, errors
    if not ok:
        assert any(field in e for e in errors), errors


@pytest.mark.parametrize("change,message", [
    (lambda c: entry(c, KOTH, 14).update(kickerId=15), "unknown kickerId 15"),
    (lambda c: entry(c, KOTH, 2).pop("koth"), "requires a 'koth' object"),
    (lambda c: entry(c, "FlagFlight", 2).update(koth={}), "unknown property 'koth'"),
    (lambda c: c["profiles"].remove(entry(c, KOTH, 9)), "mode 'KingOfTheHill' and kickerId 9"),
    (lambda c: entry(c, KOTH, 9).update(parameterId=99), "canonical formula 80"),
])
def test_structure_rejections(change, message):
    config = seed()
    change(config)
    valid, errors, _ = balance_server.validate_bot_ai_profiles(config)
    assert not valid
    assert any(message in e for e in errors), errors


def test_http_old_override_loads_saves_and_keeps_koth(tmp_path):
    fixture = ServerFixture(tmp_path)
    old = without_koth(seed())
    entry(old, "FlagFlight", 4)["motivations"]["attack"] = 11
    original = json.dumps(old)
    fixture.bot_ai_file.write_text(original, encoding="utf-8")
    fixture.start()
    try:
        url = f"http://127.0.0.1:{fixture.port}/balance/api/bot-ai/profiles"

        def get():
            request = urllib.request.Request(url, headers={"Cookie": fixture.cookie})
            with urllib.request.urlopen(request) as response:
                return json.loads(response.read())

        def post(body):
            request = urllib.request.Request(url, data=json.dumps(body).encode(), method="POST", headers={
                "Content-Type": "application/json", "Cookie": fixture.cookie,
                "Origin": f"http://127.0.0.1:{fixture.port}"})
            try:
                with urllib.request.urlopen(request) as response:
                    return response.status, json.loads(response.read())
            except urllib.error.HTTPError as error:
                return error.code, json.loads(error.read())

        data = get()
        assert entry(data, KOTH, 4)["motivations"]["attack"] == 11
        assert fixture.bot_ai_file.read_text(encoding="utf-8") == original  # reading never rewrites

        payload = {"version": 1, "profiles": data["profiles"], "expectedHash": data["hash"]}
        bad = copy.deepcopy(payload)
        entry(bad, KOTH, 4)["koth"]["capture"] = 101
        status, body = post(bad)
        assert status == 400 and "koth.capture" in body["error"]
        assert fixture.bot_ai_file.read_text(encoding="utf-8") == original

        entry(payload, KOTH, 4)["koth"]["capture"] = 77
        status, body = post(payload)
        assert status == 200, body
        # Separate files: bot_ai_profiles.json must stay strictly 42 regular profiles (rollback-safe).
        saved_base = json.loads(fixture.bot_ai_file.read_text(encoding="utf-8"))
        assert len(saved_base["profiles"]) == 42
        assert all(p["mode"] != KOTH and "koth" not in p for p in saved_base["profiles"])
        koth_file = fixture.bot_ai_file.parent / "koth_bot_profiles.json"
        assert koth_file.is_file()
        saved_koth = json.loads(koth_file.read_text(encoding="utf-8"))
        assert len(saved_koth["profiles"]) == 14
        assert entry(saved_koth, KOTH, 4)["koth"]["capture"] == 77
        saved = get()
        assert entry(saved, KOTH, 4)["koth"]["capture"] == 77
        assert saved["hash"] == body["hash"]
        status, _ = post(payload)  # stale hash
        assert status == 409

        # A client that posts no KotH mode keeps the stored one, whatever it does to Flag.
        stale = without_koth({"version": 1, "profiles": copy.deepcopy(saved["profiles"])})
        stale["expectedHash"] = saved["hash"]
        entry(stale, "FlagFlight", 4)["motivations"]["attack"] = 90
        status, body = post(stale)
        assert status == 200, body
        final = get()
        assert entry(final, KOTH, 4)["koth"]["capture"] == 77
        assert entry(final, KOTH, 4)["motivations"]["attack"] == 11
    finally:
        fixture.stop()
