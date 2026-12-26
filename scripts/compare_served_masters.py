#!/usr/bin/env python3
"""Compare the master tables two BootstrapApi servers serve.

Usage: compare_served_masters.py BASE_URL OTHER_URL

Fetches every /demo-master/<table> from both servers and compares the raw bytes and the x-app-master-hash version.
Table names come from the DemoSessionApi sources of this checkout; the version hash covers every table, so a table
the scan missed still shows up as a version difference. Exit code 0 = identical, 1 = different (or nothing was served).
"""
import pathlib
import re
import sys
import urllib.error
import urllib.request

API_DIR = pathlib.Path(__file__).resolve().parents[1] / "src" / "KickFlight.BootstrapApi"
HOST = "kickflight-api.grenge.jp"


def table_names():
    names = set()
    for source in API_DIR.glob("DemoSessionApi*.cs"):
        names.update(re.findall(r'_encryptedMasters\["(\w+)"\]', source.read_text(encoding="utf-8")))
        # tables registered by the (name, file) loop
        names.update(re.findall(r'\("(\w+)",\s*"masters_\w+\.json"\)', source.read_text(encoding="utf-8")))
    return sorted(names)


def fetch(base, name):
    request = urllib.request.Request(f"{base.rstrip('/')}/demo-master/{name}", headers={"Host": HOST})
    try:
        with urllib.request.urlopen(request, timeout=10) as response:
            return response.read(), response.headers.get("x-app-master-hash")
    except urllib.error.HTTPError as error:
        return None, error.headers.get("x-app-master-hash")


def main(argv):
    if len(argv) != 3:
        print(__doc__, file=sys.stderr)
        return 2
    differing, versions, served = [], [set(), set()], 0
    for name in table_names():
        bodies = []
        for side, base in enumerate(argv[1:]):
            body, version = fetch(base, name)
            bodies.append(body)
            versions[side].add(version)
        served += any(body is not None for body in bodies)
        if bodies[0] != bodies[1]:
            differing.append(f"{name} ({len(bodies[0] or b'')} -> {len(bodies[1] or b'')} bytes)")
    print(f"tables compared: {served}")
    if served == 0:
        print("error: neither server served a table", file=sys.stderr)
        return 1
    print(f"master version: {sorted(versions[0])} vs {sorted(versions[1])}")
    print(f"differing tables: {len(differing)}")
    for line in differing:
        print("  " + line)
    return 1 if differing or versions[0] != versions[1] else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
