#!/usr/bin/env python3
"""Shop > Exchange row: draw the Jet Coin instead of the Kick Point in front of the price.

Usage: patch-shop-exchange-icon.py <decoded-apk-dir>   (needs UnityPy; docs/re-notes/exchange-shop-currency.md)

The cell prefab (ShopExchangeCell/Base/Button/LayoutGroup/Icon) is in assets/bin/Data/data.unity3d, sharedassets3.assets.
Its Image points at sprite icon_kp_small (resources.assets 859, 53x46); it is repointed to thumbnail_jet_coin_small
(resources.assets 755, square, same atlas) and its height goes 46 -> 53 so the coin is not squashed. Width, and so the
layout, is unchanged. Nothing else draws this prefab.

icon_patched() is stdlib only: validate-apk-artifact.py runs where UnityPy is not installed.
"""
from __future__ import annotations

import io
import lzma
import struct
import sys
from pathlib import Path

DATA_PATH = "assets/bin/Data/data.unity3d"
ASSETS_FILE = "sharedassets3.assets"
IMAGE_ID = 2323      # UnityEngine.UI.Image on GameObject 522 "Icon"
RECT_ID = 1677       # its RectTransform
OLD_SIZE, NEW_SIZE = (53.0, 46.0), (53.0, 53.0)

# Raw bytes of the Image object. m_Sprite (PPtr at +68: fileID 3 = resources.assets, pathID) is the only difference.
OLD_IMAGE = bytes.fromhex(
    "000000000a020000000000000100000001000000" "5d000000000000000000000000000000000000000000000000"
    "00803f0000803f0000803f0000803f0000000000000000030000005b03000000000000000000000000000001000000"
    "040000000000803f010000000000000000000000")
NEW_IMAGE = OLD_IMAGE[:72] + struct.pack("<q", 755) + OLD_IMAGE[80:]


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
    return NEW_IMAGE in payload and OLD_IMAGE not in payload


def patch(path: Path) -> None:
    import UnityPy

    env = UnityPy.load(str(path))
    found = {o.path_id: o for o in env.objects
             if o.assets_file.name == ASSETS_FILE and o.path_id in (IMAGE_ID, RECT_ID)}
    if sorted(found) != sorted((IMAGE_ID, RECT_ID)):
        sys.exit(f"exchange icon: objects missing from {ASSETS_FILE} (different base APK?)")
    image, rect = found[IMAGE_ID], found[RECT_ID]
    raw = bytes(image.get_raw_data())
    transform = rect.read()
    size = (transform.m_SizeDelta.x, transform.m_SizeDelta.y)
    if raw == NEW_IMAGE and size == NEW_SIZE:
        print("exchange icon: already patched")
        return
    if raw != OLD_IMAGE or rect.type.name != "RectTransform" or size != OLD_SIZE:
        sys.exit("exchange icon: Image/RectTransform do not match the expected objects (different base APK?)")
    image.set_raw_data(NEW_IMAGE)
    transform.m_SizeDelta.y = NEW_SIZE[1]
    transform.save()
    path.write_bytes(env.file.save(packer="original"))
    if not icon_patched(path.read_bytes()):
        sys.exit("exchange icon: repacked bundle does not contain the patched Image")
    print("exchange icon: ShopExchangeCell price icon -> thumbnail_jet_coin_small, 53x53")


if __name__ == "__main__":
    patch(Path(sys.argv[1]) / DATA_PATH)
