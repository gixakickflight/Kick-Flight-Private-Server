#!/usr/bin/env python3
"""Replace the visible '(c)Grenge, Inc.' copyright text inside assets/bin/Data/data.unity3d.

Usage: patch-fenix-unity-text.py <decoded-apk-dir>   (run with the UnityPy venv python)
Handles raw serialized strings (length prefix + 4-byte alignment) and TextAsset JSON.
"""
import struct, sys
from pathlib import Path
import UnityPy

OLD = "©Grenge, Inc.".encode()
NEW = "©Fenix".encode()

def fix_raw(data: bytes):
    out = bytearray(); i = 0; n = 0
    while True:
        j = data.find(OLD, i)
        if j < 4 or struct.unpack_from("<i", data, j - 4)[0] != len(OLD):
            if j < 0:
                break
            out += data[i:j + len(OLD)]; i = j + len(OLD); continue
        pad = (4 - len(OLD) % 4) % 4
        out += data[i:j - 4] + struct.pack("<i", len(NEW)) + NEW + b"\0" * ((4 - len(NEW) % 4) % 4)
        i = j + len(OLD) + pad; n += 1
    out += data[i:]
    return bytes(out), n

# Fenix logo branding. Loading wordmark = sprite "loading_logo" (368x92) in the "Common" atlas (Texture2D path_id 3,
# 1024x2048 ASTC 6x6) at bottom-left rect (0,895), tinted solid black for contrast on the white loading bar; title
# intro wordmark = sprite "title_logo_animation" (2000x698) in the "Title" atlas (path_id 4, 2048x1024 ASTC 4x4) at
# rect (0,0), kept in its original yellow #FED600. Both rects are cleared and replaced with the Fenix title wordmark
# aspect-fitted and centered (~4% padding). Standalone "Logo@2x" (360x36) is cleared to transparent.
LOGO_PATH = Path(__file__).resolve().parent.parent / "assets/branding/fenix/fenix-title-logo.png"
LOGO_RECTS = ((3, (1024, 2048), (0, 895, 368, 92), "loading_logo (Common atlas)", "black"),
              (4, (2048, 1024), (0, 0, 2000, 698), "title_logo_animation (Title atlas)", "color"),
              # standalone 360x36 RGBA "Logo@2x" texture (black Kick-Flight wordmark, sprite 526): whole texture
              (117, (360, 36), (0, 0, 360, 36), "Logo@2x (standalone texture)", None))
def clear_logo_rects(env):
    from PIL import Image
    logo = Image.open(LOGO_PATH).convert("RGBA")
    lw, lh = logo.size
    done = 0
    for path_id, size, (x, y, w, h), label, mode in LOGO_RECTS:
        for o in env.objects:
            if o.type.name != "Texture2D" or o.path_id != path_id:
                continue
            tex = o.read()
            if (tex.m_Width, tex.m_Height) != size:
                continue
            img = tex.image.convert("RGBA"); top = img.size[1] - y - h
            tile = Image.new("RGBA", (w, h), (0, 0, 0, 0))
            if mode:
                scale = min((w * 0.96) / lw, (h * 0.96) / lh)
                nw, nh = max(1, round(lw * scale)), max(1, round(lh * scale))
                resized = logo.resize((nw, nh), Image.LANCZOS)
                if mode == "black":
                    black = Image.new("RGBA", (nw, nh), (0, 0, 0, 0))
                    black.putalpha(resized.getchannel("A"))
                    resized = black
                tile.alpha_composite(resized, ((w - nw) // 2, (h - nh) // 2))
            img.paste(tile, (x, top))
            tex.set_image(img, target_format=tex.m_TextureFormat)
            tex.save()
            desc = " replaced with fenix-title-logo (black)" if mode == "black" else (
                " replaced with fenix-title-logo" if mode == "color" else " cleared (transparent)"
            )
            print(label + desc)
            done += 1
    return done

def main():
    root = Path(sys.argv[1]); p = root / "assets/bin/Data/data.unity3d"
    env = UnityPy.load(str(p)); total = 0
    for o in env.objects:
        if o.type.name == "TextAsset":
            d = o.read(); s = d.m_Script
            raw = s.encode("utf-8", "surrogateescape") if isinstance(s, str) else bytes(s)
            if OLD in raw:
                c = raw.count(OLD); d.m_Script = raw.replace(OLD, NEW).decode("utf-8", "surrogateescape")
                d.save(); total += c
        elif o.type.name == "MonoBehaviour":
            raw = o.get_raw_data()
            if OLD in raw:
                new, n = fix_raw(bytes(raw))
                if n:
                    o.set_raw_data(new); total += n
    print(f"copyright replacements: {total}")
    cleared = clear_logo_rects(env)
    if total or cleared:
        p.write_bytes(env.file.save(packer="original"))

main()
