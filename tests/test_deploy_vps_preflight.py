"""The VPS deploy refuses to touch the running server unless Otomo is configured and answering."""

import contextlib
import http.server
import io
import os
import shutil
import subprocess
import sys
import tarfile
import tempfile
import threading
import unittest
from pathlib import Path
from unittest import mock

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "scripts"))
preflight = __import__("deploy-vps-preflight")


class _Otomo(http.server.BaseHTTPRequestHandler):
    def do_GET(self):
        if "/bundle" in self.path and self.headers.get("Authorization") != "Bearer good-key":
            self.send_response(401)
        else:
            self.send_response(200 if "/bundle" in self.path else 404)
        self.end_headers()

    def log_message(self, *args):
        pass


class PreflightTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), _Otomo)
        threading.Thread(target=self.server.serve_forever, daemon=True).start()
        self.addCleanup(self.server.server_close)
        self.addCleanup(self.server.shutdown)
        self.keys = self.root / "keys"
        self.keys.mkdir()
        for name in preflight.KEY_FILES:
            (self.keys / name).write_text("good-key", encoding="utf-8")
        self.env = {"KF_OTOMO_TOKEN_SECRET": "s3cret-value", "KF_OTOMO_KEYS_DIR": str(self.keys)}
        # A docker that records its calls, has the network unless told otherwise, and answers the probe.
        self.stubs = self.root / "bin"
        self.stubs.mkdir()
        self.calls = self.root / "docker-calls"
        (self.stubs / "docker").write_text(f'''#!/bin/sh
echo "$1 $2" >> "{self.calls}"
[ "$1" = network ] && exit ${{STUB_NO_NETWORK:-0}}
for u in {" ".join(preflight.SERVICES)}; do
  [ "$u" = "$STUB_DOWN" ] && echo "down $u" || echo "up $u"
done
''', encoding="utf-8")
        (self.stubs / "docker").chmod(0o755)
        patcher = mock.patch.dict(os.environ, {
            "KF_PREFLIGHT_BUNDLE_URL": f"http://127.0.0.1:{self.server.server_port}/bundle",
            "PATH": f"{self.stubs}{os.pathsep}{os.environ['PATH']}",
        })
        patcher.start()
        self.addCleanup(patcher.stop)

    def run_preflight(self):
        env_file = self.root / ".env"
        env_file.write_text("".join(f"{k}={v}\n" for k, v in self.env.items()), encoding="utf-8")
        out, err = io.StringIO(), io.StringIO()
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
            code = preflight.main(["--env-file", str(env_file), "--timeout", "2"])
        return code, out.getvalue() + err.getvalue()

    def test_a_configured_and_answering_otomo_passes(self):
        self.assertEqual(0, self.run_preflight()[0])

    def test_missing_settings_are_named_and_values_are_not_printed(self):
        self.env["KF_OTOMO_TOKEN_SECRET"] = ""
        (self.keys / "chat_adapter.key").unlink()
        code, output = self.run_preflight()
        self.assertEqual(1, code)
        for name in ("KF_OTOMO_TOKEN_SECRET", "chat_adapter.key"):
            self.assertIn(name, output)
        for value in ("good-key", str(self.keys)):
            self.assertNotIn(value, output)

    def test_a_silent_service_and_a_refused_key_fail(self):
        (self.keys / "config_gameserver.key").write_text("wrong-key", encoding="utf-8")
        with mock.patch.dict(os.environ, {"STUB_DOWN": "otomo-session:8081"}):
            code, output = self.run_preflight()
        self.assertEqual(1, code)
        self.assertIn("otomo-session:8081 does not answer", output)
        self.assertIn("HTTP 401", output)
        self.assertNotIn("wrong-key", output)

    def test_a_missing_network_fails_without_starting_a_container(self):
        with mock.patch.dict(os.environ, {"STUB_NO_NETWORK": "1"}):
            code, output = self.run_preflight()
        self.assertEqual(1, code)
        self.assertIn("kf-otomo does not exist", output)
        self.assertNotIn("run --rm", self.calls.read_text(encoding="utf-8"))

    @unittest.skipUnless(all(shutil.which(tool) for tool in ("bash", "rsync", "flock", "curl", "tar")),
                         "deploy script tools are not installed")
    def test_the_deploy_script_fails_before_any_container_or_source_change(self):
        sha = "a" * 40
        app = self.root / "app"
        (app / ".local").mkdir(parents=True)
        # Enough for the script's own first gate; the preflight then finds a key missing.
        (self.keys / "patch_gameserver.key").unlink()
        (app / ".env").write_text("KF_DB_MODE=local\nKF_OTOMO_TOKEN_SECRET=x\n"
                                  f"KF_OTOMO_KEYS_DIR={self.keys}\n", encoding="utf-8")
        (app / "marker").write_text("running release", encoding="utf-8")
        release = self.root / "release"
        (release / "scripts").mkdir(parents=True)
        (release / "deploy").mkdir()
        shutil.copy(ROOT / "scripts/deploy-vps-preflight.py", release / "scripts")
        shutil.copy(ROOT / "deploy/docker-compose.vps.yml", release / "deploy")
        (release / "marker").write_text("new release", encoding="utf-8")
        (release / ".kf-managed-files").write_text("marker\n", encoding="utf-8")
        archive = Path(f"/tmp/kf-vps-{sha}.tar.gz")  # the path the script requires
        with tarfile.open(archive, "w:gz") as tar:
            tar.add(release, arcname=".")
        self.addCleanup(lambda: archive.unlink(missing_ok=True))
        result = subprocess.run(
            ["bash", str(ROOT / "scripts/deploy-vps-ci.sh"), str(app), sha, str(archive),
             "true", "false", "false", "false", "false", "false", "false", "false"],
            capture_output=True, text=True, timeout=120)

        self.assertNotEqual(0, result.returncode)
        self.assertIn("Otomo preflight failed", result.stderr)
        self.assertIn("patch_gameserver.key", result.stderr)
        # Looked at the network and probed it; nothing was built, started or stopped.
        self.assertEqual({"network inspect", "run --rm"}, set(self.calls.read_text(encoding="utf-8").splitlines()))
        self.assertEqual("running release", (app / "marker").read_text(encoding="utf-8"))


if __name__ == "__main__":
    unittest.main()
