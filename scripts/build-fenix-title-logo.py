#!/usr/bin/env python3
"""Fenix rebrand: replace the Kick Flight title logo texture in the zh localize donor bundle.

Writes one override per language under .local/localize-overrides/<lang>/ui/localize/zh/title/title_logo.unity3d
(Octo bytes, donor with only the Texture2D changed, same 671x240 canvas and ASTC RGBA 6x6 format). Then run
scripts/build-localize-bundles.py (UnityPy 1.25.3, .local/assets-venv) to regenerate the per-language clones, and
scripts/build-title-resource-catalog.py after bumping the revision in config/resources/title-minimum.json.
"""
import importlib.machinery, importlib.util, json, os, sys
from pathlib import Path
import UnityPy
from PIL import Image
from UnityPy.enums import TextureFormat

# Shared normalized placement box used identically by patch-fenix-unity-text.py for title_logo_animation (2000x698)
# so the Title -> Home transition mask aligns pixel-for-pixel and the bottom 16% stays clear above "TAP START".
NX0, NY0, NX1, NY1 = 0.1572, 0.0200, 0.8428, 0.8400

ROOT = Path(__file__).resolve().parent.parent
LANGS = ["en", "es", "ja", "pt", "ko", "fr", "de"]
NAME = "ui/localize/zh/title/title_logo.unity3d"

l = importlib.machinery.SourceFileLoader("c", str(ROOT / "scripts/build-action-asset-bundles.py"))
s = importlib.util.spec_from_loader(l.name, l); codec = importlib.util.module_from_spec(s); l.exec_module(codec)

doc = json.loads((ROOT / "config/resources/title-minimum.json").read_text(encoding="utf-8-sig"))
src = None
for e in doc["entries"]:
    if NAME in e.get("names", []) and not e.get("id", "").startswith("localize-"):
        src = e["sourcePath"]
assert src, "donor entry not found"
donor = (ROOT / src).resolve()
if not donor.is_file() and os.environ.get("KF_ASSETS_DIR") and src.startswith("../Kick-Flight-Assets/"):
    donor = Path(os.environ["KF_ASSETS_DIR"]) / src[len("../Kick-Flight-Assets/"):]
print("donor", donor)
octo = donor.read_bytes()
unityfs = codec.octo_to_unityfs(octo)
(prefix, info_hash), _b, nodes, raw = codec.parse_unityfs(unityfs)
env = UnityPy.load(unityfs)
tex_objs = [o for o in env.objects if o.type.name == "Texture2D"]
assert len(tex_objs) == 1
obj = tex_objs[0]; tex = obj.read()
W, H = tex.m_Width, tex.m_Height
canvas = Image.new("RGBA", (W, H), (0, 0, 0, 0))
logo = Image.open(ROOT / "assets/branding/fenix/fenix-title-logo.png").convert("RGBA")
bx0, by0 = round(NX0 * W), round(NY0 * H)
bx1, by1 = round(NX1 * W), round(NY1 * H)
bw, bh = max(1, bx1 - bx0), max(1, by1 - by0)
canvas.alpha_composite(logo.resize((bw, bh), Image.LANCZOS), (bx0, by0))
fmt = tex.m_TextureFormat
tex.set_image(canvas, target_format=TextureFormat(fmt))
tex.save()
ser_node = [n for n in nodes if n[2] & 4][0]
cab = ser_node[3]
sf = obj.assets_file
ser_bytes = sf.save()
paths, datas = [], []
for n in nodes:
    paths.append(n[3])
    datas.append(ser_bytes if n[3] == cab else raw[n[0]:n[0] + n[1]])
out = codec.unityfs_to_octo(codec.build_unityfs(prefix, info_hash, paths, datas))
for lang in LANGS:
    p = ROOT / ".local/localize-overrides" / lang / NAME
    p.parent.mkdir(parents=True, exist_ok=True)
    p.write_bytes(out)
print("wrote overrides", len(out), "bytes; texture", W, H, fmt)
