#!/usr/bin/env python3
"""Build the English replacements for the Chinese chat stamps (stickers, text reactions, tab icon).

Each mapped stamp gets one bundle per client language under ``content/resources/english-stamps/``
(committed, because the deploy never runs generators and never ships ``.local/``). A bundle is the zh
donor with two changes: the ASTC payload of its texture, and its sprite mesh. The original sprite is a
tight mesh cut to the outline of the Chinese art, which would clip different art, so it becomes a
full-rect quad. Name, path IDs, size, format, pivot and pixels-per-unit are kept. The result is then
rebranded per language by ``build-localize-bundles.py`` and referenced from ``title-minimum.json``.

    python scripts/build-english-stamp-bundles.py --import-art "<first delivery>" "<second delivery>"
    python scripts/build-english-stamp-bundles.py          # build bundles, repoint title-minimum.json
    python scripts/build-english-stamp-bundles.py --check

After building, bump ``revision``/``fromRevisions`` and run ``build-title-resource-catalog.py``.
Android only: the iOS catalog serves its own immutable snapshot. Requires UnityPy 1.25.3.
"""

from __future__ import annotations

import argparse
import hashlib
import importlib.util
import json
import struct
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
CONTENT_DIR = "content/resources/english-stamps"
ART_DIR = ROOT / CONTENT_DIR / "art"
ASTC_RGBA_6X6 = 56
MARGIN = 2

# Slot of the icon on the "text stamps" tab of the picker (the Thanks Buddy banner in miniature).
TAB_ICON = "tab/thumbnail_text"

# stamp id (or TAB_ICON) -> source art, relative to the --import-art directory. Matched by comparing the images.
MAPPING = {
    6051001: "Reacciones_EN/Thanks_Buddy4.png",
    6051002: "Reacciones_EN/Good_Teamwork.png",
    6051003: "Reacciones_EN/Nice_Play_everyone.png",
    6051004: "Reacciones_EN/I messed up, sorry.png",
    6051006: "Reacciones_EN/Great_Work!.png",
    TAB_ICON: "Reacciones_EN/Thanks_Buddy4.png",
    # second delivery: reactions numbered 1-9 in slot order, stickers named per character
    **{
        number: f"Reacciones_EN/{index}.png"
        for index, number in enumerate(
            (6051005, 6051007, 6051008, 6051009, 6051010, 6051011, 6051013, 6051014, 6051015), start=1
        )
    },
    **{
        number: f"Stickers EN/{name}.png"
        for number, name in {
            6052005: "Tsubame_!",
            6052006: "Tsubame_2",
            6052009: "Coco_1",
            6052019: "Owlbert_1",
            6052020: "Owlber_2",
            6052043: "Tsubame_3",
            6052045: "Coco_2",
            6052047: "Owlbert_3",
            6052052: "Yuyan_1",
            6052053: "Diatrius_1",
            6052059: "Hitagi_1",
        }.items()
    },
    **{
        number: f"EN/{name}.png"
        for number, name in {
            6052001: "Tsubame_Simswit",
            6052002: "Ruriha_Swimswit",
            6052003: "Coco_Simswit",
            6052004: "Yuyan_Bathswim",
            6052007: "Ruriha_Al_Right",
            6052008: "Ruriha_I_Lost",
            6052010: "Coco_Sorry",
            6052011: "Pitophy_Purrfect",
            6052012: "Pitophy_MEOOOOJ",
            6052013: "Anna_You_Go_Gurl",
            6052015: "BB_Who's_Da_Man",
            6052016: "Hitagi_Jujuju",
            6052017: "Kite_Told_Ya",
            6052018: "Kite_Training_Time",
            6052021: "Hawk_That's_The_Ticket",
            6052022: "Gren_Next_Time",
            6052023: "Yuyan_Got_em",
            6052024: "Yuyan_Is_Not_over_yet",
            6052025: "Kite_Nature",
            6052026: "Gren_Fire",
            6052028: "Pitophy_Sardina",
            6052029: "Anna_Good_Sweat",
            6052030: "Anna_They_Got_us",
            6052031: "Jay_The_MVP_Is_Me",
            6052032: "Jay_God_damn",
            6052033: "Diatrius_You_Have_My_Thanks",
            6052034: "Diatrius_Next_One's_Mine",
            6052035: "BB_Wavy",
            6052036: "BB_Bad",
            6052037: "Hitagi_Thank_You",
            6052038: "Hitagi_Grrrr",
            6052039: "Owlber_Dont_Like_Blood",
            6052040: "Anna_Arrested_By_Magic",
            6052041: "Yuyan_Hop_Hop",
            6052042: "Diatrius_Momia_Translated",
            6052044: "Ruriha_Photo_Time",
            6052046: "Kite_My_Training_Paid_off",
            6052048: "Pitophy_Meoooow",
            6052049: "Gren_What_More_Must_I_Lose",
            6052050: "Anna_You_Can't_Escape_Me",
            6052051: "Jay_Perfect_Victory",
            6052054: "BB_Sorry",
            6052055: "Hitagi_Mewnie",
            6052057: "Jay_Brrrr",
            6052060: "Tsubame_Christmas",
            6052061: "Ruriha_Christmas",
            6052062: "Coco_Christmas",
            6052063: "Pitophy_Snowman",
        }.items()
    },
}


def _load(name: str, file_name: str):
    spec = importlib.util.spec_from_file_location(name, ROOT / "scripts" / file_name)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


LOCALIZE = _load("kf_localize", "build-localize-bundles.py")
CODEC = LOCALIZE._load_bundle_codec()


def zh_name(slot: int | str) -> str:
    stem = slot if slot == TAB_ICON else f"thumbnail_stamp_{slot}"
    return f"ui/localize/zh/stamp/{stem}.unity3d"


def art_path(slot: int | str) -> Path:
    return ART_DIR / f"{str(slot).replace('/', '_')}.png"


def donor_bytes(document: dict, stamp_id: int) -> bytes:
    matches = [e for e in LOCALIZE.source_entries(document) if zh_name(stamp_id) in e["names"]]
    if len(matches) != 1:
        raise ValueError(f"stamp {stamp_id}: expected one zh capture, found {len(matches)}")
    return (ROOT / matches[0]["sourcePath"]).read_bytes()


def fit_art(source: Path, size: tuple[int, int]):
    """Trim transparent padding and fit inside the slot, keeping aspect ratio, centered."""
    from PIL import Image

    image = Image.open(source).convert("RGBA")
    box = image.getchannel("A").point(lambda a: 255 if a > 16 else 0).getbbox()
    image = image.crop(box)
    scale = min((size[0] - 2 * MARGIN) / image.width, (size[1] - 2 * MARGIN) / image.height)
    image = image.resize((round(image.width * scale), round(image.height * scale)), Image.LANCZOS)
    canvas = Image.new("RGBA", size, (0, 0, 0, 0))
    canvas.paste(image, ((size[0] - image.width) // 2, (size[1] - image.height) // 2))
    return canvas


def import_art(document: dict, source_dirs: list[Path]) -> None:
    UnityPy = LOCALIZE._load_unitypy()
    ART_DIR.mkdir(parents=True, exist_ok=True)
    for stamp_id, relative in sorted(MAPPING.items(), key=str):
        env = UnityPy.load(CODEC.octo_to_unityfs(donor_bytes(document, stamp_id)))
        texture = next(o.read() for o in env.objects if o.type.name == "Texture2D")
        source = next((d / relative for d in source_dirs if (d / relative).is_file()), None)
        if source is None:
            raise FileNotFoundError(f"{stamp_id}: {relative} not found under {[str(d) for d in source_dirs]}")
        fit_art(source, (texture.m_Width, texture.m_Height)).save(
            art_path(stamp_id), optimize=True
        )


def full_rect_sprite(tree: dict) -> None:
    width, height = tree["m_Rect"]["width"], tree["m_Rect"]["height"]
    units = tree["m_PixelsToUnits"]
    x, y = width / 2 / units, height / 2 / units
    positions = (-x, y, 0, x, y, 0, -x, -y, 0, x, -y, 0)
    uvs = (0, 1, 1, 1, 0, 0, 1, 0)
    data = tree["m_RD"]
    vertices = data["m_VertexData"]
    layout = [(c["stream"], c["offset"], c["format"], c["dimension"]) for c in vertices["m_Channels"]]
    if [c for c in layout if c[3]] != [(0, 0, 0, 3), (1, 0, 0, 2)]:
        raise ValueError(f"{tree['m_Name']}: unexpected sprite vertex layout {layout}")
    packed = struct.pack("<12f", *positions) + struct.pack("<8f", *uvs)
    vertices["m_VertexCount"] = 4
    vertices["m_DataSize"] = type(vertices["m_DataSize"])(packed)
    data["m_IndexBuffer"] = type(data["m_IndexBuffer"])(struct.pack("<6H", 0, 1, 2, 2, 1, 3))
    (submesh,) = data["m_SubMeshes"]
    submesh.update(firstByte=0, indexCount=6, baseVertex=0, firstVertex=0, vertexCount=4)
    data["textureRect"] = {"x": 0.0, "y": 0.0, "width": width, "height": height}
    data["textureRectOffset"] = {"x": 0.0, "y": 0.0}
    data["uvTransform"] = {"x": units, "y": width / 2, "z": units, "w": height / 2}


def build_donor(source_oct: bytes, stamp_id: int) -> bytes:
    """Return the zh donor (Octo bytes) carrying the English art; same CAB and names as the original."""
    from PIL import Image
    from UnityPy.enums import TextureFormat
    from UnityPy.export.Texture2DConverter import image_to_texture2d

    UnityPy = LOCALIZE._load_unitypy()
    unityfs = CODEC.octo_to_unityfs(source_oct)
    (header_prefix, info_hash), _blocks, nodes, raw = CODEC.parse_unityfs(unityfs)
    env = UnityPy.load(unityfs)
    (texture_obj,) = [o for o in env.objects if o.type.name == "Texture2D"]
    (sprite_obj,) = [o for o in env.objects if o.type.name == "Sprite"]
    texture = texture_obj.read()
    art = Image.open(art_path(stamp_id)).convert("RGBA")
    if art.size != (texture.m_Width, texture.m_Height):
        raise ValueError(f"{stamp_id}: art is {art.size}, slot is {(texture.m_Width, texture.m_Height)}")
    if int(texture.m_TextureFormat) != ASTC_RGBA_6X6 or texture.m_MipCount != 1:
        raise ValueError(f"{stamp_id}: unexpected texture format or mip count")
    encoded, _format = image_to_texture2d(art, TextureFormat(ASTC_RGBA_6X6))
    stream = texture.m_StreamData
    if stream.offset != 0 or len(encoded) != stream.size:
        raise ValueError(f"{stamp_id}: encoded size {len(encoded)} does not match stream {stream.size}")

    tree = sprite_obj.read_typetree()
    full_rect_sprite(tree)
    sprite_obj.save_typetree(tree)
    serialized = texture_obj.assets_file.save()

    paths, payloads = [], []
    for node in nodes:
        data = raw[node[0]:node[0] + node[1]]
        if node[2] & 4:
            data = serialized
        elif node[3].endswith(".resS"):
            if len(data) != len(encoded):
                raise ValueError(f"{stamp_id}: .resS holds more than the texture")
            data = bytes(encoded)
        paths.append(node[3])
        payloads.append(data)
    return CODEC.unityfs_to_octo(CODEC.build_unityfs(header_prefix, info_hash, paths, payloads))


def entries_by_name(document: dict) -> dict:
    return {
        e["names"][0]: e for e in document["entries"] if e.get("id", "").startswith(LOCALIZE.ENTRY_ID_PREFIX)
    }


def build(document: dict) -> int:
    entries = entries_by_name(document)
    output_dir = ROOT / CONTENT_DIR
    output_dir.mkdir(parents=True, exist_ok=True)
    written = set()
    for stamp_id in sorted(MAPPING, key=str):
        source_oct = donor_bytes(document, stamp_id)
        source_info = LOCALIZE._load_source_info(source_oct)
        donor = build_donor(source_oct, stamp_id)
        for lang in LOCALIZE.LANG_CODES:
            logical = LOCALIZE._replace_language(zh_name(stamp_id), lang)
            entry = entries[logical]
            data, _report = LOCALIZE.clone_localize_bundle(donor, zh_name(stamp_id), logical, lang, source_info)
            file_name = (
                f"{('A' + entry['objectName']).encode('ascii').hex().upper()}_{hashlib.md5(data).hexdigest()}.bundle"
            )
            (output_dir / file_name).write_bytes(data)
            written.add(file_name)
            entry["sourcePath"] = f"{CONTENT_DIR}/{file_name}"
            entry["description"] = (
                f"English {lang} stamp art on the {zh_name(stamp_id)} slot; "
                "built by scripts/build-english-stamp-bundles.py"
            )
    for stale in output_dir.glob("*.bundle"):
        if stale.name not in written:
            stale.unlink()
    LOCALIZE.TITLE_PATH.write_bytes((json.dumps(document, indent=2, ensure_ascii=False) + "\n").encode("utf-8"))
    return len(written)


def check(document: dict) -> int:
    """Reopen every committed bundle and compare what it decodes to against the stored art."""
    from PIL import Image, ImageChops, ImageStat

    UnityPy = LOCALIZE._load_unitypy()
    entries = entries_by_name(document)
    count = 0
    for stamp_id in sorted(MAPPING, key=str):
        art = Image.open(art_path(stamp_id)).convert("RGBA")
        for lang in LOCALIZE.LANG_CODES:
            logical = LOCALIZE._replace_language(zh_name(stamp_id), lang)
            path = ROOT / entries[logical]["sourcePath"]
            if not entries[logical]["sourcePath"].startswith(CONTENT_DIR):
                raise ValueError(f"{logical}: not pointing at the English bundle")
            env = UnityPy.load(CODEC.octo_to_unityfs(path.read_bytes()))
            texture = next(o.read() for o in env.objects if o.type.name == "Texture2D")
            sprite = next(o for o in env.objects if o.type.name == "Sprite").read_typetree()
            difference = ImageChops.difference(
                texture.image.convert("RGBA").convert("RGBa").convert("RGBA"),
                art.convert("RGBa").convert("RGBA"),
            )
            if max(ImageStat.Stat(difference).mean) > 8:  # ASTC 6x6 loss peaks near 7 on busy art (6052043)
                raise ValueError(f"{logical}: decoded texture differs from the stored art")
            if sprite["m_RD"]["m_VertexData"]["m_VertexCount"] != 4 or texture.m_Name != sprite["m_Name"]:
                raise ValueError(f"{logical}: unexpected sprite")
            count += 1
    return count


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--import-art", type=Path, nargs="+", help="refit the source art into the stored per-slot PNGs")
    mode.add_argument("--check", action="store_true")
    args = parser.parse_args()
    document = json.loads(LOCALIZE.TITLE_PATH.read_text(encoding="utf-8-sig"))
    if args.import_art:
        import_art(document, args.import_art)
        print(f"imported {len(MAPPING)} images into {CONTENT_DIR}/art")
    elif args.check:
        print(f"english stamp check passed: {check(document)} bundles for {len(MAPPING)} slots")
    else:
        print(f"built {build(document)} bundles for {len(MAPPING)} slots")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
