#!/usr/bin/env python3
"""Offline check that a kf-otomo checkout defines every capsule the festival asks it for. Reads files only.

  check_festival_capsules.py <kf-otomo dir> [festival_settings.json]     (on the VPS: /opt/kf-otomo)

The six keys are the pool capsule.festival (economy.gacha) and the classes match.capsule.festival.1 to .5
(economy.rules). publish.sh publishes both files; a festival must not be turned on unless this passes.
"""
from __future__ import annotations

import json
import sys
from pathlib import Path

SETTINGS = Path(__file__).resolve().parents[2] / "config/festival_settings.json"
POOL = "capsule.festival"
CURRENCY = "capsule_festival"
SIZES = range(1, 6)


def problems(otomo: Path, settings: dict) -> list[str]:
    namespaces = otomo / "kf/tenant/namespaces"
    gacha = json.loads((namespaces / "economy.gacha.json").read_text(encoding="utf-8-sig"))
    rules = json.loads((namespaces / "economy.rules.json").read_text(encoding="utf-8-sig"))
    found = []

    pool = next((p for p in gacha["pools"] if p["id"] == POOL), None)
    if pool is None:
        found.append(f"economy.gacha has no pool {POOL}")
    else:
        if pool["cost"] != [{"amount": 1, "currency": CURRENCY}]:
            found.append(f"{POOL} must cost 1 {CURRENCY} per draw")
        discs = sorted(entry["item"] for entry in pool["entries"])
        featured = sorted(f"disc:{disc}" for disc in settings["featured_discs"])
        if discs != featured:
            found.append(f"{POOL} holds {discs}, the settings feature {featured}")

    if CURRENCY not in rules["currencies"]:
        found.append(f"economy.rules does not register the currency {CURRENCY}")
    listed = rules["entitlements"]["capsule"]["classes"]
    for size in SIZES:
        name = f"match.{POOL}.{size}"
        if rules["classes"].get(name) != [{"currency": CURRENCY, "amount": size}]:
            found.append(f"economy.rules class {name} must grant {size} {CURRENCY}")
        if name not in listed:
            found.append(f"{name} is not in entitlements.capsule.classes")

    for field in ("winner_discs", "other_discs"):
        if settings[field] not in SIZES:
            found.append(f"{field} is {settings[field]}; only {SIZES.start} to {SIZES.stop - 1} have a class")
    return found


def main(argv: list[str]) -> int:
    if len(argv) not in (1, 2):
        print(__doc__, file=sys.stderr)
        return 2
    try:
        settings = json.loads(Path(argv[1] if len(argv) == 2 else SETTINGS).read_text(encoding="utf-8-sig"))
        found = problems(Path(argv[0]), settings)
    except (OSError, ValueError, KeyError, TypeError) as error:
        found = [f"cannot read the documents: {type(error).__name__}: {error}"]
    for line in found:
        print(f"ERROR: {line}", file=sys.stderr)
    if not found:
        print(f"OK: {POOL} and match.{POOL}.1-5 are defined and match the festival settings")
    return 1 if found else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
