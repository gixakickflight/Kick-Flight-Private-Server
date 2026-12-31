#!/usr/bin/env python3
"""The festival's pictures: ONE Android bundle per picture and language.

The client loads ui/localize/<language>/banner/festival/<battle rule id>/thumbnail_* (ResourceUtil.GetBannerFestival*).
The original art was never among the preserved Octo objects; the PNGs in assets/generated/festival are new, drawn by
scripts/make-festival-art.py, English in that folder and the other languages in a folder per language. Android only.

    .local/assets-venv/bin/python scripts/build-festival-bundles.py --regenerate-catalog
"""
from __future__ import annotations

import argparse
import importlib.util
import json
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
RULE_ID = 6  # FestivalEvent.RuleId
PNG_DIR = ROOT / "assets/generated/festival"


def load_builder():
    spec = importlib.util.spec_from_file_location("koth_ui_bundle", ROOT / "scripts/build-koth-ui-bundle.py")
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def picture_dir(language: str) -> Path:
    return PNG_DIR if language == "en" else PNG_DIR / language


def select(builder, language: str, name: str) -> None:
    folder = f"localize/{language}/banner/festival/{RULE_ID}"
    builder.ASSETS = [name]
    builder.LOGICAL_NAME = f"ui/{folder}/{name}.unity3d"
    builder.CONTAINER_DIR = f"assets/colorful/assetbundleresources/ui/{folder}"
    builder.ENTRY_ID = f"festival-{language}-{RULE_ID}-{name}"
    builder.PNG_DIR = picture_dir(language)
    builder.OUTPUT_DIR = ROOT / "content/resources/ui-festival"
    builder.DESCRIPTION = "Festival picture (new art); built by scripts/build-festival-bundles.py"


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--languages", default="en,ja,es,pt,zh", help="comma separated; the client asks only for its own language")
    parser.add_argument("--dry-run", action="store_true", help="build and verify only; write nothing")
    parser.add_argument("--regenerate-catalog", action="store_true", help="also rebuild fixtures and catalog.json")
    args = parser.parse_args()
    names = sorted(path.stem for path in PNG_DIR.glob("*.png"))
    if not names:
        raise SystemExit(f"no pictures in {PNG_DIR}")
    for language in args.languages.split(","):
        missing = [name for name in names if not (picture_dir(language) / f"{name}.png").is_file()]
        if missing:
            raise SystemExit(f"{language}: no picture for {', '.join(missing)}")
    builder = load_builder()
    before = json.loads(builder.TITLE_MINIMUM.read_text(encoding="utf-8-sig"))["revision"]
    size = 0
    for language in args.languages.split(","):
        for name in names:
            select(builder, language, name)
            sources = builder.load_sources()
            bundle = builder.make_bundle(sources)
            builder.verify(bundle, sources)
            size += len(bundle)
            if not args.dry_run:
                builder.register(bundle)
    print(f"verified {len(names)} picture(s) for {args.languages}: {size // 1024} KB")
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
