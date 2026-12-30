#!/usr/bin/env python3
"""The rule-help pages: ONE Android bundle per page and language, registered in the title catalog.

The client loads ui/localize/<language>/banner/battlerule/banner_battle_rule_<type>_<page>; no original of these was
ever preserved. The pages are composed by scripts/make-help-banner-art.py. Android only: the iOS catalog is a pinned
snapshot and is left alone.

    .local/assets-venv/bin/python scripts/build-help-banners.py --regenerate-catalog
"""
from __future__ import annotations

import argparse
import importlib.util
import json
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
OUTPUT_DIR = ROOT / "content/resources/ui-help-banners"


def load(name: str, filename: str):
    spec = importlib.util.spec_from_file_location(name, ROOT / "scripts" / filename)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def select(builder, png_dir: Path, language: str, name: str) -> None:
    folder = f"localize/{language}/banner/battlerule"
    builder.ASSETS = [name]
    builder.LOGICAL_NAME = f"ui/{folder}/{name}.unity3d"
    builder.CONTAINER_DIR = f"assets/colorful/assetbundleresources/ui/{folder}"
    builder.ENTRY_ID = f"help-{language}-{name}"
    builder.PNG_DIR = png_dir
    builder.OUTPUT_DIR = OUTPUT_DIR
    builder.DESCRIPTION = "Rule-help page (new art); built by scripts/build-help-banners.py"


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--assets-root", type=Path, default=ROOT.parent / "Kick-Flight-Assets")
    parser.add_argument("--dry-run", action="store_true", help="build and verify only; write nothing")
    parser.add_argument("--regenerate-catalog", action="store_true", help="also rebuild fixtures and catalog.json")
    args = parser.parse_args()

    art = load("help_banner_art", "make-help-banner-art.py")
    builder = load("koth_ui_bundle", "build-koth-ui-bundle.py")
    assets_root = args.assets_root.resolve()
    builder.DONOR = assets_root / "octo_sorted/3_unity_bundles" / builder.DONOR.name
    texts = json.loads(art.TEXTS.read_text(encoding="utf-8"))

    before = json.loads(builder.TITLE_MINIMUM.read_text(encoding="utf-8-sig"))["revision"]
    count = size = 0
    with tempfile.TemporaryDirectory() as folder:
        for language in art.LANGUAGES:
            png_dir = Path(folder) / language
            png_dir.mkdir()
            for key in art.pages(language):
                name = f"banner_battle_rule_{key}"
                art.render(key, language, texts).save(png_dir / f"{name}.png")
                select(builder, png_dir, language, name)
                sources = builder.load_sources()
                bundle = builder.make_bundle(sources)
                builder.verify(bundle, sources)
                count += 1
                size += len(bundle)
                if not args.dry_run:
                    builder.register(bundle)
    print(f"verified {count} page(s): {size // 1024} KB")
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
