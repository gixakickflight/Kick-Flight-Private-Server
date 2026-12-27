#!/usr/bin/env python3
"""Build the King-of-the-Hill UI sprite AssetBundle and register it in the title catalog.

One Android bundle (ui/koth/koth_ui.unity3d) holds one Sprite + one RGBA32 Texture2D
per name in ASSETS; the PNG sources live in assets/generated/koth-ui/. To add a sprite,
drop <name>.png there, append <name> to ASSETS and run:

    .local/assets-venv/bin/python scripts/build-koth-ui-bundle.py --regenerate-catalog

When the bundle bytes (or its catalog entry) change, the script bumps the manifest
revision and appends it to fromRevisions. --dry-run only builds and verifies.
See docs/re-notes/koth-5.md.
"""
from __future__ import annotations

import argparse
import base64
import copy
import hashlib
import importlib.util
import json
import re
import subprocess
import sys
import tempfile
from pathlib import Path

import UnityPy
from PIL import Image

ROOT = Path(__file__).resolve().parents[1]

# The one list to edit when the bundle grows.
ASSETS = [
    "koth_bar_frame",
    "koth_bar_fill",
    "koth_bar_edge",
    "koth_bar_contested",
    "koth_banner",
    "koth_icon_zone",
    "koth_icon_zone_bold",  # preferred zone icon
    "koth_icon_contested",
    "koth_icon_slow",
]

LOGICAL_NAME = "ui/koth/koth_ui.unity3d"
CONTAINER_DIR = "assets/colorful/assetbundleresources/ui/koth"
ENTRY_ID = "koth-ui-sprites"
PNG_DIR = ROOT / "assets/generated/koth-ui"
OUTPUT_DIR = ROOT / "content/resources/ui-koth"
TITLE_MINIMUM = ROOT / "config/resources/title-minimum.json"
BASE_FIXTURE = ROOT / "config/fixtures/resource-list-12345.json"
PIXELS_PER_UNIT = 100.0
DESCRIPTION = "King-of-the-Hill HUD sprites; built by scripts/build-koth-ui-bundle.py"

# Template: an original Android (Unity 2018.4.11f1) single-sprite UI bundle.
DONOR = (
    ROOT.parent
    / "Kick-Flight-Assets/octo_sorted/3_unity_bundles"
    / "41425373765375_aed8b0ebda9b0935a3521d8847b57adb.bundle"
)


def _load(name: str, filename: str):
    spec = importlib.util.spec_from_file_location(name, ROOT / "scripts" / filename)
    module = importlib.util.module_from_spec(spec)
    assert spec and spec.loader
    spec.loader.exec_module(module)
    return module


sys.path.insert(0, str(ROOT / "scripts"))
octo = _load("octo_bundle_helpers", "build-action-asset-bundles.py")
thumbs = _load("thumbnail_helpers", "build-kicker-skin-thumbnail-bundles.py")
weapon_aliases = _load("weapon_alias_name_helpers", "add_weapon_costume_aliases.py")


def stable_path_id(kind: str, name: str) -> int:
    digest = hashlib.sha256(f"{LOGICAL_NAME}|{kind}|{name}".encode()).digest()
    return int.from_bytes(digest[:8], "big", signed=True)


def load_sources() -> dict[str, Image.Image]:
    sources = {}
    for name in ASSETS:
        image = Image.open(PNG_DIR / f"{name}.png")
        if image.mode != "RGBA":
            raise SystemExit(f"{name}.png must be RGBA, found {image.mode}")
        sources[name] = image
    if len(sources) != len(ASSETS):
        raise SystemExit("ASSETS contains duplicate names")
    return sources


def clone(assets_file, template, path_id: int):
    if path_id in assets_file.objects:
        raise SystemExit(f"Path id collision: {path_id}")
    obj = copy.copy(template)
    obj.path_id = path_id
    assets_file.objects[path_id] = obj
    return obj


def make_bundle(sources: dict[str, Image.Image]) -> bytes:
    env = UnityPy.load(octo.octo_to_unityfs(DONOR.read_bytes()))
    objects = {obj.type.name: obj for obj in env.objects}
    texture_template, sprite_template = objects["Texture2D"], objects["Sprite"]
    bundle_obj = objects["AssetBundle"]
    assets_file = bundle_obj.assets_file

    preload, container = [], []
    for name, image in sources.items():
        width, height = image.size
        texture_id, sprite_id = stable_path_id("Texture2D", name), stable_path_id("Sprite", name)

        texture_obj = clone(assets_file, texture_template, texture_id)
        texture = texture_obj.read()
        texture.m_Name = name
        texture.m_TextureFormat = 4  # RGBA32: lossless
        texture.m_MipCount = 1
        texture.m_CompleteImageSize = width * height * 4
        texture.m_StreamData.path = ""
        texture.m_StreamData.offset = 0
        texture.m_StreamData.size = 0
        texture.image = image
        texture.save()

        sprite_obj = clone(assets_file, sprite_template, sprite_id)
        sprite = sprite_obj.read()
        sprite.m_Name = name
        sprite.m_Rect.width, sprite.m_Rect.height = float(width), float(height)
        sprite.m_PixelsToUnits = PIXELS_PER_UNIT
        sprite.m_Pivot.x = sprite.m_Pivot.y = 0.5
        sprite.m_RD.texture.m_PathID = texture_id
        sprite.m_RD.uvTransform.x = sprite.m_RD.uvTransform.z = PIXELS_PER_UNIT
        sprite.m_RD.uvTransform.y = width / 2
        sprite.m_RD.uvTransform.w = height / 2
        thumbs.set_full_quad(sprite)
        # Donor's outline polygon and render-data key must not be inherited.
        # (Edit the object only: UnityPy's read_typetree ignores saved changes.)
        sprite.m_PhysicsShape = []
        key = hashlib.md5(f"{LOGICAL_NAME}|{name}".encode()).digest()
        guid = sprite.m_RenderDataKey[0]
        for i in range(4):
            setattr(guid, f"data_{i}_", int.from_bytes(key[i * 4 : i * 4 + 4], "big"))
        sprite.save()

        start = len(preload)
        preload += [{"m_FileID": 0, "m_PathID": texture_id}, {"m_FileID": 0, "m_PathID": sprite_id}]
        for path_id in (texture_id, sprite_id):
            info = {"preloadIndex": start, "preloadSize": 2, "asset": {"m_FileID": 0, "m_PathID": path_id}}
            container.append((f"{CONTAINER_DIR}/{name}.png", info))

    del assets_file.objects[texture_template.path_id]
    del assets_file.objects[sprite_template.path_id]

    tree = bundle_obj.read_typetree()
    tree["m_Name"] = tree["m_AssetBundleName"] = LOGICAL_NAME
    tree["m_PreloadTable"] = preload
    tree["m_Container"] = sorted(container, key=lambda item: item[0])
    tree["m_Dependencies"] = []
    bundle_obj.save_typetree(tree)

    (header_prefix, info_hash), _blocks, nodes, raw = octo.parse_unityfs(env.file.save(packer="lz4"))
    files = [(node[3], raw[node[0] : node[0] + node[1]]) for node in nodes]
    old_cab, payload = next(item for item in files if not item[0].endswith(".resS"))
    new_cab = "CAB-" + hashlib.md5(f"kickflight generated {LOGICAL_NAME}".encode()).hexdigest()
    # All texture data is inline, so the donor's .resS node is dropped.
    payload = payload.replace(old_cab.encode(), new_cab.encode())
    return octo.unityfs_to_octo(octo.build_unityfs(header_prefix, info_hash, [new_cab], [payload]))


def verify(data: bytes, sources: dict[str, Image.Image]) -> None:
    env = UnityPy.load(octo.octo_to_unityfs(data))
    by_type: dict[str, dict] = {"Texture2D": {}, "Sprite": {}, "AssetBundle": {}}
    for obj in env.objects:
        by_type[obj.type.name][obj.path_id] = obj.read()
        assert not obj.assets_file.externals, "external file references"
    assert len(by_type["AssetBundle"]) == 1
    assert len(by_type["Texture2D"]) == len(by_type["Sprite"]) == len(sources)
    sprites = {sprite.m_Name: sprite for sprite in by_type["Sprite"].values()}
    assert set(sprites) == set(sources)
    for name, source in sources.items():
        sprite = sprites[name]
        texture = by_type["Texture2D"][sprite.m_RD.texture.m_PathID]
        assert texture.m_Name == name and texture.m_TextureFormat == 4 and texture.m_MipCount == 1
        assert not texture.m_StreamData.path and texture.m_StreamData.size == 0
        assert (sprite.m_Rect.width, sprite.m_Rect.height) == source.size
        assert (sprite.m_Pivot.x, sprite.m_Pivot.y, sprite.m_PixelsToUnits) == (0.5, 0.5, PIXELS_PER_UNIT)
        assert sprite.m_RD.alphaTexture.m_PathID == 0 and sprite.m_SpriteAtlas.m_PathID == 0
        assert texture.image.convert("RGBA").tobytes() == source.tobytes(), f"texture pixels differ: {name}"
        assert sprite.image.convert("RGBA").size == source.size
    bundle = next(iter(by_type["AssetBundle"].values()))
    assert bundle.m_Name == LOGICAL_NAME and not bundle.m_Dependencies
    known = set(by_type["Texture2D"]) | set(by_type["Sprite"])
    assert {ptr.m_PathID for ptr in bundle.m_PreloadTable} == known
    assert {path for path, _ in bundle.m_Container} == {f"{CONTAINER_DIR}/{name}.png" for name in sources}


def register(bundle: bytes) -> int:
    """Upsert the manifest entry and write the bundle. Returns the manifest revision."""
    manifest = json.loads(TITLE_MINIMUM.read_text(encoding="utf-8-sig"))
    entries = manifest["entries"]
    old = next((entry for entry in entries if entry["id"] == ENTRY_ID), None)
    if old:
        octo_id, object_name = old["octoId"], old["objectName"]
    else:
        if any(LOGICAL_NAME in entry["names"] for entry in entries):
            raise SystemExit(f"{LOGICAL_NAME} already belongs to another entry")
        # The catalog builder numbers alias rows from max(primary id)+1, so an id
        # above the current maximum would renumber them all. Use a free id below it.
        used = {int(entry["octoId"]) for entry in entries}
        octo_id = next(i for i in range(max(used) - 1, 0, -1) if i not in used)
        object_name = weapon_aliases._base62_digest(LOGICAL_NAME, {entry["objectName"] for entry in entries})
    prefix = ("A" + object_name).encode("ascii").hex().upper()
    path = OUTPUT_DIR / f"{prefix}_{hashlib.md5(bundle).hexdigest()}.bundle"
    entry = {
        "id": ENTRY_ID,
        "kind": "assetBundle",
        "octoId": octo_id,
        "names": [LOGICAL_NAME],
        "objectName": object_name,
        "sourcePath": path.relative_to(ROOT).as_posix(),
        "logicalName": f"Unity AssetBundle {LOGICAL_NAME}",
        "description": DESCRIPTION,
    }
    OUTPUT_DIR.mkdir(parents=True, exist_ok=True)
    for stale in OUTPUT_DIR.glob(f"{prefix}_*.bundle"):
        if stale != path:
            stale.unlink()
    path.write_bytes(bundle)
    if entry != old:
        if old:
            entries[entries.index(old)] = entry
        else:
            entries.append(entry)
        manifest["revision"] += 1
        manifest["fromRevisions"].append(manifest["revision"])
        text = json.dumps(manifest, ensure_ascii=False, indent=2) + "\n"
        TITLE_MINIMUM.write_bytes(text.replace("\n", "\r\n").encode("utf-8"))
    print(f"{path.relative_to(ROOT)} octoId={octo_id} objectName={object_name} bytes={len(bundle)}")
    return manifest["revision"]


def regenerate_catalog() -> None:
    # The catalog builder reruns other bundle generators when given the default
    # manifest path, which would repoint the committed fenix title logos to .local.
    # A copy of the manifest skips that step (their .local outputs must already exist).
    fixture = json.loads(BASE_FIXTURE.read_text(encoding="utf-8"))
    url = re.findall(rb"(https?://[^\x00-\x20]+?)/cdn/\{o\}", base64.b64decode(fixture["bodyBase64"]))[-1]
    with tempfile.TemporaryDirectory() as folder:
        definition = Path(folder) / "title-minimum.json"
        definition.write_bytes(TITLE_MINIMUM.read_bytes())
        subprocess.run(
            [sys.executable, str(ROOT / "scripts/build-title-resource-catalog.py"),
             "--definition", str(definition), "--server-base-url", url.decode()],
            cwd=ROOT, check=True, stdout=subprocess.DEVNULL,
        )


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--dry-run", action="store_true", help="build and verify only; write nothing")
    parser.add_argument("--regenerate-catalog", action="store_true", help="also rebuild fixtures and catalog.json")
    args = parser.parse_args()
    sources = load_sources()
    bundle = make_bundle(sources)
    verify(bundle, sources)
    print(f"verified {len(sources)} sprites, pixel-exact; md5={hashlib.md5(bundle).hexdigest()}")
    if args.dry_run:
        return
    print(f"revision {register(bundle)}")
    if args.regenerate_catalog:
        regenerate_catalog()


if __name__ == "__main__":
    main()
