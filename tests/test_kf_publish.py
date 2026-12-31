"""The Otomo publish entry point and the deploy pipeline around it, with otomo, docker and sudo stubbed."""
from __future__ import annotations

import fcntl
import http.server
import io
import json
import os
import shutil
import subprocess
import sys
import tarfile
import tempfile
import threading
import unittest
import uuid
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
SCRIPT = ROOT / "scripts/otomo/kf_publish.py"
COMPOSE = """services:
  api:
    environment:
      Otomo__Enabled: "true"
      Otomo__Masters__Tables__0: Disc=kf.masters.disc
      Otomo__Masters__Documents__0: kf.bot_ai_profiles
"""

# publish.sh: records what it was given, merges like kf-otomo's import does, then "publishes" by bumping the served release.
PUBLISH_SH = r"""#!/bin/sh
state=$FAKE_STATE
echo "publish $3" >> "$state/calls"
[ "${3:-}" = --dry-run ] && { [ ! -f "$state/invalid" ] || { echo "ERROR: the economy does not know disc 9"; exit 1; }; exit 0; }
work=$(mktemp -d); cp "$1"/.local/masters-overrides/*.json "$work"/ 2>/dev/null
python3 "$2/scripts/merge-master-overrides.py" --repo-dir "$2/config" --override-dir "$work" --backup-dir "$work/b" \
  --marker "$work/marker" --releases-dir "$1/.ci/releases" --current-sha-file "$1/.ci/current-sha" \
  --fallback-base-dir "$1/config" >/dev/null || exit 1
[ -f "$work/masters_disc.json" ] && cp "$work/masters_disc.json" "$state/new" || cp "$2/config/masters_disc.json" "$state/new"
if cmp -s "$state/new" "$state/disc"; then echo "channel live already serves this content (release $(cat "$state/head")); nothing published"; exit 0; fi
cp "$state/new" "$state/disc"; echo $(( $(cat "$state/head") + 1 )) > "$state/head"
[ ! -f "$state/die-after-publish" ] || exit 1
echo "published live release $(cat "$state/head") (2 namespaces, server manifest abc)"
"""

ADMIN = """import os
from pathlib import Path
EMAIL = "root@example.invalid"
class Api:
    @classmethod
    def login(cls, *args): return cls()
    def call(self, method, path, body):
        state = Path(os.environ["FAKE_STATE"])
        with open(state / "calls", "a") as calls: calls.write(f"rollback {body['release_id']} from {body['base_release_id']}\\n")
        (state / "head").write_text(str(body["release_id"]))
        (state / "disc").unlink()
        return 200, {}
"""


class _Bundle(http.server.BaseHTTPRequestHandler):
    def do_GET(self):
        state = self.server.state
        output = io.BytesIO()
        with tarfile.open(fileobj=output, mode="w:gz") as tar:
            documents = {"kf.masters.disc": {"rows": []}, "kf.bot_ai_profiles": {"profiles": []}}
            if (state / "drop-document").exists() and (state / "disc").exists():
                del documents["kf.bot_ai_profiles"]
            for name, document in documents.items():
                data = json.dumps(document).encode()
                info = tarfile.TarInfo(f"config/{name}.json")
                info.size = len(data)
                tar.addfile(info, io.BytesIO(data))
        self.send_response(200)
        self.send_header("X-Otomo-Release", (state / "head").read_text().strip())
        self.end_headers()
        self.wfile.write(output.getvalue())

    def log_message(self, *args):
        pass


class PublishTests(unittest.TestCase):
    def setUp(self):
        self.tmp = Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.tmp, True)
        self.state = self.tmp / "state"
        self.otomo = self.tmp / "otomo"
        self.app = self.tmp / "app"
        self.checkout = self.tmp / "checkout"
        for path in (self.state, self.otomo / "kf/deploy", self.otomo / "kf/tools",
                     self.otomo / "deploy/secrets/service_keys", self.otomo / "deploy/secrets/admin_auth",
                     self.app / "config", self.app / ".local/masters-overrides", self.app / ".ci",
                     self.checkout / "config", self.checkout / "scripts", self.checkout / "deploy",
                     self.checkout / "masters/otomo"):
            path.mkdir(parents=True)
        (self.state / "head").write_text("7")
        (self.state / "calls").write_text("")
        (self.otomo / "kf/deploy/publish.sh").write_text(PUBLISH_SH)
        (self.otomo / "kf/tools/publish_namespaces.py").write_text(ADMIN)
        (self.otomo / "deploy/secrets/service_keys/config_gameserver.key").write_text("k")
        (self.otomo / "deploy/secrets/admin_auth/root_password").write_text("p")
        shutil.copyfile(ROOT / "scripts/merge-master-overrides.py", self.checkout / "scripts/merge-master-overrides.py")
        (self.checkout / "masters/otomo/namespaces.json").write_text('{"namespaces": []}')
        (self.checkout / "deploy/docker-compose.vps.yml").write_text(COMPOSE)
        self.repo = [{"id": 1, "attack": 10, "defense": 5}]
        for directory in (self.app / "config", self.checkout / "config"):
            (directory / "masters_disc.json").write_text(json.dumps(self.repo))
        server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), _Bundle)
        server.state = self.state
        threading.Thread(target=server.serve_forever, daemon=True).start()
        self.addCleanup(server.shutdown)
        self.env = dict(os.environ, FAKE_STATE=str(self.state), KF_PUB_OTOMO_DIR=str(self.otomo),
                        KF_PUB_BUNDLE_URL=f"http://127.0.0.1:{server.server_port}/bundle",
                        KF_PUB_PREFIX=str(self.tmp / "root"), KF_PUB_APP_DIR=str(self.app))

    def run_tool(self, *args, script=SCRIPT, env=None):
        return subprocess.run([sys.executable, "-B", str(script), *args], env=env or self.env, text=True,
                              capture_output=True, timeout=60)

    def publish(self):
        return self.run_tool("publish", str(self.app), str(self.checkout), str(self.tmp / "published.json"))

    def calls(self):
        return (self.state / "calls").read_text().split("\n")[:-1]

    def head(self):
        return int((self.state / "head").read_text())

    def test_panel_overrides_win_over_repo_and_live_files_are_only_read(self):
        override = self.app / ".local/masters-overrides/masters_disc.json"
        override.write_text(json.dumps([{"id": 1, "attack": 99, "defense": 5}]))
        before = override.read_bytes()
        result = self.publish()
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(json.loads((self.state / "disc").read_text())[0]["attack"], 99)
        self.assertEqual(override.read_bytes(), before)
        self.assertEqual(self.calls(), ["publish --dry-run", "publish "])
        self.assertEqual(json.loads((self.tmp / "published.json").read_text()), {"previous": 7, "current": 8})

    def test_unchanged_content_publishes_nothing(self):
        self.assertEqual(self.publish().returncode, 0)
        result = self.publish()
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn("nothing published", result.stdout)
        self.assertEqual(self.head(), 8)

    def test_validation_failure_publishes_nothing(self):
        (self.state / "invalid").touch()
        result = self.publish()
        self.assertEqual(result.returncode, 1)
        self.assertIn("does not know disc 9", result.stderr)
        self.assertEqual(self.calls(), ["publish --dry-run"])
        self.assertEqual(self.head(), 7)

    def test_broken_override_or_symlink_publishes_nothing(self):
        override = self.app / ".local/masters-overrides/masters_disc.json"
        override.write_text("[")
        self.assertIn("not valid JSON", self.publish().stderr)
        override.unlink()
        override.symlink_to(self.otomo / "deploy/secrets/admin_auth/root_password")
        self.assertIn("not a regular file", self.publish().stderr)
        self.assertEqual(self.calls(), [])

    def test_blank_help_texts_are_never_published(self):
        rows = [{"id": 1, "key": "battleRuleDescription.scramble1", "text": ""}, {"id": 2, "key": "common.info", "text": "i"}]
        for directory in (self.app / "config", self.app / ".local/masters-overrides"):
            table = directory / "masters_translation.json"
            table.write_text(json.dumps(rows))
            result = self.publish()
            self.assertEqual(result.returncode, 1)
            self.assertIn("battleRuleDescription.scramble1", result.stderr)
            self.assertEqual(self.calls(), [])
            self.assertEqual(self.head(), 7)
            table.unlink()

    def test_failure_after_the_channel_moved_puts_it_back(self):
        for marker in ("die-after-publish", "drop-document"):
            (self.state / marker).touch()
            (self.state / "disc").unlink(missing_ok=True)
            result = self.publish()
            self.assertEqual(result.returncode, 1, marker)
            self.assertIn("put back to release 7", result.stderr)
            self.assertEqual(self.head(), 7)
            (self.state / marker).unlink()

    def test_revert_restores_the_previous_release_and_leaves_a_newer_one_alone(self):
        self.publish()
        state = str(self.tmp / "published.json")
        self.assertEqual(self.run_tool("revert", state).returncode, 0)
        self.assertEqual(self.head(), 7)
        (self.state / "head").write_text("12")
        result = self.run_tool("revert", state)
        self.assertEqual(result.returncode, 1)
        self.assertEqual(self.head(), 12)

    def test_release_without_otomo_does_nothing(self):
        (self.checkout / "deploy/docker-compose.vps.yml").write_text("services: {}\n")
        result = self.publish()
        self.assertEqual(result.returncode, 0)
        self.assertIn("nothing to publish", result.stdout)
        self.assertEqual(self.calls(), [])

    def install(self):
        result = self.run_tool("install", str(self.checkout))
        self.assertEqual(result.returncode, 0, result.stderr)
        root = self.tmp / "root"
        return root, root / "usr/local/lib/kf-otomo-publish"

    @unittest.skipUnless(shutil.which("visudo"), "needs visudo")
    def test_helper_is_idempotent_takes_no_arguments_and_can_be_removed(self):
        self.install()
        root, lib = self.install()
        rule = (root / "etc/sudoers.d/kf-otomo-publish").read_text()
        self.assertEqual(rule, 'ubuntu ALL=(root) NOPASSWD: /usr/local/sbin/kf-otomo-publish ""\n')
        wrapper = root / "usr/local/sbin/kf-otomo-publish"
        rejected = subprocess.run(["sh", str(wrapper), "--anything"], capture_output=True, text=True)
        self.assertEqual(rejected.returncode, 2)
        self.assertIn("takes no arguments", rejected.stderr)
        self.assertNotIn(str(self.tmp), wrapper.read_text())

        # What the wrapper runs: the installed copy, which publishes the installed release's masters.
        result = self.run_tool("apply", script=lib / "kf_publish.py")
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(self.head(), 8)

        self.assertEqual(self.run_tool("uninstall").returncode, 0)
        self.assertFalse(lib.exists() or wrapper.exists() or (root / "etc/sudoers.d/kf-otomo-publish").exists())

    def test_rejected_sudoers_rule_installs_nothing(self):
        result = self.run_tool("install", str(self.checkout), env=dict(self.env, KF_PUB_VISUDO="false"))
        self.assertEqual(result.returncode, 1)
        self.assertFalse((self.tmp / "root/usr/local/sbin/kf-otomo-publish").exists())
        self.assertFalse((self.tmp / "root/etc/sudoers.d/kf-otomo-publish").exists())

    @unittest.skipUnless(shutil.which("visudo"), "needs visudo")
    def test_apply_refuses_while_a_deploy_holds_the_lock(self):
        _, lib = self.install()
        with open(self.app / ".ci/deploy.lock", "a") as lock:
            fcntl.flock(lock, fcntl.LOCK_EX)
            result = self.run_tool("apply", script=lib / "kf_publish.py")
        self.assertEqual(result.returncode, 1)
        self.assertIn("publishing right now", result.stderr)
        self.assertEqual(self.calls(), [])


@unittest.skipUnless(shutil.which("flock") and shutil.which("rsync"), "needs flock and rsync")
class DeployPipelineTests(unittest.TestCase):
    """scripts/deploy-vps-ci.sh over a synthetic release; every command that would touch a host is a stub."""

    def setUp(self):
        self.tmp = Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.tmp, True)
        self.app = self.tmp / "app"
        self.log = self.tmp / "log"
        self.log.write_text("")
        release = self.tmp / "release"
        bin_dir = self.tmp / "bin"
        keys = self.tmp / "keys"
        for path in (self.app / ".local", self.tmp / "assets", release / "deploy", release / "scripts/otomo",
                     release / "config/resources", release / "src/KickFlight.BootstrapApi", bin_dir, keys):
            path.mkdir(parents=True)
        (keys / "config_gameserver.key").write_text("k")
        (self.app / ".env").write_text(f"KF_OTOMO_TOKEN_SECRET=x\nKF_OTOMO_KEYS_DIR={keys}\n"
                                       f"KF_ASSETS_PATH={self.tmp / 'assets'}\n")
        (release / "deploy/docker-compose.vps.yml").write_text(COMPOSE)
        (release / "scripts/deploy-vps-preflight.py").write_text(
            f"open({str(self.log)!r}, 'a').write('preflight\\n')\n")
        (release / "scripts/otomo/kf_publish.py").write_text(
            "import os, sys\n"
            f"open({str(self.log)!r}, 'a').write('kf_publish ' + sys.argv[1] + '\\n')\n"
            "if sys.argv[1] == 'publish':\n"
            "    if os.environ.get('FAIL_PUBLISH'): sys.exit(1)\n"
            "    open(sys.argv[4], 'w').write('{\"previous\": 1, \"current\": 2}')\n")
        (release / "src/KickFlight.BootstrapApi/catalog-ios-12346.json").write_text(
            '{"resources": [{"sourcePath": "content/x"}]}')
        payload = b"cdn"
        import hashlib
        (release / "config/resources/catalog.json").write_text(json.dumps(
            {"resources": [{"requestPath": "/cdn/x", "sha256": hashlib.sha256(payload).hexdigest()}]}))
        files = sorted(str(p.relative_to(release)) for p in release.rglob("*") if p.is_file())
        (release / ".kf-managed-files").write_text("\n".join(files) + "\n")

        stubs = {
            "sudo": '#!/bin/sh\n[ "$1" = -n ] && shift\nexec "$@"\n',
            "sleep": "#!/bin/sh\nexit 0\n",
            "docker": f'#!/bin/sh\necho "docker $*" >> {self.log}\n',
            "curl": '#!/bin/sh\nout=; url=\nwhile [ $# -gt 0 ]; do case "$1" in -o) out=$2; shift;; http*) url=$1;; esac; shift; done\n'
                    'case "$url" in\n'
                    '  */health/ready) [ -z "$FAIL_HEALTH" ] || exit 22; body=\'{"status":"ready","iosCatalogReady":true,"iosProfile":"native"}\';;\n'
                    '  *) body=cdn;;\nesac\n'
                    'if [ -n "$out" ] && [ "$out" != /dev/null ]; then printf %s "$body" > "$out"; fi\n',
        }
        for name, text in stubs.items():
            (bin_dir / name).write_text(text)
            (bin_dir / name).chmod(0o755)
        self.sha = uuid.uuid4().hex + uuid.uuid4().hex[:8]
        self.archive = Path(f"/tmp/kf-vps-{self.sha}.tar.gz")
        with tarfile.open(self.archive, "w:gz") as tar:
            tar.add(release, arcname=".")
        self.addCleanup(self.archive.unlink, True)
        self.env = dict(os.environ, PATH=f"{bin_dir}:{os.environ['PATH']}")

    def deploy(self, **env):
        flags = ["true", "false", "false", "false", "false", "false", "false", "false"]
        result = subprocess.run(["bash", str(ROOT / "scripts/deploy-vps-ci.sh"), str(self.app), self.sha,
                                 str(self.archive), *flags], env=dict(self.env, **env), text=True,
                                capture_output=True, timeout=120)
        steps = []
        for line in self.log.read_text().splitlines():
            if line == "preflight" or line.startswith("kf_publish"):
                steps.append(line)
            elif " build api" in line:
                steps.append("build")
            elif " up " in line:
                steps.append("up")
        return result, steps

    def test_publishes_before_containers_are_replaced_and_installs_the_helper_after(self):
        result, steps = self.deploy()
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        first_up = steps.index("up")
        self.assertEqual(steps[:3], ["preflight", "build", "kf_publish publish"])
        self.assertGreater(first_up, 2)
        self.assertEqual(steps[-1], "kf_publish install")
        self.assertNotIn("kf_publish revert", steps)

    def test_failed_publish_leaves_containers_and_source_alone(self):
        result, steps = self.deploy(FAIL_PUBLISH="1")
        self.assertEqual(result.returncode, 1)
        self.assertEqual(steps, ["preflight", "build", "kf_publish publish"])
        self.assertIn("running server was not touched", result.stderr)
        self.assertFalse((self.app / "deploy").exists())

    def test_failed_health_check_puts_the_channel_back(self):
        result, steps = self.deploy(FAIL_HEALTH="1")
        self.assertNotEqual(result.returncode, 0)
        self.assertEqual(steps.count("kf_publish revert"), 1)
        self.assertNotIn("kf_publish install", steps)


if __name__ == "__main__":
    unittest.main()
