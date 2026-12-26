#!/usr/bin/env python3
"""King of the Hill out-of-battle art: ONE Android bundle per sprite.

The client's LoadManager.LoadSprite derives the bundle name from the path, so unlike the in-battle HUD
(scripts/build-koth-ui-bundle.py, whose helpers this reuses) every sprite needs its own bundle. All entries
share one catalog revision bump. The PNGs in assets/generated/koth-identity come from the user's final art;
rerun this script if they change. Android only.

    .local/assets-venv/bin/python scripts/build-koth-identity-bundles.py --regenerate-catalog
"""
from __future__ import annotations

import argparse
import hashlib
import importlib.util
import json
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]

# (folder under ui/, sprite name). Number 4 is only a path number; it is not a BattleRuleType.
SPRITES = [
    ("battlerule", "thumbnail_battle_rule_04"),  # mode logo
    ("koth", "koth_icon_result"), ("koth", "koth_icon_blocked"),                # white silhouette for the result screen
]


def load_builder():
    spec = importlib.util.spec_from_file_location("koth_ui_bundle", ROOT / "scripts/build-koth-ui-bundle.py")
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def select(builder, folder: str, name: str) -> None:
    builder.ASSETS = [name]
    builder.LOGICAL_NAME = f"ui/{folder}/{name}.unity3d"
    builder.CONTAINER_DIR = f"assets/colorful/assetbundleresources/ui/{folder}"
    builder.ENTRY_ID = f"koth-identity-{name}"
    builder.PNG_DIR = ROOT / "assets/generated/koth-identity"
    builder.OUTPUT_DIR = ROOT / "content/resources/ui-koth"
    builder.DESCRIPTION = "King-of-the-Hill mode art; built by scripts/build-koth-identity-bundles.py"


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--dry-run", action="store_true", help="build and verify only; write nothing")
    parser.add_argument("--regenerate-catalog", action="store_true", help="also rebuild fixtures and catalog.json")
    args = parser.parse_args()
    builder = load_builder()
    before = json.loads(builder.TITLE_MINIMUM.read_text(encoding="utf-8-sig"))["revision"]
    for folder, name in SPRITES:
        select(builder, folder, name)
        sources = builder.load_sources()
        bundle = builder.make_bundle(sources)
        builder.verify(bundle, sources)
        print(f"verified {builder.LOGICAL_NAME} md5={hashlib.md5(bundle).hexdigest()}")
        if not args.dry_run:
            builder.register(bundle)
    if args.dry_run:
        return

    manifest = json.loads(builder.TITLE_MINIMUM.read_text(encoding="utf-8-sig"))
    if manifest["revision"] > before + 1:  # register() bumps per entry; publish them as one revision
        manifest["revision"] = before + 1
        manifest["fromRevisions"] = [r for r in manifest["fromRevisions"] if r <= before + 1]
        text = json.dumps(manifest, ensure_ascii=False, indent=2) + "\n"
        builder.TITLE_MINIMUM.write_bytes(text.replace("\n", "\r\n").encode("utf-8"))
    print(f"revision {manifest['revision']}")
    if args.regenerate_catalog:
        builder.regenerate_catalog()


if __name__ == "__main__":
    main()
