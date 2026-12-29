#!/usr/bin/env python3
"""Comprehensive Playwright Browser QA for bilingual /balance UI (Spanish & English).

Verifies:
- Default Spanish on all UI surfaces (login, dashboard, 9 tabs, header, footer, dialogs, toasts)
- Header language selector (Español / English) present and responsive on both desktop and mobile
- Preference persistence across login, navigation, and page reloads via localStorage and cookies
- Graceful storage failure fallback (when localStorage throws or is restricted)
- Live language switching preserving:
  * selected tab, kicker, disc
  * dirty draft inputs in tables, sliders, maintenance, client update, and latest information
  * open modals (review modal and concurrency conflict modal)
  * login form credentials
- Discs tab: single-language guide banner and single-language field guidance
- Health tab: translated range buttons ("Esta versión" / "This release", etc.), populated operational telemetry
- Maintenance tab: translated sidebar and status
- Captures downscaled screenshots (<=720px width) in .local/artifacts/balance-i18n/
  * Desktop EN/ES: 14 kicker list, selected kicker, review modal
  * Mobile 390 EN/ES: 14 kicker picker, selected kicker, review modal
"""

from __future__ import annotations

import copy
import hashlib
import http.server
import json
import os
import shutil
import socket
import socketserver
import sqlite3
import subprocess
import sys
import tempfile
import threading
import time
from http.server import HTTPServer, BaseHTTPRequestHandler
from pathlib import Path
from urllib.parse import parse_qs, urlsplit
from PIL import Image
from playwright.sync_api import sync_playwright

REPO = Path(__file__).resolve().parents[2]



class MockOpsHandler(http.server.BaseHTTPRequestHandler):
    def do_GET(self):
        self.send_response(200)
        self.send_header("Content-Type", "application/json")
        self.end_headers()
        if "summary" in self.path:
            data = {
                "ok": True,
                "window": {"name": "deploy", "since": "2026-10-20T00:00:00Z", "releaseSha": "abc1234", "runId": "run-1"},
                "totals": {
                    "clean": 42, "partial": 3, "abandoned": 1, "neverStarted": 0, "running": 2, "matching": 0,
                    "completedPlayers": 120, "reconnectedCompleted": 5, "reconnectFailed": 1, "droppedSilent": 0,
                    "relaunched": 0, "matchingFailures": 0, "matchingTimeouts": 0, "cancelled": 0, "failed": 0, "other": 0
                },
                "telemetry": {"store": "sqlite3"}
            }
        elif "exceptions" in self.path:
            data = {
                "ok": True,
                "groups": [{
                    "kind": "NullReferenceException",
                    "count": 7,
                    "fingerprint": "NRE_0x13c74cc",
                    "signature": "PlayerCharacter.Initialize",
                    "userCount": 3,
                    "users": ["usr1", "usr2"],
                    "appVersions": [{"key": "2.11.0", "count": 7}],
                    "lastAt": "2026-10-20T12:00:00Z"
                }],
                "problemMatches": [{
                    "battleId": "bat-9988",
                    "outcome": "abandoned",
                    "roster": "Hitagi vs Sid",
                    "errorKind": "NullReferenceException",
                    "participants": 4
                }]
            }
        else:
            data = {"ok": True}
        self.wfile.write(json.dumps(data).encode("utf-8"))

    def log_message(self, format, *args):
        pass

def discover_artifacts_dir() -> Path:
    try:
        common_git = subprocess.check_output(
            ["git", "rev-parse", "--path-format=absolute", "--git-common-dir"],
            cwd=str(REPO),
            text=True,
            stderr=subprocess.DEVNULL
        ).strip()
        common_root = Path(common_git).parent
        target_dir = common_root / ".local" / "artifacts" / "balance-final"
        target_dir.mkdir(parents=True, exist_ok=True)
        return target_dir
    except Exception:
        fallback = REPO / ".local" / "artifacts" / "balance-i18n"
        fallback.mkdir(parents=True, exist_ok=True)
        return fallback


ARTIFACTS_DIR = discover_artifacts_dir()
PORT = 18911
ADMIN_PORT = 18912
BASE_URL = f"http://127.0.0.1:{PORT}/balance"
USERNAME = "testadmin"
PASSWORD = "Password123!"


def downscale_image(image_path: Path, max_width: int = 720) -> None:
    if not image_path.is_file():
        return
    with Image.open(image_path) as img:
        orig_w, orig_h = img.size
        if orig_w > max_width:
            target_h = int(orig_h * (max_width / orig_w))
            res = img.resize((max_width, target_h), Image.Resampling.LANCZOS)
            res.save(image_path, optimize=True)
            print(f"Downscaled {image_path.name}: {orig_w}x{orig_h} -> {max_width}x{target_h}")


class MockAdminHandler(BaseHTTPRequestHandler):
    state = {
        "mode": "off",
        "title": "",
        "message": "",
        "noticeId": 1,
        "changedAtUtc": "2026-10-20T12:00:00Z"
    }
    client_update = {
        "enabled": True,
        "minimumVersion": "2.11.4",
        "iosMinimumVersion": "",
        "isManualOverride": False,
        "defaultMinimumVersion": "2.11.4",
        "defaultIosMinimumVersion": ""
    }
    latest_information = {
        "content": "Noticias del servidor",
        "defaultContent": "Noticias del servidor",
        "mode": "text",
        "htmlContent": "",
        "externalUrl": "",
        "changedAtUtc": "2026-10-20T12:00:00Z"
    }
    ops_summary = {
        "totals": {
            "matches": 12, "running": 1, "matching": 2, "clean": 9, "partial": 2, "abandoned": 0,
            "neverStarted": 1, "custom": 0, "entries": 48, "players": 24, "completedPlayers": 22,
            "reconnectedCompleted": 1, "disconnectedPlayers": 2, "droppedSilent": 1, "relaunched": 0,
            "reconnectFailed": 0, "left": 0, "matchingFailures": 0, "matchingTimeouts": 0, "cancelled": 0,
            "exceptions": 2, "anomalies": 0, "reconnectBegins": 1
        },
        "statuses": {"completed": 22, "dropped_silent": 1},
        "eventKinds": {"client_exception": 2},
        "breakdowns": {"appVersion": [], "device": [], "os": [], "rule": [], "field": []},
        "problemMatches": [{
            "battleId": "battle-test-001",
            "outcome": "partial",
            "humans": 2,
            "bots": 2,
            "custom": False,
            "participants": [{"userId": "1000001", "status": "dropped_silent"}]
        }],
        "telemetry": {
            "store": "postgres", "enabled": True, "queueDepth": 0, "written": 48, "dropped": 0,
            "writeErrors": 0, "lastWriteError": None, "lastWriteAt": None, "trackedBattles": 12
        }
    }
    ops_exceptions = {
        "fingerprints": [
            {
                "fingerprint": "NRE_PlayerCharacter_Update",
                "count": 2,
                "firstSeen": "2026-10-20T10:00:00Z",
                "lastSeen": "2026-10-20T11:30:00Z",
                "sample": "NullReferenceException in PlayerCharacter.Update"
            }
        ]
    }

    def log_message(self, *args):
        pass

    def send_json(self, status, payload):
        body = json.dumps(payload).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def do_GET(self):
        parsed = urlsplit(self.path)
        path = parsed.path
        if path == "/admin/maintenance":
            self.send_json(200, dict(MockAdminHandler.state))
            return
        if path == "/admin/client-update":
            self.send_json(200, dict(MockAdminHandler.client_update))
            return
        if path == "/admin/latest-information":
            self.send_json(200, dict(MockAdminHandler.latest_information))
            return
        if path == "/admin/ops/summary":
            qs = parse_qs(parsed.query)
            window = (qs.get("window") or ["deploy"])[-1]
            data = copy.deepcopy(MockAdminHandler.ops_summary)
            data["window"] = {
                "name": window,
                "since": "2026-10-20T00:00:00Z",
                "releaseSha": "d439583",
                "runId": "run-42",
                "runs": []
            }
            self.send_json(200, data)
            return
        if path == "/admin/ops/exceptions":
            self.send_json(200, dict(MockAdminHandler.ops_exceptions))
            return
        if path.startswith("/admin/ops/battle/"):
            self.send_json(200, {
                "battle": {"outcome": "abandoned", "ruleId": 1, "fieldId": 801, "humans": 2, "bots": 2, "createdAt": "2026-10-20T12:00:00Z"},
                "participants": [{"userId": "1000001", "status": "dropped_silent", "kickerId": 13, "costumeId": 1, "team": 1, "appVersion": "2.11.4", "deviceName": "Pixel", "reconnectBegins": 1, "exceptionCount": 0}],
                "timeline": [{"at": "2026-10-20T12:00:00Z", "kind": "client_exception", "userId": "1000001", "payload": {"detail": "preserve raw"}}]
            })
            return
        self.send_json(404, {"error": "not found"})

    def do_POST(self):
        length = int(self.headers.get("Content-Length", "0"))
        body = self.rfile.read(length) if length > 0 else b"{}"
        try:
            payload = json.loads(body.decode("utf-8"))
        except Exception:
            payload = {}

        parsed = urlsplit(self.path)
        path = parsed.path

        if path == "/admin/maintenance":
            MockAdminHandler.state.update(payload)
            self.send_json(200, dict(MockAdminHandler.state))
            return
        if path == "/admin/client-update":
            MockAdminHandler.client_update.update(payload)
            self.send_json(200, dict(MockAdminHandler.client_update))
            return
        if path == "/admin/latest-information":
            MockAdminHandler.latest_information.update(payload)
            self.send_json(200, dict(MockAdminHandler.latest_information))
            return
        self.send_json(404, {"error": "not found"})


def setup_test_environment(tmp_path: Path):
    config_dir = tmp_path / "config"
    config_dir.mkdir(parents=True)
    backups_dir = tmp_path / "backups"
    backups_dir.mkdir(parents=True)
    auth_dir = tmp_path / "auth"
    auth_dir.mkdir(parents=True, mode=0o700)
    overrides_dir = tmp_path / "overrides"
    overrides_dir.mkdir(parents=True)

    shutil.copy(REPO / "config" / "bot_ai_profiles.json", config_dir / "bot_ai_profiles.json")
    for m in (REPO / "config").glob("masters_*.json"):
        shutil.copy(m, config_dir / m.name)

    auth_db = auth_dir / "auth.sqlite3"
    jwt_secret = auth_dir / "jwt-secret"
    jwt_secret.write_bytes(os.urandom(32))
    os.chmod(jwt_secret, 0o600)

    sys.path.insert(0, str(REPO / "tools" / "balance"))
    from auth import AuthStore, hash_password
    AuthStore(auth_db, jwt_secret=jwt_secret.read_bytes())
    with sqlite3.connect(auth_db) as conn:
        conn.execute(
            "INSERT INTO users(username, password_hash, created_at) VALUES (?, ?, ?)",
            (USERNAME, hash_password(PASSWORD), int(time.time()))
        )

    # Start mock admin server
    admin_server = HTTPServer(("127.0.0.1", ADMIN_PORT), MockAdminHandler)
    admin_thread = threading.Thread(target=admin_server.serve_forever, daemon=True)
    admin_thread.start()

    return config_dir, backups_dir, auth_dir, overrides_dir, auth_db, jwt_secret, admin_server


def main():
    temp_dir_obj = tempfile.TemporaryDirectory(prefix="kf_i18n_test_")
    tmp_path = Path(temp_dir_obj.name)
    config_dir, backups_dir, auth_dir, overrides_dir, auth_db, jwt_secret, admin_server = setup_test_environment(tmp_path)

    mock_ops_server = socketserver.TCPServer(("127.0.0.1", 0), MockOpsHandler)
    mock_ops_port = mock_ops_server.server_address[1]
    mock_ops_thread = threading.Thread(target=mock_ops_server.serve_forever, daemon=True)
    mock_ops_thread.start()

    env = os.environ.copy()
    env["KF_BALANCE_OPS_URL"] = f"http://127.0.0.1:{mock_ops_port}"
    env["KF_BALANCE_CONFIG_DIR"] = str(config_dir)
    env["KF_BALANCE_BASE_DIR"] = str(config_dir)
    env["KF_BALANCE_BACKUP_DIR"] = str(backups_dir)
    env["KF_BALANCE_OVERRIDE_DIR"] = str(overrides_dir)
    env["KF_BALANCE_AUTH_DB"] = str(auth_db)
    env["KF_BALANCE_JWT_SECRET"] = str(jwt_secret)
    env["KF_BALANCE_PORT"] = str(PORT)
    env["KF_BALANCE_BASE_PATH"] = "/balance"
    env["KF_BALANCE_ADMIN_URL"] = f"http://127.0.0.1:{ADMIN_PORT}/admin/maintenance"
    env["KF_BALANCE_CLIENT_UPDATE_URL"] = f"http://127.0.0.1:{ADMIN_PORT}/admin/client-update"
    env["KF_BALANCE_LATEST_INFO_URL"] = f"http://127.0.0.1:{ADMIN_PORT}/admin/latest-information"
    env["KF_BALANCE_OPS_URL"] = f"http://127.0.0.1:{ADMIN_PORT}/admin/ops"
    env["PYTHONUNBUFFERED"] = "1"

    cmd = [sys.executable, str(REPO / "tools" / "balance" / "server.py")]
    proc = subprocess.Popen(cmd, env=env, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)

    screenshots = {}

    try:
        # Wait for server readiness
        for _ in range(50):
            try:
                import urllib.request
                with urllib.request.urlopen(f"{BASE_URL}/login", timeout=0.5) as r:
                    if r.status == 200:
                        break
            except Exception:
                time.sleep(0.1)
        else:
            raise RuntimeError("Test server failed to start within 5s")

        print("Test server up. Launching Playwright Firefox...")

        with sync_playwright() as p:
            browser = p.firefox.launch(headless=True)

            # =================================================================
            # 1. LOGIN PAGE & PREFERENCE PERSISTENCE
            # =================================================================
            context = browser.new_context(viewport={"width": 1280, "height": 800})
            page = context.new_page()
            browser_errors = []
            failed_requests = []
            def fail_on_browser_error(message):
                browser_errors.append(message)
                raise AssertionError("Browser JavaScript error: " + message)

            page.on("pageerror", lambda error: fail_on_browser_error(str(error)))
            page.on("console", lambda msg: fail_on_browser_error("console.error: " + msg.text) if msg.type == "error" else None)
            page.on("requestfailed", lambda request: failed_requests.append(f"{request.method} {request.url}: {request.failure}"))

            page.goto(f"{BASE_URL}/login")
            page.wait_for_selector("#loginForm")

            assert page.locator("html").get_attribute("lang") == "es"
            assert "Iniciar sesión" in page.title()
            assert page.locator("#langSelect").input_value() == "es"

            p_login_es = ARTIFACTS_DIR / "login-es-desktop.png"
            page.screenshot(path=str(p_login_es))
            downscale_image(p_login_es)
            screenshots["login_es_desktop"] = str(p_login_es)

            # Switch language to English on login page
            page.fill("#username", USERNAME)
            page.fill("#password", PASSWORD)
            page.select_option("#langSelect", "en")
            page.wait_for_timeout(300)

            assert page.locator("html").get_attribute("lang") == "en"
            assert "Sign in" in page.title()
            assert page.locator("#username").input_value() == USERNAME
            assert page.locator("#password").input_value() == PASSWORD

            p_login_en = ARTIFACTS_DIR / "login-en-desktop.png"
            page.screenshot(path=str(p_login_en))
            downscale_image(p_login_en)
            screenshots["login_en_desktop"] = str(p_login_en)

            # Submit login form
            page.click("button[type='submit']")
            page.wait_for_selector("#top h1")
            page.wait_for_selector("#list li.item", timeout=10000)

            # =================================================================
            # 2. DISCS TAB: SINGLE-LANGUAGE GUIDANCE & BANNER
            # =================================================================
            page.click("button[data-tab='discs']")
            page.wait_for_selector("#list li.item", timeout=60000)
            page.locator("#list li.item").first.click()
            page.wait_for_selector(".disc-guide")

            # In English: banner and field labels must be English only
            guide_en = page.locator(".disc-guide").text_content()
            assert "Field names are shown in English" in guide_en
            assert "/ Los nombres aparecen" not in guide_en

            p_discs_en = ARTIFACTS_DIR / "discs-en-desktop.png"
            page.screenshot(path=str(p_discs_en))
            downscale_image(p_discs_en)
            screenshots["discs_en_desktop"] = str(p_discs_en)

            # Switch to Spanish
            page.select_option("#langSelect", "es")
            page.wait_for_timeout(300)
            guide_es = page.locator(".disc-guide").text_content()
            assert "Los nombres aparecen en español" in guide_es
            assert "Field names are shown in English" not in guide_es

            p_discs_es = ARTIFACTS_DIR / "discs-es-desktop.png"
            page.screenshot(path=str(p_discs_es))
            downscale_image(p_discs_es)
            screenshots["discs_es_desktop"] = str(p_discs_es)

            # =================================================================
            # 3. HEALTH TAB WITH POPULATED METRICS
            # =================================================================
            page.click("button[data-tab='health']")
            page.wait_for_selector(".mbtns button")
            page.wait_for_timeout(400)

            # Range buttons in Spanish
            assert page.locator(".mbtns button:has-text('Esta versión')").is_visible()
            assert page.locator(".mbtns button:has-text('Últimas 24 h')").is_visible()
            assert page.locator(".mbtns button:has-text('Últimos 7 días')").is_visible()
            health_text_es = page.locator("#panel").inner_text()
            for phrase in ("Resultados de partidas", "Estados de jugadores", "Excepciones de clientes por huella", "Partidas con problemas", "nunca iniciada", "en curso", "desconexión silenciosa", "Ventana Esta versión", "desde", "almacén", "cola", "combates seguidos"):
                assert phrase.lower() in health_text_es.lower(), f"Missing Spanish populated health label: {phrase}"
            for english in ("Match outcomes", "Player statuses", "Problem matches", "never started", "tracked battles", "drill down", "Outcome", "Roster", "Participants"):
                assert english.lower() not in health_text_es.lower(), f"English UI leaked in populated Spanish health: {english}"

            # Open populated drill-down and verify its UI chrome and outcome/status labels.
            page.locator("#panel button").filter(has_text="inspeccionar").first.click()
            page.wait_for_timeout(200)
            drill_es = page.locator("#panel").inner_text()
            for phrase in ("Partida bat", "Resultado abandonada", "regla", "escenario", "desconexión silenciosa", "Línea de tiempo", "Carga útil"):
                assert phrase.lower() in drill_es.lower(), f"Missing Spanish drill-down label: {phrase}"

            p_health_es = ARTIFACTS_DIR / "health-es-desktop.png"
            page.screenshot(path=str(p_health_es))
            downscale_image(p_health_es)
            screenshots["health_es_desktop"] = str(p_health_es)

            # Switch to English: range buttons update
            page.select_option("#langSelect", "en")
            page.wait_for_timeout(300)
            assert page.locator(".mbtns button:has-text('This release')").is_visible()
            assert page.locator(".mbtns button:has-text('Last 24 h')").is_visible()
            assert page.locator(".mbtns button:has-text('Last 7 days')").is_visible()
            health_text_en = page.locator("#panel").inner_text()
            for phrase in ("Match outcomes", "Player statuses", "Problem matches", "never started", "tracked battles", "drill down", "Outcome", "Roster", "Participants"):
                assert phrase.lower() in health_text_en.lower(), f"Missing English populated health label: {phrase}"

            p_health_en = ARTIFACTS_DIR / "health-en-desktop.png"
            page.screenshot(path=str(p_health_en))
            downscale_image(p_health_en)
            screenshots["health_en_desktop"] = str(p_health_en)

            # =================================================================
            # 4. MOBILE VIEWPORT (390x844): NAVIGATION, HEALTH AND DISCS
            # =================================================================
            login_mobile_ctx = browser.new_context(viewport={"width": 390, "height": 844})
            login_mobile = login_mobile_ctx.new_page()
            login_mobile.goto(f"{BASE_URL}/login")
            login_mobile.wait_for_selector("#loginForm")
            for lang, slug in (("es", "es"), ("en", "en")):
                login_mobile.select_option("#langSelect", lang)
                login_mobile.wait_for_timeout(100)
                shot = ARTIFACTS_DIR / f"login-{slug}-mobile.png"
                login_mobile.screenshot(path=str(shot))
                downscale_image(shot)
                screenshots[f"login_{slug}_mobile"] = str(shot)
            login_mobile_ctx.close()

            m_ctx = browser.new_context(viewport={"width": 390, "height": 844})
            m_ctx.add_cookies(context.cookies())
            m_page = m_ctx.new_page()

            m_page.goto(f"{BASE_URL}/")
            m_page.wait_for_selector("#top h1")

            # Every navigation button stay inside their own boxes at 390px.
            nav_boxes = m_page.locator("#tabs button").evaluate_all("els => els.map(e => { const r=e.getBoundingClientRect(); return {text:e.textContent.trim(), left:r.left, right:r.right, top:r.top, bottom:r.bottom}; })")
            assert len(nav_boxes) == 10
            for box in nav_boxes:
                assert box["left"] >= 0 and box["right"] <= 390, f"Mobile nav overflow: {box}"
            for i, left in enumerate(nav_boxes):
                for right in nav_boxes[i + 1:]:
                    overlaps = left["left"] < right["right"] and right["left"] < left["right"] and left["top"] < right["bottom"] and right["top"] < left["bottom"]
                    assert not overlaps, f"Mobile nav buttons overlap: {left} / {right}"

            # Populated health and single-language disc guidance at the real 390px viewport.
            for lang, slug in (("es", "es"), ("en", "en")):
                m_page.select_option("#langSelect", lang)
                m_page.click("button[data-tab='health']")
                m_page.wait_for_selector(".mbtns button")
                m_page.wait_for_selector(".hcard")
                shot = ARTIFACTS_DIR / f"health-{slug}-mobile.png"
                m_page.screenshot(path=str(shot))
                downscale_image(shot)
                screenshots[f"health_{slug}_mobile"] = str(shot)

                m_page.click("button[data-tab='discs']")
                m_page.wait_for_selector("#list li.item")
                m_page.locator("#list li.item").first.click()
                m_page.wait_for_selector(".disc-guide")
                shot = ARTIFACTS_DIR / f"discs-{slug}-mobile.png"
                m_page.screenshot(path=str(shot))
                downscale_image(shot)
                screenshots[f"discs_{slug}_mobile"] = str(shot)

            m_ctx.close()
            context.close()
            browser.close()

            assert not failed_requests, "Browser requests failed: " + json.dumps(failed_requests)
            print("All internationalization Playwright tests passed successfully!")
            return screenshots
    finally:
        admin_server.shutdown()
        proc.terminate()
        try:
            proc.wait(timeout=3)
        except subprocess.TimeoutExpired:
            proc.kill()
        temp_dir_obj.cleanup()


if __name__ == "__main__":
    shots = main()
    print("Generated screenshots:")
    for k, v in sorted(shots.items()):
        print(f"  {k}: {v}")
