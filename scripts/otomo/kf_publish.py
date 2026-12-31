#!/usr/bin/env python3
"""The one way the VPS publishes Kick-Flight's masters to Otomo: the deploy and the balance panel's Apply both use it.

It wraps kf-otomo's kf/deploy/publish.sh. The tables are the release's config/ with the panel's overrides on top (merged
by scripts/merge-master-overrides.py on a copy, so a repository change to a field wins and every other balance edit
stays). The live files are only read.

  publish <app_dir> <checkout> <state_file>   validate, publish, verify; on any failure the channel is left as it was
  revert <state_file>                         put the channel back if the publish recorded in state_file moved it
  dry-run <app_dir> <checkout>                validate and show what would change
  install <checkout> / uninstall              the root-owned helper behind the Apply button
  apply                                       what that helper runs: fixed paths, takes the deploy lock

Runs as root (kf-otomo's secrets are). Standard library only.
"""
from __future__ import annotations

import fcntl
import importlib.util
import io
import json
import os
import re
import shutil
import subprocess
import sys
import tarfile
import tempfile
import urllib.error
import urllib.request
from pathlib import Path

OTOMO = Path(os.environ.get("KF_PUB_OTOMO_DIR", "/opt/kf-otomo"))
BUNDLE_URL = os.environ.get("KF_PUB_BUNDLE_URL", "http://127.0.0.1:18093/internal/config/channels/live/bundle")
ADMIN_BASE = os.environ.get("KF_PUB_ADMIN_BASE", "http://127.0.0.1:8090")
PREFIX = Path(os.environ.get("KF_PUB_PREFIX", "/"))
VISUDO = os.environ.get("KF_PUB_VISUDO", "visudo")

APP_DIR = "/opt/kickflight"
PANEL_USER = "ubuntu"
LIB = "usr/local/lib/kf-otomo-publish"
WRAPPER = "usr/local/sbin/kf-otomo-publish"
SUDOERS = "etc/sudoers.d/kf-otomo-publish"
COMPOSE = "deploy/docker-compose.vps.yml"


class PublishError(Exception):
    pass


def configured(checkout: Path) -> bool:
    compose = checkout / COMPOSE
    return compose.is_file() and "Otomo__Enabled" in compose.read_text(encoding="utf-8")


def wanted_documents(checkout: Path) -> tuple[list[str], list[str]]:
    """(tables, whole documents) the API of this checkout reads from the channel."""
    text = (checkout / COMPOSE).read_text(encoding="utf-8")
    tables = re.findall(r"^\s*Otomo__Masters__Tables__\d+:\s*[\"']?\w+=([\w.]+)", text, re.M)
    documents = re.findall(r"^\s*Otomo__Masters__Documents__\d+:\s*[\"']?([\w.]+)", text, re.M)
    return tables, documents


def served() -> tuple[int | None, bytes]:
    """The release the API would load right now: (number, bundle). (None, b"") before the first publish."""
    key = (OTOMO / "deploy/secrets/service_keys/config_gameserver.key").read_text(encoding="utf-8").strip()
    request = urllib.request.Request(BUNDLE_URL, headers={"Authorization": "Bearer " + key})
    try:
        with urllib.request.urlopen(request, timeout=30) as response:
            return int(response.headers["X-Otomo-Release"]), response.read()
    except urllib.error.HTTPError as error:
        if error.code == 404:
            return None, b""
        raise PublishError(f"otomo config answered HTTP {error.code} for the live bundle") from None
    except (OSError, TypeError, ValueError) as error:
        raise PublishError(f"cannot read the live bundle from otomo: {error}") from None


def verify(checkout: Path, bundle: bytes) -> None:
    """The same checks the API makes before it takes a release (OtomoMasters.Unpack)."""
    documents = {}
    with tarfile.open(fileobj=io.BytesIO(bundle), mode="r:gz") as tar:
        for member in tar:
            if member.isfile() and member.name.startswith("config/") and member.name.endswith(".json"):
                documents[Path(member.name).stem] = tar.extractfile(member).read()
    tables, whole = wanted_documents(checkout)
    missing = [name for name in tables + whole if name not in documents]
    if missing:
        raise PublishError("the published release lacks what the API reads: " + ", ".join(missing))
    for name in tables:
        document = json.loads(documents[name].decode("utf-8-sig"))
        if not isinstance(document, dict) or not isinstance(document.get("rows"), list):
            raise PublishError(f"the published {name} is not a rows document")


def copy_files(source: Path, target: Path, pattern: str = "*.json") -> None:
    """Regular files only: what root reads must not be redirected by a link someone else planted."""
    target.mkdir(parents=True, exist_ok=True)
    if not source.is_dir():
        return
    for path in sorted(source.glob(pattern)):
        if path.is_symlink() or not path.is_file():
            raise PublishError(f"{path} is not a regular file")
        shutil.copyfile(path, target / path.name)


def refuse_blank_help(staged: Path) -> None:
    """The rule-help texts must reach Otomo whole: the API blanks them itself, and only for clients that have the
    banner pictures. A blank one published here would leave every other client with an empty help window."""
    for path in (staged / "config/masters_translation.json", staged / ".local/masters-overrides/masters_translation.json"):
        if not path.is_file():
            continue
        rows = json.loads(path.read_text(encoding="utf-8-sig"))
        rows = rows.get("rows", []) if isinstance(rows, dict) else rows
        blank = sorted(str(row.get("key")) for row in rows if isinstance(row, dict)
                       and str(row.get("key", "")).startswith("battleRuleDescription.") and not str(row.get("text", "")).strip())
        if blank:
            raise PublishError(f"{path.name} has blank rule help texts, which must not be published: " + ", ".join(blank[:5]))


def stage(app: Path, target: Path) -> None:
    """A private copy of what publish.sh reads from the server directory, checked to be JSON."""
    copy_files(app / "config", target / "config")
    copy_files(app / ".local/masters-overrides", target / ".local/masters-overrides")
    for path in sorted((target / ".local/masters-overrides").glob("*.json")):
        try:
            json.loads(path.read_text(encoding="utf-8-sig"))
        except ValueError as error:
            raise PublishError(f"balance override {path.name} is not valid JSON: {error}") from None
    refuse_blank_help(target)
    for name in (".local/deployed-masters-commit", ".ci/current-sha"):
        source = app / name
        if not source.is_file() or source.is_symlink():
            continue
        (target / name).parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(source, target / name)
        commit = source.read_text(encoding="utf-8", errors="replace").strip()
        if re.fullmatch(r"[0-9a-f]{40}", commit):
            copy_files(app / ".ci/releases" / commit / "config", target / ".ci/releases" / commit / "config")


def publish_sh(staged: Path, checkout: Path, *extra: str) -> str:
    command = ["sh", str(OTOMO / "kf/deploy/publish.sh"), str(staged), str(checkout), *extra]
    try:
        run = subprocess.run(command, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, timeout=600)
    except subprocess.TimeoutExpired:
        raise PublishError("publish.sh did not finish in 10 minutes") from None
    if run.returncode != 0:
        tail = "\n".join(run.stdout.strip().splitlines()[-8:])
        raise PublishError(f"publish.sh exited {run.returncode}:\n{tail}")
    return run.stdout


def rollback_channel(release: int, head: int) -> None:
    spec = importlib.util.spec_from_file_location("publish_namespaces", OTOMO / "kf/tools/publish_namespaces.py")
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    password = (OTOMO / "deploy/secrets/admin_auth/root_password").read_text(encoding="utf-8").strip()
    api = module.Api.login(ADMIN_BASE, ADMIN_BASE, module.EMAIL, password)
    status, payload = api.call("POST", "/api/admin/config/channels/live/rollback",
                               {"release_id": release, "base_release_id": head})
    if status >= 300:
        raise PublishError(f"rolling channel live back to release {release} failed: HTTP {status} {payload}")


def revert(previous: int | None) -> str:
    head, _ = served()
    if previous is None or head == previous:
        return f"channel live is at release {head}; nothing to put back"
    rollback_channel(previous, head)
    return f"channel live put back to release {previous} (was {head})"


def publish(app: Path, checkout: Path) -> dict:
    with tempfile.TemporaryDirectory() as tmp:
        staged = Path(tmp)
        stage(app, staged)
        publish_sh(staged, checkout, "--dry-run")
        previous, _ = served()
        try:
            output = publish_sh(staged, checkout)
            current, bundle = served()
            published = re.search(r"published live release (\d+)", output)
            if published and current != int(published.group(1)):
                raise PublishError(f"published release {published.group(1)} but otomo serves {current}")
            verify(checkout, bundle)
        except Exception as error:
            try:
                note = revert(previous)
            except Exception as failed:  # the first error is the one to report, with this beside it
                note = f"and the channel could NOT be put back: {failed}"
            raise PublishError(f"{error}\n{note}") from None
    for line in output.splitlines():
        if any(mark in line for mark in ("published live release", "already serves", "balance edits", "CONFLICT")):
            print(line)
    return {"previous": previous, "current": current}


def install(checkout: Path) -> None:
    """Idempotent. Everything root runs or merges from is copied where the panel's user cannot write."""
    lib = PREFIX / LIB
    lib.parent.mkdir(parents=True, exist_ok=True)
    fresh = Path(tempfile.mkdtemp(prefix=".kf-otomo-publish-", dir=lib.parent))
    fresh.chmod(0o755)
    shutil.copyfile(Path(__file__).resolve(), fresh / "kf_publish.py")
    for relative in ("scripts/merge-master-overrides.py", "masters/otomo/namespaces.json", COMPOSE):
        (fresh / "checkout" / relative).parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(checkout / relative, fresh / "checkout" / relative)
    copy_files(checkout / "config", fresh / "checkout/config")
    for path in fresh.rglob("*"):
        path.chmod(0o755 if path.is_dir() else 0o644)

    sudoers = PREFIX / SUDOERS
    sudoers.parent.mkdir(parents=True, exist_ok=True)
    # sudo ignores names with a dot, so the unchecked file is never in force.
    candidate = sudoers.with_name(sudoers.name + ".new")
    candidate.write_text(f'{PANEL_USER} ALL=(root) NOPASSWD: /{WRAPPER} ""\n', encoding="utf-8")
    candidate.chmod(0o440)
    if subprocess.run([VISUDO, "-cf", str(candidate)], stdout=subprocess.DEVNULL).returncode != 0:
        candidate.unlink()
        shutil.rmtree(fresh)
        raise PublishError("visudo rejected the sudoers rule; nothing was installed")

    old = lib.with_name(lib.name + ".old")
    shutil.rmtree(old, ignore_errors=True)
    if lib.exists():
        lib.rename(old)
    fresh.rename(lib)
    shutil.rmtree(old, ignore_errors=True)

    wrapper = PREFIX / WRAPPER
    wrapper.parent.mkdir(parents=True, exist_ok=True)
    temporary = wrapper.with_name(wrapper.name + ".new")
    temporary.write_text("#!/bin/sh\n"
                         "# Publishes the balance panel's overrides to Otomo. Takes no arguments.\n"
                         '[ "$#" -eq 0 ] || { echo "kf-otomo-publish takes no arguments" >&2; exit 2; }\n'
                         "exec env -i PATH=/usr/sbin:/usr/bin:/sbin:/bin HOME=/root LANG=C.UTF-8 "
                         f"/usr/bin/python3 -I -B /{LIB}/kf_publish.py apply\n", encoding="utf-8")
    temporary.chmod(0o755)
    temporary.replace(wrapper)
    candidate.replace(sudoers)


def uninstall() -> None:
    for relative in (SUDOERS, WRAPPER):
        (PREFIX / relative).unlink(missing_ok=True)
    shutil.rmtree(PREFIX / LIB, ignore_errors=True)


def apply() -> None:
    app = Path(os.environ.get("KF_PUB_APP_DIR", APP_DIR))
    checkout = Path(__file__).resolve().parent / "checkout"
    if not configured(checkout):
        print("this server does not read from Otomo; nothing to publish")
        return
    lock = app / ".ci/deploy.lock"
    lock.parent.mkdir(parents=True, exist_ok=True)
    with open(lock, "a", encoding="utf-8") as handle:
        try:
            fcntl.flock(handle, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except OSError:
            raise PublishError("a deployment or another Apply is publishing right now; try again in a few minutes") from None
        publish(app, checkout)


def main(argv: list[str]) -> int:
    try:
        match argv:
            case ["publish", app, checkout, state]:
                if not configured(Path(checkout)):
                    print("this release does not read from Otomo; nothing to publish")
                    return 0
                result = publish(Path(app), Path(checkout))
                Path(state).write_text(json.dumps(result), encoding="utf-8")
            case ["revert", state]:
                text = Path(state).read_text(encoding="utf-8").strip()
                result = json.loads(text) if text else {}
                if result and result["current"] != result["previous"]:
                    head, _ = served()
                    if head != result["current"]:
                        raise PublishError(f"channel live moved on to release {head}; not touching it")
                    print(revert(result["previous"]))
            case ["dry-run", app, checkout]:
                with tempfile.TemporaryDirectory() as tmp:
                    stage(Path(app), Path(tmp))
                    print(publish_sh(Path(tmp), Path(checkout), "--dry-run"), end="")
            case ["install", checkout]:
                install(Path(checkout))
                print("installed the Apply publish helper")
            case ["uninstall"]:
                uninstall()
                print("removed the Apply publish helper")
            case ["apply"]:
                apply()
            case _:
                print(__doc__, file=sys.stderr)
                return 2
    except (PublishError, OSError) as error:
        print(f"ERROR: publishing to Otomo failed: {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
