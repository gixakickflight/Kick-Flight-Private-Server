#!/usr/bin/env python3
"""Refuse a VPS API deployment whose Otomo setup is incomplete or whose Otomo does not answer.

Run by scripts/deploy-vps-ci.sh before anything on the host is changed, so a failure leaves the running server as it
is. It names what is at fault and never prints a value.

Otomo is its own Compose stack on the host (kf/RUNBOOK.md in kf-otomo). Its services answer on the Docker network
"kf-otomo" only, so they are asked from a throwaway container on that network; the masters release is asked from the
host, on the loopback port the config service publishes, with the key the API will use.
"""

from __future__ import annotations

import argparse
import os
import pathlib
import subprocess
import sys
import urllib.error
import urllib.request

NETWORK = "kf-otomo"
SETTINGS = ("KF_OTOMO_TOKEN_SECRET", "KF_OTOMO_KEYS_DIR")
KEY_FILES = (
    "config_gameserver.key",
    "economy_gameserver.key",
    "session_matchmaker.key",
    "chat_adapter.key",
    "patch_gameserver.key",
)
# The addresses deploy/docker-compose.vps.yml gives the API.
SERVICES = (
    "otomo-gateway:8080",
    "otomo-config:8081",
    "otomo-economy:8081",
    "otomo-session:8081",
    "otomo-chat:8081",
    "otomo-patch:8081",
)
# Already on any host that runs otomo (its cache), and has BusyBox wget.
PROBE_IMAGE = "valkey/valkey:8-alpine"
BUNDLE_URL = "http://127.0.0.1:18093/internal/config/channels/live/bundle"


def read_env(path: pathlib.Path) -> dict[str, str]:
    values: dict[str, str] = {}
    for raw in path.read_text(encoding="utf-8").splitlines():
        line = raw.strip()
        if line.startswith("export "):
            line = line[7:].lstrip()
        if not line or line.startswith("#") or "=" not in line:
            continue
        key, value = line.split("=", 1)
        values[key.strip()] = value.strip().strip("\"'")
    return values


def docker(*args: str, timeout: float) -> tuple[int, str]:
    try:
        done = subprocess.run(("docker",) + args, capture_output=True, text=True, timeout=timeout, check=False,
                              stdin=subprocess.DEVNULL)
    except (OSError, subprocess.TimeoutExpired):
        return 1, ""
    return done.returncode, done.stdout


def silent_services(timeout: float) -> list[str] | None:
    """The services that do not answer HTTP on the network, or None when the probe itself could not run."""
    # Any status line means the service is there; which status it is depends on the path, not on its health.
    script = ('for u in "$@"; do wget -S -q -T 5 -O /dev/null "http://$u/" 2>&1 | grep -q "HTTP/" '
              '&& echo "up $u" || echo "down $u"; done')
    code, out = docker("run", "--rm", "--network", NETWORK, "--memory", "64m", "--memory-swap", "64m", "--entrypoint", "sh",
                       os.environ.get("KF_PREFLIGHT_PROBE_IMAGE", PROBE_IMAGE), "-c", script, "probe", *SERVICES,
                       timeout=timeout * len(SERVICES) + 30)
    if code != 0:
        return None
    answered = {line[3:] for line in out.splitlines() if line.startswith("up ")}
    return [service for service in SERVICES if service not in answered]


def status_of(url: str, token: str, timeout: float) -> int | None:
    """The HTTP status the URL answers, or None when nothing answers."""
    request = urllib.request.Request(url, headers={"Authorization": "Bearer " + token})
    try:
        with urllib.request.urlopen(request, timeout=timeout) as response:
            return response.status
    except urllib.error.HTTPError as error:
        return error.code
    except (urllib.error.URLError, OSError, ValueError):
        return None


def check(env: dict[str, str], timeout: float) -> list[str]:
    problems = [f"{name} is not set" for name in SETTINGS if not env.get(name)]

    keys: dict[str, str] = {}
    if env.get("KF_OTOMO_KEYS_DIR"):
        keys_dir = pathlib.Path(env["KF_OTOMO_KEYS_DIR"])
        if not keys_dir.is_absolute():
            problems.append("KF_OTOMO_KEYS_DIR must be an absolute path")
        else:
            for name in KEY_FILES:
                try:
                    value = (keys_dir / name).read_text(encoding="utf-8").strip()
                except (OSError, UnicodeDecodeError):
                    value = ""
                if value:
                    keys[name] = value
                else:
                    problems.append(f"key file {name} in KF_OTOMO_KEYS_DIR is missing, empty or unreadable")

    if docker("network", "inspect", NETWORK, timeout=timeout)[0] != 0:
        problems.append(f"the Docker network {NETWORK} does not exist")
    else:
        silent = silent_services(timeout)
        if silent is None:
            problems.append(f"the services on {NETWORK} could not be probed (image {PROBE_IMAGE})")
        else:
            problems.extend(f"{service} does not answer on the {NETWORK} network" for service in silent)

    if "config_gameserver.key" in keys:
        status = status_of(os.environ.get("KF_PREFLIGHT_BUNDLE_URL", BUNDLE_URL), keys["config_gameserver.key"],
                           timeout)
        if status != 200:
            answer = "no answer" if status is None else f"HTTP {status}"
            problems.append(f"the masters release of channel live is not served ({answer}): check otomo's config "
                            "service and config_gameserver.key")
    return problems


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--env-file", required=True, type=pathlib.Path)
    parser.add_argument("--timeout", type=float, default=10.0)
    args = parser.parse_args(argv)

    problems = check(read_env(args.env_file), args.timeout)
    if problems:
        print("Otomo preflight failed; nothing was changed and the running server stays up:", file=sys.stderr)
        for problem in problems:
            print(f"  - {problem}", file=sys.stderr)
        return 1
    print("Otomo preflight passed")
    return 0


if __name__ == "__main__":
    sys.exit(main())
