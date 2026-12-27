#!/usr/bin/env python3
"""The picture of the "Disc Lv Up" window: ONE Android bundle per language.

The client opens InAppWindow once a player can level a disc up and loads
ui/localize/<language>/banner/inapp/repro_inapp_02 (ResourceUtil.GetInAppImagePath: the type as two digits, 2 = Disc).
That file was never among the preserved Octo objects, so the window opened with only its title. The PNG in
assets/generated/inapp is a replacement drawn by scripts/make-disc-level-up-guide.py from the game's own art. The
languages share it: its text is English, like the served translation. Android only.

    .local/assets-venv/bin/python scripts/build-inapp-bundles.py --regenerate-catalog
"""
from __future__ import annotations

import argparse
import hashlib
import importlib.util
import json
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
LANGUAGES = ["de", "en", "es", "fr", "ja", "ko", "pt", "zh"]
NAME = "repro_inapp_02"


def load_builder():
    spec = importlib.util.spec_from_file_location("koth_ui_bundle", ROOT / "scripts/build-koth-ui-bundle.py")
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def select(builder, language: str) -> None:
    folder = f"localize/{language}/banner/inapp"
    builder.ASSETS = [NAME]
    builder.LOGICAL_NAME = f"ui/{folder}/{NAME}.unity3d"
    builder.CONTAINER_DIR = f"assets/colorful/assetbundleresources/ui/{folder}"
    builder.ENTRY_ID = f"inapp-{language}-{NAME}"
    builder.PNG_DIR = ROOT / "assets/generated/inapp"
    builder.OUTPUT_DIR = ROOT / "content/resources/ui-inapp"
    builder.DESCRIPTION = "Disc level-up guide (replacement art); built by scripts/build-inapp-bundles.py"


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--dry-run", action="store_true", help="build and verify only; write nothing")
    parser.add_argument("--regenerate-catalog", action="store_true", help="also rebuild fixtures and catalog.json")
    args = parser.parse_args()
    builder = load_builder()
    before = json.loads(builder.TITLE_MINIMUM.read_text(encoding="utf-8-sig"))["revision"]
    for language in LANGUAGES:
        select(builder, language)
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
