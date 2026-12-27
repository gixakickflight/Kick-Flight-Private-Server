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
# rect (0,0), tinted solid white (matching the original white alpha mask) and placed in the exact same normalized box
# as scripts/build-fenix-title-logo.py so the Title -> Home transition mask aligns pixel-for-pixel above "TAP START".
# Standalone "Logo@2x" (360x36) is cleared to transparent.
LOGO_PATH = Path(__file__).resolve().parent.parent / "assets/branding/fenix/fenix-title-logo.png"
TITLE_NORM_BOX = (0.1572, 0.0200, 0.8428, 0.8400)
LOGO_RECTS = ((3, (1024, 2048), (0, 895, 368, 92), "loading_logo (Common atlas)", "black"),
              (4, (2048, 1024), (0, 0, 2000, 698), "title_logo_animation (Title atlas)", "white_aligned"),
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
            if mode == "white_aligned":
                nx0, ny0, nx1, ny1 = TITLE_NORM_BOX
                bx0, by0 = round(nx0 * w), round(ny0 * h)
                bx1, by1 = round(nx1 * w), round(ny1 * h)
                bw, bh = max(1, bx1 - bx0), max(1, by1 - by0)
                resized = logo.resize((bw, bh), Image.LANCZOS)
                white = Image.new("RGBA", (bw, bh), (255, 255, 255, 0))
                white.putalpha(resized.getchannel("A"))
                tile.alpha_composite(white, (bx0, by0))
            elif mode == "black":
                # Rotate CW by 6 deg to level the tilted wordmark, tight-crop alpha, tint black, and fill ~98% of 368x92.
                rot = logo.rotate(-6.0, resample=Image.BICUBIC, expand=True)
                bbox = rot.getchannel("A").getbbox()
                if bbox:
                    rot = rot.crop(bbox)
                rw, rh = rot.size
                scale = min((w * 0.98) / rw, (h * 0.98) / rh)
                nw, nh = max(1, round(rw * scale)), max(1, round(rh * scale))
                resized = rot.resize((nw, nh), Image.LANCZOS)
                black = Image.new("RGBA", (nw, nh), (0, 0, 0, 0))
                black.putalpha(resized.getchannel("A"))
                tile.alpha_composite(black, ((w - nw) // 2, (h - nh) // 2))
                print(f"  loading_logo rotated -6deg cropped {rw}x{rh} -> scaled {nw}x{nh} inside {w}x{h}")
            elif mode:
                scale = min((w * 0.96) / lw, (h * 0.96) / lh)
                nw, nh = max(1, round(lw * scale)), max(1, round(lh * scale))
                resized = logo.resize((nw, nh), Image.LANCZOS)
                tile.alpha_composite(resized, ((w - nw) // 2, (h - nh) // 2))
            img.paste(tile, (x, top))
            tex.set_image(img, target_format=tex.m_TextureFormat)
            tex.save()
            desc = (
                " replaced with fenix-title-logo (black)" if mode == "black"
                else " replaced with fenix-title-logo (white aligned mask)" if mode == "white_aligned"
                else " replaced with fenix-title-logo" if mode
                else " cleared (transparent)"
            )
            print(label + desc)
            done += 1
    return done

FULL_RECT_SPRITE_IDS = {
    16: "title_logo_animation",
    23: "loading_logo",
}

def replace_tight_sprite_meshes(env):
    """Replace tight letter-silhouette sprite meshes with clean 4-vertex full-rect quads.

    Matches the exact Sprite m_RD.m_VertexData layout of title_bg_filter (path_id=55):
    stream 0 = float3 positions centered on pivot (4*12 = 48 B, 16-B aligned),
    stream 1 = float2 UVs (all 0.0; bound at runtime by SpriteAtlas, 4*8 = 32 B),
    index buffer = [3, 0, 1, 2, 1, 0] (uint16 LE, 12 B).
    """
    replaced = 0
    for o in env.objects:
        if o.type.name != "Sprite" or o.path_id not in FULL_RECT_SPRITE_IDS:
            continue
        sp = o.read()
        rd = sp.m_RD
        old_verts = rd.m_VertexData.m_VertexCount
        if old_verts == 4 and len(rd.m_IndexBuffer) == 12:
            print(f"Sprite {o.path_id} ({sp.m_Name}) already full-rect quad (4 verts)")
            continue
        ppu = sp.m_PixelsToUnits or 100.0
        w = sp.m_Rect.width / ppu
        h = sp.m_Rect.height / ppu
        px = sp.m_Pivot.x if hasattr(sp, "m_Pivot") else 0.5
        py = sp.m_Pivot.y if hasattr(sp, "m_Pivot") else 0.5
        x0, x1 = -w * px, w * (1.0 - px)
        y0, y1 = -h * py, h * (1.0 - py)
        verts_pos = struct.pack(
            "<12f",
            x0, y1, 0.0,  # 0: top-left
            x1, y0, 0.0,  # 1: bottom-right
            x1, y1, 0.0,  # 2: top-right
            x0, y0, 0.0,  # 3: bottom-left
        )
        verts_uv = struct.pack("<8f", 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0)
        rd.m_VertexData.m_VertexCount = 4
        rd.m_VertexData.m_DataSize = verts_pos + verts_uv
        rd.m_IndexBuffer = struct.pack("<6H", 3, 0, 1, 2, 1, 0)
        sm = rd.m_SubMeshes[0]
        sm.firstByte = 0
        sm.indexCount = 6
        sm.firstVertex = 0
        sm.vertexCount = 4
        rd.m_SubMeshes = [sm]
        sp.save()
        print(f"Sprite {o.path_id} ({sp.m_Name}) mesh replaced: {old_verts} -> 4 verts (full-rect quad)")
        replaced += 1
    return replaced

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
    quads = replace_tight_sprite_meshes(env)
    if total or cleared or quads:
        p.write_bytes(env.file.save(packer="original"))

main()
