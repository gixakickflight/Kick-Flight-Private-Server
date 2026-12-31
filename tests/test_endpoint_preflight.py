from __future__ import annotations

import importlib.util
import json
from pathlib import Path
import unittest

ROOT = Path(__file__).resolve().parents[1]
SCRIPT = ROOT / "scripts" / "patch-il2cpp-endpoints.py"
spec = importlib.util.spec_from_file_location("patch_il2cpp_endpoints", SCRIPT)
patcher = importlib.util.module_from_spec(spec)
assert spec.loader is not None
spec.loader.exec_module(patcher)


class EndpointPreflightTests(unittest.TestCase):
    def test_production_config_exists_and_matches_contract(self) -> None:
        config_path = ROOT / "config" / "apk-direct-server.production.json"
        self.assertTrue(config_path.is_file(), f"Missing config: {config_path}")
        config = json.loads(config_path.read_text(encoding="utf-8"))
        self.assertEqual(config["serverBaseUrl"], "http://kick-flight-fenix.us.ci:18080")
        self.assertEqual(config["photonHost"], "kick-flight-fenix.us.ci")
        self.assertEqual(config["versionName"], "2.11.1000")
        self.assertEqual(config["versionCode"], 75)
        self.assertEqual(
            config["patchFlags"],
            {
                "KF_PHOTON": "1",
                "KF_NATIVE": "1",
                "KF_AI_ROLES": "1",
                "KF_AI_ROLE_TARGETING": "1",
                "KF_AI_ROLE_DEPOSIT": "1",
                "KF_DIAG": "0",
                "KF_DAMAGE_DIAG": "0",
                "KF_RESULT_DIAG": "0",
                "KF_TARGET_FPS": "120",
                "KF_PUSH": "1",
                "CHAT_BASE_URL": "http://kick-flight-fenix.us.ci:18080?ns={0}",
            },
        )
        self.assertEqual(
            config["expectedSourceSha256"].lower(),
            "ffa620d2e2f905e729812606024e02741124951dce908bb2e0587f0a4e16e031".lower(),
        )

    def test_valid_ip_passes_preflight(self) -> None:
        url, authority, photon = patcher.validate_endpoint_preflight(
            "http://kick-flight-fenix.us.ci:18080",
            photon_host="kick-flight-fenix.us.ci",
            skip_dns_check=False,
        )
        self.assertEqual(url, "http://kick-flight-fenix.us.ci:18080")
        self.assertEqual(authority, "kick-flight-fenix.us.ci:18080")
        self.assertEqual(photon, "kick-flight-fenix.us.ci")

    def test_unresolvable_nxdomain_fails_preflight(self) -> None:
        with self.assertRaises(ValueError) as ctx:
            patcher.validate_endpoint_preflight(
                "http://kickflight-nxdomain.invalid:18080",
                skip_dns_check=False,
            )
        self.assertIn("kickflight-nxdomain.invalid", str(ctx.exception))
        self.assertIn("cannot be resolved", str(ctx.exception))

    def test_invalid_scheme_fails(self) -> None:
        with self.assertRaises(ValueError) as ctx:
            patcher.validate_endpoint_preflight(
                "https://kick-flight-fenix.us.ci:18080",
                skip_dns_check=True,
            )
        self.assertIn("serverBaseUrl must use http://", str(ctx.exception))

    def test_skip_preflight_bypasses_dns_check(self) -> None:
        url, authority, photon = patcher.validate_endpoint_preflight(
            "http://kickflight-nxdomain.invalid:18080",
            photon_host="kick-flight-fenix.us.ci",
            skip_dns_check=True,
        )
        self.assertEqual(url, "http://kickflight-nxdomain.invalid:18080")
        self.assertEqual(authority, "kickflight-nxdomain.invalid:18080")
        self.assertEqual(photon, "kick-flight-fenix.us.ci")


if __name__ == "__main__":
    unittest.main()
