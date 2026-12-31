#!/usr/bin/env python3
"""Shop > Exchange: draw the Jet Coin instead of the Kick Point / disc fragment on the row and in the confirmation.

Usage: patch-shop-exchange-icon.py <decoded-apk-dir>   (needs UnityPy; docs/re-notes/exchange-shop-currency.md)

Both prefabs are in assets/bin/Data/data.unity3d.
- Row: ShopExchangeCell/Base/Button/LayoutGroup/Icon (sharedassets3.assets). icon_kp_small (resources.assets 859, 53x46)
  -> thumbnail_jet_coin_small (755, square, same atlas), height 46 -> 53 so the coin is not squashed. Nothing else draws
  this prefab.
- Confirmation: ExchangeConfirmWindow (resources.assets), which the disc-fragment exchange opens too. With the
  SHOP_CURRENCY il2cpp patches it shows _costKpIcons for cost type 303 only and _costIcons for everything else, so the
  _costIcons images go from thumbnail_disc_fragment_small (794) to the Jet Coin and the two KpIcon images take the
  fragment (square too, hence the same 53 height).

icon_patched() is stdlib only: validate-apk-artifact.py runs where UnityPy is not installed.
"""
from __future__ import annotations

import io
import lzma
import struct
import sys
from pathlib import Path

DATA_PATH = "assets/bin/Data/data.unity3d"
KP, JET_COIN, FRAGMENT = 859, 755, 794  # sprites in resources.assets
OLD_SIZE, NEW_SIZE = (53.0, 46.0), (53.0, 53.0)


# (assets file, Image path id): (original bytes, patched bytes). The sprite is the only difference.
OLD_IMAGE = bytes.fromhex(
    "000000000a020000000000000100000001000000" "5d000000000000000000000000000000000000000000000000"
    "00803f0000803f0000803f0000803f0000000000000000030000005b03000000000000000000000000000001000000"
    "040000000000803f010000000000000000000000")
NEW_IMAGE = OLD_IMAGE[:72] + struct.pack("<q", JET_COIN) + OLD_IMAGE[80:]


def _window_image(game_object: int, sprite: int) -> bytes:
    """Same Image layout as the row's: m_GameObject at +4, m_Sprite PPtr at +68 (fileID 0: the sprites are in its file)."""
    return OLD_IMAGE[:4] + struct.pack("<q", game_object) + OLD_IMAGE[12:68] + struct.pack("<iq", 0, sprite) + OLD_IMAGE[80:]


IMAGES = {
    ("sharedassets3.assets", 2323): (OLD_IMAGE, NEW_IMAGE),
    # _costIcons
    ("resources.assets", 29765): (_window_image(4286, FRAGMENT), _window_image(4286, JET_COIN)),
    ("resources.assets", 25000): (_window_image(4602, FRAGMENT), _window_image(4602, JET_COIN)),
    # _costKpIcons
    ("resources.assets", 27175): (_window_image(7830, KP), _window_image(7830, FRAGMENT)),
    ("resources.assets", 28625): (_window_image(4901, KP), _window_image(4901, FRAGMENT)),
}
# RectTransforms that hold a KP-shaped sprite slot: the row icon and the two KpIcons of the confirmation.
RECTS = (("sharedassets3.assets", 1677), ("resources.assets", 19996), ("resources.assets", 18763))


def _lz4_block(src: bytes, size: int) -> bytes:
    out = bytearray()
    i, n = 0, len(src)
    while i < n:
        token = src[i]
        i += 1
        length = token >> 4
        if length == 15:
            while True:
                byte = src[i]
                i += 1
                length += byte
                if byte != 255:
                    break
        out += src[i:i + length]
        i += length
        if i >= n:
            break
        offset = src[i] | src[i + 1] << 8
        i += 2
        length = token & 15
        if length == 15:
            while True:
                byte = src[i]
                i += 1
                length += byte
                if byte != 255:
                    break
        length += 4
        start = len(out) - offset
        if offset == 0 or start < 0:
            raise ValueError("bad LZ4 match offset")
        if offset >= length:
            out += out[start:start + length]
        else:
            out += (out[start:] * (length // offset + 1))[:length]
    if len(out) != size:
        raise ValueError(f"LZ4 block decoded to {len(out)} bytes, expected {size}")
    return bytes(out)


def _decompress(data: bytes, size: int, kind: int) -> bytes:
    if kind == 0:
        return data
    if kind == 1:
        props = data[0]
        filters = [{"id": lzma.FILTER_LZMA1, "lc": props % 9, "lp": props // 9 % 5, "pb": props // 45,
                    "dict_size": struct.unpack_from("<I", data, 1)[0]}]
        return lzma.LZMADecompressor(lzma.FORMAT_RAW, filters=filters).decompress(data[5:], size)
    if kind in (2, 3):
        return _lz4_block(data, size)
    raise ValueError(f"unknown UnityFS compression {kind}")


def unityfs_payload(bundle: bytes) -> bytes:
    """Uncompressed data of a UnityFS bundle (all nodes concatenated)."""
    f = io.BytesIO(bundle)

    def cstr() -> bytes:
        out = bytearray()
        while (char := f.read(1)) not in (b"\0", b""):
            out += char
        return bytes(out)

    if cstr() != b"UnityFS":
        raise ValueError("not a UnityFS bundle")
    version, = struct.unpack(">I", f.read(4))
    cstr()
    cstr()
    _size, packed, unpacked, flags = struct.unpack(">qIII", f.read(20))
    if version >= 7:
        f.seek((f.tell() + 15) & ~15)
    if flags & 0x80:  # block table at the end of the file
        here = f.tell()
        table = bundle[-packed:]
        f.seek(here)
    else:
        table = f.read(packed)
    if flags & 0x200:
        f.seek((f.tell() + 15) & ~15)
    table = _decompress(table, unpacked, flags & 0x3F)
    count, = struct.unpack_from(">I", table, 16)
    out = []
    for k in range(count):
        size, compressed, block_flags = struct.unpack_from(">IIH", table, 20 + 10 * k)
        out.append(_decompress(f.read(compressed), size, block_flags & 0x3F))
    return b"".join(out)


def icon_patched(bundle: bytes) -> bool:
    try:
        payload = unityfs_payload(bundle)
    except (ValueError, IndexError, struct.error, lzma.LZMAError):
        return False
    return all(new in payload and old not in payload for old, new in IMAGES.values())


def patch(path: Path) -> None:
    import UnityPy

    env = UnityPy.load(str(path))
    wanted = set(IMAGES) | set(RECTS)
    found = {key: o for o in env.objects if (key := (o.assets_file.name, o.path_id)) in wanted}
    if set(found) != wanted:
        sys.exit(f"exchange icon: objects missing, {sorted(wanted - set(found))} (different base APK?)")
    rects = [(found[key], found[key].read()) for key in RECTS]
    sizes = [(t.m_SizeDelta.x, t.m_SizeDelta.y) for _, t in rects]
    raws = {key: bytes(found[key].get_raw_data()) for key in IMAGES}
    if all(raws[key] == new for key, (_, new) in IMAGES.items()) and all(size == NEW_SIZE for size in sizes):
        print("exchange icon: already patched")
        return
    # Check everything before the first write.
    if (any(raws[key] != old for key, (old, _) in IMAGES.items())
            or any(o.type.name != "RectTransform" for o, _ in rects) or any(size != OLD_SIZE for size in sizes)):
        sys.exit("exchange icon: Image/RectTransform do not match the expected objects (different base APK?)")
    for key, (_, new) in IMAGES.items():
        found[key].set_raw_data(new)
    for _, transform in rects:
        transform.m_SizeDelta.y = NEW_SIZE[1]
        transform.save()
    path.write_bytes(env.file.save(packer="original"))
    if not icon_patched(path.read_bytes()):
        sys.exit("exchange icon: repacked bundle does not contain the patched Images")
    print("exchange icon: Exchange row and confirmation price icons -> thumbnail_jet_coin_small")


if __name__ == "__main__":
    patch(Path(sys.argv[1]) / DATA_PATH)
