#!/usr/bin/env python3
"""Draw the festival's pictures: team cards, icons, banners, the event header and the rules pages.

None of the original event's art (ui/localize/<language>/banner/festival/...) is among the preserved Octo files, so this
is new art and not a restoration. Names, colours, points and the crystal count come from config/festival_settings.json;
the typeface is the client's.

    make-festival-art.py <folder with RoGSanSrfStd-UB.ttf> <output folder>
"""
import json
import random
import sys
from math import cos, pi, sin
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

FONTS, OUT = Path(sys.argv[1]), Path(sys.argv[2])
EVENT = json.loads((Path(__file__).resolve().parents[1] / "config/festival_settings.json").read_text(encoding="utf-8"))
K = 3  # drawn at three times the size
INK, WHITE, YELLOW, NIGHT, SNOW = (24, 24, 30), (255, 255, 255), (255, 222, 0), (22, 30, 74), (232, 240, 255)
LEFT, RIGHT = EVENT["teams"]


def rgb(value):
    return tuple(int(value[i:i + 2], 16) for i in (1, 3, 5))


def mix(a, b, t):
    return tuple(round(x + (y - x) * t) for x, y in zip(a, b))


class Page:
    def __init__(self, width, height, fill=None):
        self.w, self.h = width, height
        self.image = Image.new("RGBA", (width * K, height * K), (*fill, 255) if fill else (0, 0, 0, 0))
        self.draw = ImageDraw.Draw(self.image)

    def poly(self, points, fill, line=0):
        scaled = [(x * K, y * K) for x, y in points]
        self.draw.polygon(scaled, fill=fill)
        if line:
            self.draw.line([*scaled, *scaled[:2]], fill=INK, width=round(line * K), joint="curve")

    def rect(self, x0, y0, x1, y1, fill, radius=0, line=0):
        self.draw.rounded_rectangle([x0 * K, y0 * K, x1 * K, y1 * K], radius * K, fill=fill,
                                    outline=INK if line else None, width=round(line * K))

    def oval(self, x0, y0, x1, y1, fill, line=0):
        self.draw.ellipse([x0 * K, y0 * K, x1 * K, y1 * K], fill=fill, outline=INK if line else None, width=round(line * K))

    def text(self, x, y, value, size, fill=WHITE, outline=0, width=None, anchor="mm"):
        font = ImageFont.truetype(str(FONTS / "RoGSanSrfStd-UB.ttf"), round(size * K))
        while width and self.draw.textlength(value, font=font) > width * K:
            size -= 1
            font = ImageFont.truetype(str(FONTS / "RoGSanSrfStd-UB.ttf"), round(size * K))
        self.draw.text((x * K, y * K), value, font=font, fill=fill, anchor=anchor, stroke_width=round(outline * K), stroke_fill=INK)

    def rays(self, cx, cy, colour, count=16):
        reach = self.w + self.h
        for i in range(count):
            a = 2 * pi * i / count
            self.poly([(cx, cy), *[(cx + reach * cos(a + d), cy + reach * sin(a + d)) for d in (0, pi / count)]], colour)

    def snow(self, count, seed, top=0, bottom=None):
        rng = random.Random(seed)
        for _ in range(count):
            x, y, r = rng.uniform(0, self.w), rng.uniform(top, bottom or self.h), rng.uniform(1.5, 6)
            self.oval(x - r, y - r, x + r, y + r, SNOW)

    def slab(self, x0, y0, x1, y1, fill, slant=20):
        self.poly([(x0 + slant, y0), (x1, y0), (x1 - slant, y1), (x0, y1)], fill)

    def save(self, name):
        self.image.resize((self.w, self.h), Image.LANCZOS).save(OUT / f"{name}.png", optimize=True)


def cake(page, cx, cy, s):
    """Strawberry shortcake, the Japanese Christmas cake. s is the width."""
    u, line = s / 100, max(s / 28, 1)
    sponge, cream, berry = (255, 205, 110), (255, 250, 240), (232, 46, 70)
    at = lambda x, y: (cx + x * u, cy + y * u)
    page.poly([at(-48, 2), at(48, 2), at(48, 44), at(-48, 44)], sponge, line)
    page.poly([at(-48, 17), at(48, 17), at(48, 28), at(-48, 28)], cream, line)
    for x in (-27, 0, 27):
        page.oval(*at(x - 6, 17), *at(x + 6, 28), berry)
    page.poly([at(-48, 4), at(-20, -22), at(48, -22), at(48, 4)], cream, line)
    for x in (-39, -20, 0, 20, 39):  # cream running over the edge
        page.oval(*at(x - 9.5, -5), *at(x + 9.5, 13), cream, line)
    page.rect(*at(-46.5, -6), *at(46.5, 3.5), cream)
    page.oval(*at(-5, -28), *at(39, -10), cream, line)
    page.poly([at(-1, -40), at(17, -52), at(35, -40), at(28, -22), at(17, -14), at(6, -22)], berry, line)
    for x, y in ((9, -36), (24, -37), (17, -26)):
        page.oval(*at(x - 1.6, y - 2.2), *at(x + 1.6, y + 2.2), YELLOW)
    page.poly([at(5, -45), at(12, -57), at(17, -50), at(23, -57), at(29, -45), at(17, -41)], (52, 168, 83), line * .7)


def present(page, cx, cy, s):
    u, line = s / 100, max(s / 28, 1)
    box, lid, ribbon = (226, 52, 74), (240, 76, 96), YELLOW
    at = lambda x, y: (cx + x * u, cy + y * u)
    page.rect(*at(-40, -6), *at(40, 46), box, 3 * u, line)
    page.rect(*at(-10, -6), *at(10, 46), ribbon, 0, line)
    page.rect(*at(-47, -22), *at(47, -2), lid, 3 * u, line)
    page.rect(*at(-10, -22), *at(10, -2), ribbon, 0, line)
    for side in (-1, 1):
        page.poly([at(0, -24), at(side * 14, -50), at(side * 36, -50), at(side * 38, -33), at(side * 24, -23)], ribbon, line)
        page.poly([at(side * 6, -28), at(side * 18, -41), at(side * 28, -41), at(side * 26, -32)], (214, 172, 0))
    page.rect(*at(-9, -34), *at(9, -20), ribbon, 4 * u, line)


ICONS = {LEFT["id"]: cake, RIGHT["id"]: present}


def crystal(page, cx, cy, s):
    top, side, dark = (190, 246, 255), (92, 214, 255), (30, 150, 230)
    page.poly([(cx, cy - s), (cx + s * .56, cy - s * .35), (cx + s * .56, cy + s * .35), (cx, cy + s), (cx - s * .56, cy + s * .35),
               (cx - s * .56, cy - s * .35)], side, s / 11)
    page.poly([(cx, cy - s * .86), (cx + s * .44, cy - s * .32), (cx, cy - s * .1), (cx - s * .44, cy - s * .32)], top)
    page.poly([(cx, cy - s * .1), (cx + s * .46, cy - s * .3), (cx + s * .46, cy + s * .32), (cx, cy + s * .86)], dark)


def town(page, base, seed):
    """Snowy roofs against the night sky."""
    page.oval(page.w * .66, base * .16, page.w * .66 + page.w * .2, base * .16 + page.w * .2, (255, 246, 190))
    rng, x = random.Random(seed), -20.0
    while x < page.w:
        w, h = rng.uniform(.1, .2) * page.w, rng.uniform(.2, .55) * base
        page.rect(x, base - h, x + w, page.h, mix(NIGHT, INK, .55))
        page.rect(x - 4, base - h - 10, x + w + 4, base - h + 6, SNOW, 8)
        for wx in range(int(x + 14), int(x + w - 18), 30):
            for wy in range(int(base - h + 26), int(base - 14), 40):
                if rng.random() < .55:
                    page.rect(wx, wy, wx + 13, wy + 18, YELLOW)
        x += w + 6


def team_page(team, width, height, icon_size, icon_y, label=None):
    colour = rgb(team["color"])
    page = Page(width, height, colour)
    page.rays(width / 2, height * icon_y, (*mix(colour, WHITE, .18), 255))
    page.snow(round(width * height / 9000), team["id"])
    ICONS[team["id"]](page, width / 2, height * icon_y, icon_size)
    if label:
        size, y = label
        page.slab(width * .05, height * y - size * .85, width * .95, height * y + size * .85, INK)
        page.text(width / 2, height * y, team["name"], size, WHITE, width=width * .74)
    return page


def versus(page, top, bottom, icon_size):
    """Both teams side by side, split by a slanted line."""
    w, mid, lean = page.w, page.w / 2, (bottom - top) * .16
    a, b = rgb(LEFT["color"]), rgb(RIGHT["color"])
    page.poly([(0, top), (mid + lean, top), (mid - lean, bottom), (0, bottom)], a)
    page.poly([(mid + lean, top), (w, top), (w, bottom), (mid - lean, bottom)], b)
    page.poly([(mid + lean - 7, top), (mid + lean + 7, top), (mid - lean + 7, bottom), (mid - lean - 7, bottom)], WHITE)
    page.snow(round(w * (bottom - top) / 9000), 5, top, bottom)
    cy = (top + bottom) / 2
    cake(page, w * .24, cy, icon_size)
    present(page, w * .76, cy, icon_size)
    r = icon_size * .24
    page.oval(mid - r, cy - r, mid + r, cy + r, YELLOW, 6)
    page.text(mid, cy, "VS", r * .95, INK)


OUT.mkdir(parents=True, exist_ok=True)
for team in (LEFT, RIGHT):
    i = team["id"]
    team_page(team, 420, 420, 230, .42, (40, .86)).save(f"thumbnail_team_select_{i}")
    # The results window draws it 330..640 wide with the team's share (485 at a tie) and 450 high, shows the middle 330
    # and lays the score bar over the lowest quarter of that.
    team_page(team, 485, 450, 190, .45).save(f"thumbnail_team_banner_{i}")
    team_page(team, 170, 70, 52, .52).save(f"thumbnail_team_list_{i}")
    icon = Page(100, 100)
    icon.oval(2, 2, 98, 98, rgb(team["color"]), 3)
    ICONS[i](icon, 50, 53, 62)
    icon.save(f"thumbnail_team_icon_{i}")

header = Page(910, 307, NIGHT)
versus(header, 0, 256, 165)
header.slab(235, 6, 675, 62, INK, 22)
header.text(455, 34, EVENT["name"].upper(), 38, YELLOW, width=360)
header.rect(0, 256, 910, 307, INK)  # the client writes the dates here, in white
header.save("thumbnail_detail")

W, H = 770, 1010
page = Page(W, H, NIGHT)
versus(page, 150, 860, 290)
page.text(W * .24, 720, LEFT["name"], 38, WHITE, 5, W * .4)
page.text(W * .76, 720, RIGHT["name"], 38, WHITE, 5, W * .4)
page.text(W / 2, 80, "WHICH SIDE?", 74, YELLOW, 5)
page.text(W / 2, 935, "One choice for the whole event", 38, WHITE)
page.save("thumbnail_rule_1")

page = Page(W, H, NIGHT)
town(page, 800, 11)
page.snow(170, 3)
page.slab(60, 60, 710, 170, INK, 34)
page.text(W / 2, 115, "NIGHT ARENAS", 66, YELLOW, width=540)
page.slab(60, 840, 710, 940, YELLOW, 30)
page.text(W / 2, 890, "Only during the festival", 40, INK, width=560)
page.save("thumbnail_rule_2")


def crystals_page():
    page = Page(W, H, mix(NIGHT, (40, 90, 190), .5))
    page.rays(W / 2, 470, (*mix(NIGHT, (70, 130, 230), .6), 255), 20)
    rng, spots = random.Random(8), []
    while len(spots) < 26:
        x, y, s = rng.uniform(40, W - 40), rng.uniform(210, 790), rng.uniform(26, 52)
        if abs(x - W / 2) < 290 and abs(y - 480) < 165 or any((x - a) ** 2 + (y - b) ** 2 < (s + c) ** 2 for a, b, c in spots):
            continue
        spots.append((x, y, s))
        crystal(page, x, y, s)
    page.text(W / 2, 480, str(EVENT["crystals"]), 290, YELLOW, 14)
    page.text(W / 2, 110, "CRYSTALS IN PLAY", 62, WHITE, 5, W - 90)
    page.slab(60, 840, 710, 940, INK, 30)
    page.text(W / 2, 890, "Hold the most at the end", 40, WHITE, width=560)
    return page


crystals_page().save("thumbnail_rule_3")
crystals_page().save("thumbnail_battle_rule_1")

page = Page(W, H, YELLOW)
page.rays(W / 2, 480, (255, 236, 90, 255), 20)
page.text(W / 2, 100, "EARN POINTS", 74, INK)
for y, word, points, fill in ((330, "WIN", EVENT["win_points"], (232, 46, 70)), (600, "LOSE", EVENT["loss_points"], (150, 180, 255))):
    page.slab(50, y - 105, 720, y + 105, INK, 50)
    page.text(210, y, word, 78, fill, width=200)
    page.text(510, y, f"+{points}pt", 96, WHITE, width=320)
page.text(W / 2, 800, "Every match counts", 46, INK)
page.text(W / 2, 870, "for your team", 46, INK)
page.save("thumbnail_rule_4")

page = Page(W, H, NIGHT)
page.snow(120, 21)
page.text(W / 2, 100, "TEAM RESULTS", 70, YELLOW, 5)
cake(page, 200, 370, 230)
present(page, 570, 370, 230)
page.rect(60, 580, 710, 690, rgb(RIGHT["color"]), 55, 8)
page.rect(60, 580, 400, 690, rgb(LEFT["color"]), 55, 8)
page.poly([(330, 586), (408, 586), (372, 684), (330, 684)], rgb(LEFT["color"]))
page.text(200, 635, "?", 74, WHITE, 4)
page.text(570, 635, "?", 74, WHITE, 4)
page.slab(60, 820, 710, 930, YELLOW, 32)
page.text(W / 2, 875, "Most points wins!", 50, INK, width=560)
page.save("thumbnail_rule_5")
print(len(list(OUT.glob("*.png"))), "pictures,", sum(p.stat().st_size for p in OUT.glob("*.png")) // 1024, "KB")
