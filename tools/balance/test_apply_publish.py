"""Apply publishes to Otomo before it restarts the API, and only once the deployed API reads from Otomo."""
from __future__ import annotations

import importlib.util
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock

# Loaded by path under its own name: tools/badges also has a server.py, and whichever is imported first would win.
_HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(_HERE))
_spec = importlib.util.spec_from_file_location("balance_server_apply", _HERE / "server.py")
server = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(server)


class ApplyPublishTests(unittest.TestCase):
    def setUp(self):
        self.tmp = Path(tempfile.mkdtemp())
        self.restarted = self.tmp / "restarted"
        self.compose = self.tmp / "docker-compose.vps.yml"
        self.compose.write_text('Otomo__Enabled: "true"\n')
        for name, value in {
            "DEPLOYED_COMPOSE": self.compose,
            "APPLY_CMD": "touch %s" % self.restarted,
            "HEALTH_CMD": "true",
            "APPLY_TIMEOUT": 5.0,
            "api_started_at": lambda: None,
            "pending_overrides": lambda: {"pending": []},
        }.items():
            patcher = mock.patch.object(server, name, value)
            patcher.start()
            self.addCleanup(patcher.stop)

    def apply(self, publish):
        with mock.patch.object(server, "PUBLISH_CMD", publish):
            return server.apply_changes()

    def test_publishes_then_restarts(self):
        status, body = self.apply("echo published live release 9; test ! -e %s" % self.restarted)
        self.assertEqual(status, 200, body)
        self.assertTrue(self.restarted.exists())
        self.assertIn("published live release 9", body["output"])

    def test_failed_publish_does_not_restart_and_reports_why(self):
        status, body = self.apply("echo 'ERROR: publishing to Otomo failed: bad disc' >&2; exit 1")
        self.assertEqual(status, 502)
        self.assertFalse(body["ok"])
        self.assertIn("bad disc", body["error"])
        self.assertFalse(self.restarted.exists())

    def test_without_otomo_apply_is_only_the_restart(self):
        for compose in ("services: {}\n", None):
            if compose is None:
                self.compose.unlink()
            else:
                self.compose.write_text(compose)
            status, body = self.apply("exit 1")
            self.assertEqual(status, 200, body)
            self.assertTrue(self.restarted.exists())
            self.restarted.unlink()


if __name__ == "__main__":
    unittest.main()
