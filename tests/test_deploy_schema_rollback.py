"""scripts/deploy-vps-ci.sh when a release that migrates the player database fails: the old code only starts on the
old schema. Docker is a stub that keeps a schema version; the script runs from stdin, as the workflow runs it."""
import hashlib
import json
import os
import shutil
import subprocess
import tarfile
import tempfile
import unittest
import uuid
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]

# "up" of the new release migrates to MIGRATE_TO. Every "exec" reads its stdin, as "compose exec -T" does: a call
# without its own stdin would swallow the rest of the script.
DOCKER = """#!/usr/bin/env python3
import os, sys
from pathlib import Path
state = Path(os.environ["STATE"])
args = " ".join(sys.argv[1:])
def read(name, default=""):
    return (state / name).read_text() if (state / name).exists() else default
def log(line):
    with (state / "log").open("a") as out:
        out.write(line + "\\n")
if " ps -a -q postgres" in args:
    print("c0ffee")
elif " exec -T postgres " in args:
    data = sys.stdin.buffer.read()
    if " pg_dump " in args:
        log("dump " + read("schema")); print("DUMP")
    elif "pg_restore --list" in args:
        pass
    elif "pg_restore" in args:
        print("-- restore to 3")
    elif "select coalesce" in args:
        print(read("schema"))
    elif b"restore to 3" in data:
        log("restore dump"); (state / "schema").write_text("3")
    elif b"rollback marker" in data:
        log("rollback sql")
        if os.environ.get("FAIL_ROLLBACK"):
            sys.exit(3)
        (state / "schema").write_text("3")
elif " up " in args:
    release = os.environ.get("KF_RELEASE_SHA", "")
    if release == os.environ["NEW_SHA"]:
        if os.environ.get("FAIL_BUILD"):
            log("build failed"); sys.exit(1)
        (state / "schema").write_text(os.environ.get("MIGRATE_TO", "9"))
    log("up new" if release == os.environ["NEW_SHA"] else "up previous " + ("no-start" if "--no-start" in args else ""))
    (state / "running").write_text(release)
elif " stop api" in args:
    log("stop api")
"""
CURL = """#!/bin/sh
out=; url=
while [ $# -gt 0 ]; do case "$1" in -o) out=$2; shift;; http*) url=$1;; esac; shift; done
new=; [ "$(cat "$STATE/running")" != "$NEW_SHA" ] || new=1
case "$url" in
  */health/ready) [ -z "$new" ] || [ -z "$SIGNAL_DEPLOY" ] || kill -"$SIGNAL_DEPLOY" "$PPID"
    [ -z "$new" ] || [ -z "$FAIL_HEALTH" ] || exit 22; body='{"status":"ready","iosCatalogReady":true,"iosProfile":"native"}';;
  *) body=cdn; [ -z "$new" ] || [ -z "$FAIL_CDN" ] || body=broken;;
esac
if [ -n "$out" ] && [ "$out" != /dev/null ]; then printf %s "$body" > "$out"; fi
"""


@unittest.skipUnless(shutil.which("flock") and shutil.which("rsync"), "needs flock and rsync")
class DeploySchemaRollbackTests(unittest.TestCase):
    def setUp(self):
        self.tmp = Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.tmp, True)
        self.app = self.tmp / "app"
        self.state = self.tmp / "state"
        bin_dir, keys = self.tmp / "bin", self.tmp / "keys"
        for path in (self.app / ".local", self.tmp / "assets", self.state, bin_dir, keys):
            path.mkdir(parents=True)
        (keys / "config_gameserver.key").write_text("k")
        (self.app / ".env").write_text(f"KF_OTOMO_TOKEN_SECRET=x\nKF_OTOMO_KEYS_DIR={keys}\n"
                                       f"KF_ASSETS_PATH={self.tmp / 'assets'}\n")
        (self.state / "schema").write_text("3")
        self.previous_sha, self.sha = (uuid.uuid4().hex + uuid.uuid4().hex[:8] for _ in range(2))
        previous = self._release(self.app / ".ci/releases" / self.previous_sha, "old", 51)
        shutil.copytree(previous, self.app, dirs_exist_ok=True)
        (self.app / ".ci/current-sha").write_text(self.previous_sha + "\n")
        shutil.copy(previous / ".kf-managed-files", self.app / ".ci/deployed-files")
        (self.state / "running").write_text(self.previous_sha)

        new = self._release(self.tmp / "release", "new", 52)
        self.archive = Path(f"/tmp/kf-vps-{self.sha}.tar.gz")
        with tarfile.open(self.archive, "w:gz") as tar:
            tar.add(new, arcname=".")
        self.addCleanup(self.archive.unlink, True)

        stubs = {"sudo": '#!/bin/sh\n[ "$1" = -n ] && shift\nexec "$@"\n', "sleep": "#!/bin/sh\nexit 0\n",
                 "docker": DOCKER, "curl": CURL}
        for name, text in stubs.items():
            (bin_dir / name).write_text(text)
            (bin_dir / name).chmod(0o755)
        self.env = dict(os.environ, PATH=f"{bin_dir}:{os.environ['PATH']}", STATE=str(self.state), NEW_SHA=self.sha)

    def _release(self, root: Path, name: str, revision: int) -> Path:
        files = {
            "deploy/docker-compose.vps.yml": "services: {}\n",
            "src/KickFlight.BootstrapApi/catalog-ios-12346.json": '{"resources": [{"sourcePath": "content/x"}]}',
            "config/resources/catalog.json": json.dumps(
                {"resources": [{"requestPath": "/cdn/x", "sha256": hashlib.sha256(b"cdn").hexdigest()}]}),
            "config/resources/title-minimum.json": f'{{\n  "revision": {revision},\n}}\n',
            f"config/fixtures/resource-list-12345-from-{revision}.json": "{}",
            "version.txt": name,
        }
        if name == "new":
            files["deploy/sql/rollback-otomo-schema.sql"] = "-- rollback marker\n"
        for relative, text in files.items():
            (root / relative).parent.mkdir(parents=True, exist_ok=True)
            (root / relative).write_text(text)
        (root / ".kf-managed-files").write_text("\n".join(sorted(files)) + "\n")
        return root

    def deploy(self, **env):
        flags = ["true", "false", "false", "false", "false", "false", "true", "false"]
        with (ROOT / "scripts/deploy-vps-ci.sh").open("rb") as script:
            result = subprocess.run(["bash", "-s", "--", str(self.app), self.sha, str(self.archive), *flags],
                                    stdin=script, env=dict(self.env, **env), capture_output=True, timeout=120)
        log = self.state / "log"
        steps = log.read_text().splitlines() if log.exists() else []
        return result.returncode, result.stdout.decode() + result.stderr.decode(), steps

    def schema(self):
        return (self.state / "schema").read_text()

    def current_sha(self):
        return (self.app / ".ci/current-sha").read_text().strip()

    def test_success_dumps_before_the_new_api_and_runs_no_rollback(self):
        status, output, steps = self.deploy()
        self.assertEqual(status, 0, output)
        self.assertLess(steps.index("dump 3"), steps.index("up new"))
        self.assertNotIn("rollback sql", steps)
        self.assertEqual((self.schema(), self.current_sha()), ("9", self.sha))

    def test_failure_before_the_migration_restores_the_code_only(self):
        status, output, steps = self.deploy(FAIL_BUILD="1")
        self.assertNotEqual(status, 0)
        self.assertNotIn("rollback sql", steps)
        self.assertNotIn("restore dump", steps)
        self.assertEqual((self.app / "version.txt").read_text(), "old")
        self.assertIn("restored and ready on schema 3", output)

    def test_failure_before_healthy_returns_the_schema_before_starting_the_old_code(self):
        status, output, steps = self.deploy(FAIL_HEALTH="1")
        self.assertNotEqual(status, 0)
        up_previous = steps.index("up previous ")
        self.assertLess(steps.index("stop api"), steps.index("rollback sql"))
        self.assertLess(steps.index("rollback sql"), up_previous)
        self.assertEqual(steps.count("rollback sql"), 1)
        self.assertEqual((self.schema(), self.current_sha()), ("3", self.previous_sha))
        self.assertIn("restored and ready on schema 3", output)
        # The old tree drops the SQL from the app directory; the copy outside it survives, as does the dump.
        self.assertFalse((self.app / "deploy/sql/rollback-otomo-schema.sql").exists())
        self.assertTrue((self.app / ".ci/rollback/rollback-otomo-schema.sql").exists())
        self.assertEqual(len(list((self.app / ".ci/db-backups").glob("pre-*-v3.dump"))), 1)
        # A client that already holds the failed release's catalog revision still gets an answer.
        self.assertTrue((self.app / "config/fixtures/resource-list-12345-from-52.json").exists())

    def test_a_signal_during_the_deploy_rolls_back_too(self):
        status, output, steps = self.deploy(SIGNAL_DEPLOY="TERM")
        self.assertEqual(status, 143, output)
        self.assertLess(steps.index("rollback sql"), steps.index("up previous "))
        self.assertEqual((self.schema(), self.current_sha()), ("3", self.previous_sha))

    def test_partial_migration_restores_the_dump(self):
        status, output, steps = self.deploy(FAIL_HEALTH="1", MIGRATE_TO="6")
        self.assertNotEqual(status, 0)
        self.assertNotIn("rollback sql", steps)
        self.assertLess(steps.index("restore dump"), steps.index("up previous "))
        self.assertEqual(self.schema(), "3")

    def test_failed_rollback_sql_falls_back_to_the_dump(self):
        _, output, steps = self.deploy(FAIL_HEALTH="1", FAIL_ROLLBACK="1")
        self.assertLess(steps.index("rollback sql"), steps.index("restore dump"))
        self.assertEqual(self.schema(), "3", output)

    def test_old_code_is_not_started_when_the_schema_cannot_be_returned(self):
        # A schema older than the pre-deploy one is nothing this script knows how to undo.
        status, output, steps = self.deploy(FAIL_HEALTH="1", MIGRATE_TO="2")
        self.assertNotEqual(status, 0)
        self.assertIn("up previous no-start", steps)
        self.assertNotIn("up previous ", steps)
        self.assertIn("could NOT be returned to schema 3", output)

    def test_nothing_is_rolled_back_once_the_new_release_was_healthy(self):
        status, output, steps = self.deploy(FAIL_CDN="1")
        self.assertNotEqual(status, 0)
        self.assertNotIn("rollback sql", steps)
        self.assertNotIn("stop api", steps)
        self.assertEqual((self.schema(), self.current_sha()), ("9", self.sha))
        self.assertEqual((self.app / "version.txt").read_text(), "new")
        self.assertIn("NOTHING was rolled back", output)


if __name__ == "__main__":
    unittest.main()
