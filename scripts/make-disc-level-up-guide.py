#!/usr/bin/env python3
"""Draw the picture of the "Disc Lv Up" window (InAppWindow, InAppType.Disc) from the game's own art.

The original, banner/inapp/repro_inapp_02, is not among the preserved Octo files, so this is a replacement and not a
restoration. Sprites come from the preserved bundles and the client's data.unity3d, the typeface is the client's.

    make-disc-level-up-guide.py <folder with the extracted sprites and fonts> <output.png>
"""
import sys
from math import cos, pi, sin
from pathlib import Path

from PIL import Image, ImageDraw, ImageFilter, ImageFont

SRC, OUT = Path(sys.argv[1]), Path(sys.argv[2])
W, H, K = 970, 1252, 2  # the window's picture area; drawn at twice the size
YELLOW, INK, WHITE, GREEN, GREY = (255, 222, 0), (24, 24, 30), (255, 255, 255), (0, 214, 60), (110, 114, 124)


def sprite(name, width=None, height=None):
    image = Image.open(SRC / f"{name}.png").convert("RGBA")
    scale = width * K / image.width if width else height * K / image.height
    return image.resize((round(image.width * scale), round(image.height * scale)), Image.LANCZOS)


def font(size, name="RoGSanSrfStd-UB"):
    return ImageFont.truetype(str(SRC / f"{name}.ttf"), round(size * K))


canvas = Image.new("RGBA", (W * K, H * K), WHITE + (255,))
draw = ImageDraw.Draw(canvas)


def paste(image, cx, cy, shadow=True):
    x, y = round(cx * K - image.width / 2), round(cy * K - image.height / 2)
    if shadow:
        pad = 24 * K
        dark = Image.new("RGBA", (image.width + 2 * pad, image.height + 2 * pad))
        dark.paste((0, 0, 0, 90), (pad, pad), image.getchannel("A"))
        canvas.alpha_composite(dark.filter(ImageFilter.GaussianBlur(8 * K)), (max(x - pad, 0), max(y - pad + 8 * K, 0)))
    canvas.alpha_composite(image, (x, y))


def text(cx, cy, value, size, fill=INK, anchor="mm", outline=0, outline_fill=INK, name="RoGSanSrfStd-UB"):
    draw.text((cx * K, cy * K), value, font=font(size, name), fill=fill, anchor=anchor, stroke_width=outline * K,
              stroke_fill=outline_fill)


def slab(x0, y0, x1, y1, fill, slant=26):
    draw.polygon([((x0 + slant) * K, y0 * K), (x1 * K, y0 * K), ((x1 - slant) * K, y1 * K), (x0 * K, y1 * K)], fill=fill)


def disc(name, cx, cy, width, level, colour):
    art = sprite(name, width=width)
    frame = sprite("disc_frame_green", width=width * 1.09)
    paste(art, cx, cy)
    paste(frame, cx, cy - width * 0.015, shadow=False)
    slab(cx - width * 0.40, cy + width * 0.36, cx + width * 0.40, cy + width * 0.60, INK, 16)
    text(cx, cy + width * 0.482, level, width * 0.17, colour)


# --- the promise: one disc, stronger
hero = 610
draw.rectangle([0, 0, W * K, hero * K], fill=YELLOW)
burst = Image.new("RGBA", canvas.size)
rays = ImageDraw.Draw(burst)
for i in range(24):
    a = i * pi / 12
    rays.polygon([(W * K / 2, 330 * K), *[(W * K / 2 + 1400 * K * cos(a + d), 330 * K + 1400 * K * sin(a + d)) for d in (0, pi / 24)]],
                 fill=(255, 255, 255, 105))
burst.paste((0, 0, 0, 0), (0, hero * K, W * K, H * K))
canvas.alpha_composite(burst)
draw = ImageDraw.Draw(canvas)
slab(60, 38, 910, 136, INK, 34)
text(485, 88, "LEVEL UP YOUR DISCS", 50, YELLOW)
disc("ui_disc_thumbnail_3010005", 215, 352, 250, "Lv 1", WHITE)
disc("ui_disc_thumbnail_3010005", 735, 342, 320, "Lv 2", YELLOW)
arrow = sprite("icon_arrow_lvup", height=150).rotate(-90, expand=True, resample=Image.BICUBIC)
paste(arrow, 456, 345)
text(485, 572, "Higher level, stronger disc!", 38, INK)

# --- what it takes
text(485, 664, "WHAT YOU NEED", 40, INK)
for x0, x1 in ((40, 465), (505, 930)):
    draw.rounded_rectangle([x0 * K, 700 * K, x1 * K, 950 * K], 26 * K, fill=(238, 241, 246))
text(485, 822, "+", 74, INK)
for dx, dy in ((-34, 10), (0, 0), (34, -10)):
    paste(sprite("ui_disc_thumbnail_3010005", width=104), 252 + dx, 786 + dy)
text(252, 884, "Copies of the disc", 32)
text(252, 922, "Draw the same disc again", 25, GREY)
paste(sprite("ui_goods_thumbnail_3020001", width=158), 717, 786)
text(717, 884, "Disc Force", 32)
text(717, 922, "Battles and duplicates", 25, GREY)

# --- where to do it
draw.rectangle([0, 982 * K, W * K, H * K], fill=INK)
for i, (head, tail) in enumerate((("Open", "the Disc screen"), ("Tap", "a disc that can level up"), ("Press", "Lv Up"))):
    y = 1036 + i * 78
    draw.ellipse([(78 - 27) * K, (y - 27) * K, (78 + 27) * K, (y + 27) * K], fill=YELLOW)
    text(78, y + 1, str(i + 1), 34, INK)
    text(130, y, head, 38, YELLOW, anchor="lm")
    text(130 + draw.textlength(head + " ", font=font(38)) / K + 6, y, tail, 38, WHITE, anchor="lm")

OUT.parent.mkdir(parents=True, exist_ok=True)
canvas.resize((W, H), Image.LANCZOS).save(OUT, optimize=True)
print(OUT, OUT.stat().st_size)
