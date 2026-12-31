#!/usr/bin/env python3
"""Draw the festival's pictures: team plates, the event header and the rules pages.

None of the original event's art (ui/localize/<language>/banner/festival/...) is among the preserved Octo files, so this
is new art and not a restoration. Names, colours, points and the crystal count come from config/festival_settings.json;
the typefaces, the capsule and the discs are the client's. The event and team names in the other languages are the rows of
config/i18n/masters.psv, so they match the served texts.

    make-festival-art.py <folder with the fonts and the extracted sprites> <output folder>

The folder holds RoGSanSrfStd-UB.ttf (font/localize/ja, the same glyphs as the .otf) and, for zh, the client's
FOTC-arnewheib5heavy.otf (font/localize/zh); RoGSan lacks Traditional Chinese glyphs and FOTC lacks Latin accents.
English goes to <output folder>, every other language to <output folder>/<language>.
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
FESTIVAL_CAPSULE = 5010006  # EconomyTuning's "festival" capsule type
LANGUAGES = ("en", "ja", "es", "pt", "zh")
W, H = 770, 1010  # the rules pages
FONT_FILES = {"zh": "FOTC-arnewheib5heavy.otf"}
# The words that exist only in the pictures.
WORDS = {
    "en": dict(which="WHICH SIDE?", one="One choice for the whole event", arenas="NIGHT ARENAS",
               only="Only during the festival", crystals="CRYSTALS IN PLAY", hold="Hold the most at the end",
               win="WIN", lose="LOSE", points="+{}pt", every="Every match counts", team="for your team",
               capsule="FESTIVAL CAPSULE", featured="Featured discs", winners="Winning team", others="Other team",
               disc="{} disc", discs="{} discs"),
    "ja": dict(which="どっち派？", one="チーム選びはイベント中一度だけ", arenas="夜のステージ",
               only="フェス期間限定", crystals="登場するクリスタル", hold="最後に多く持っていれば勝利",
               win="勝ち", lose="負け", points="+{}pt", every="すべての試合が", team="チームのポイントに",
               capsule="フェスカプセル", featured="注目ディスク", winners="勝利チーム", others="敗北チーム",
               disc="ディスク{}枚", discs="ディスク{}枚"),
    "es": dict(which="¿DE QUÉ LADO?", one="Eliges una vez para todo el evento", arenas="ARENAS NOCTURNAS",
               only="Solo durante el festival", crystals="CRISTALES EN JUEGO", hold="Gana quien tenga más al final",
               win="VICTORIA", lose="DERROTA", points="+{} pts", every="Cada partida suma", team="para tu equipo",
               capsule="CÁPSULA DE FESTIVAL", featured="Discos destacados", winners="Equipo ganador",
               others="Otro equipo", disc="{} disco", discs="{} discos"),
    "pt": dict(which="DE QUE LADO?", one="Uma escolha para o evento todo", arenas="ARENAS NOTURNAS",
               only="Só durante o festival", crystals="CRISTAIS EM JOGO", hold="Vence quem tiver mais no fim",
               win="VITÓRIA", lose="DERROTA", points="+{} pts", every="Toda partida conta", team="para a sua equipe",
               capsule="CÁPSULA DO FESTIVAL", featured="Discos em destaque", winners="Equipe vencedora",
               others="Outra equipe", disc="{} disco", discs="{} discos"),
    "zh": dict(which="支持哪一邊？", one="整個活動只能選擇一次", arenas="雪夜場地",
               only="僅限祭典期間", crystals="場上水晶數量", hold="結束時持有較多者獲勝",
               win="勝利", lose="落敗", points="+{}點", every="每場對戰", team="都為隊伍加分",
               capsule="祭典膠囊", featured="精選光碟", winners="獲勝隊伍", others="其他隊伍",
               disc="{}張光碟", discs="{}張光碟"),
}
PSV = [line.split("|") for line in
       (Path(__file__).resolve().parents[1] / "config/i18n/masters.psv").read_text(encoding="utf-8").splitlines()
       if line and not line.startswith("#")]
LANG = "en"


def served(english):
    """The served translation of an English master text."""
    if LANG == "en":
        return english
    return next(row for row in PSV if row[0] == english)[("en", "ja", "es", "pt", "zh").index(LANG)]


def short_name(name):
    for affix in ("Team ", "Equipo ", "Equipe "):
        name = name.removeprefix(affix)
    return name.removesuffix("チーム").removesuffix("隊")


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
        path = str(FONTS / FONT_FILES.get(LANG, "RoGSanSrfStd-UB.ttf"))
        font = ImageFont.truetype(path, round(size * K))
        while width and self.draw.textlength(value, font=font) > width * K:
            size -= 1
            font = ImageFont.truetype(path, round(size * K))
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
        folder = OUT if LANG == "en" else OUT / LANG
        self.image.resize((self.w, self.h), Image.LANCZOS).save(folder / f"{name}.png", optimize=True)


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


def team_plate(team, width, height, size, y=.5, value=None):
    """A plain plate in the team's colour with its name. There is no drawn team art."""
    page = Page(width, height, rgb(team["color"]))
    page.text(width / 2, height * y, value or served(team["name"]), size, WHITE, 3, width * .84)
    return page


def versus(page, top, bottom, size):
    """Both teams' names side by side, split by a slanted line."""
    w, mid, lean = page.w, page.w / 2, (bottom - top) * .16
    page.poly([(0, top), (mid + lean, top), (mid - lean, bottom), (0, bottom)], rgb(LEFT["color"]))
    page.poly([(mid + lean, top), (w, top), (w, bottom), (mid - lean, bottom)], rgb(RIGHT["color"]))
    page.poly([(mid + lean - 7, top), (mid + lean + 7, top), (mid - lean + 7, bottom), (mid - lean - 7, bottom)], WHITE)
    cy, r = (top + bottom) / 2, size * 1.05
    page.text(w * .22, cy, served(LEFT["name"]), size, WHITE, 4, w * .34)
    page.text(w * .78, cy, served(RIGHT["name"]), size, WHITE, 4, w * .34)
    page.oval(mid - r, cy - r, mid + r, cy + r, YELLOW, 6)
    page.text(mid, cy, "VS", r * .95, INK)


def sprite(page, name, cx, cy, width):
    """One of the game's own pictures."""
    image = Image.open(FONTS / f"{name}.png").convert("RGBA")
    image = image.resize((round(width * K), round(image.height * width * K / image.width)), Image.LANCZOS)
    page.image.alpha_composite(image, (round(cx * K - image.width / 2), round(cy * K - image.height / 2)))
    page.draw = ImageDraw.Draw(page.image)


def crystals_page():
    words = WORDS[LANG]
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
    page.text(W / 2, 110, words["crystals"], 62, WHITE, 5, W - 90)
    page.slab(60, 840, 710, 940, INK, 30)
    page.text(W / 2, 890, words["hold"], 40, WHITE, width=560)
    return page


def draw_pictures():
    words = WORDS[LANG]
    for team in (LEFT, RIGHT):
        i = team["id"]
        team_plate(team, 420, 420, 58).save(f"thumbnail_team_select_{i}")
        # The results window draws it 330..640 wide with the team's share (485 at a tie) and 450 high, shows the middle 330
        # and lays the score bar over the lowest quarter of that.
        team_plate(team, 485, 450, 44, .47).save(f"thumbnail_team_banner_{i}")
        short = short_name(served(team["name"]))
        team_plate(team, 170, 70, 30, value=short).save(f"thumbnail_team_list_{i}")
        icon = Page(100, 100)
        icon.oval(2, 2, 98, 98, rgb(team["color"]), 3)
        icon.text(50, 51, short[0], 56, WHITE, 3)
        icon.save(f"thumbnail_team_icon_{i}")

    header = Page(910, 307, NIGHT)
    versus(header, 0, 256, 46)
    header.slab(235, 6, 675, 62, INK, 22)
    header.text(455, 34, served(EVENT["name"]).upper(), 38, YELLOW, width=360)
    header.rect(0, 256, 910, 307, INK)  # the client writes the dates here, in white
    header.save("thumbnail_detail")

    page = Page(W, H, NIGHT)
    versus(page, 150, 860, 58)
    page.text(W / 2, 80, words["which"], 74, YELLOW, 5, W - 60)
    page.text(W / 2, 935, words["one"], 38, WHITE, width=W - 20)
    page.save("thumbnail_rule_1")

    page = Page(W, H, NIGHT)
    town(page, 800, 11)
    page.snow(170, 3)
    page.slab(60, 60, 710, 170, INK, 34)
    page.text(W / 2, 115, words["arenas"], 66, YELLOW, width=540)
    page.slab(60, 840, 710, 940, YELLOW, 30)
    page.text(W / 2, 890, words["only"], 40, INK, width=560)
    page.save("thumbnail_rule_2")


    crystals_page().save("thumbnail_rule_3")
    crystals_page().save("thumbnail_battle_rule_1")

    page = Page(W, H, YELLOW)
    page.rays(W / 2, 480, (255, 236, 90, 255), 20)
    page.text(W / 2, 100, served("Earn points").upper(), 74, INK, width=W - 60)
    for y, word, points, fill in ((330, words["win"], EVENT["win_points"], (232, 46, 70)), (600, words["lose"], EVENT["loss_points"], (150, 180, 255))):
        page.slab(50, y - 105, 720, y + 105, INK, 50)
        page.text(210, y, word, 78, fill, width=200)
        page.text(510, y, words["points"].format(points), 96, WHITE, width=320)
    page.text(W / 2, 800, words["every"], 46, INK, width=W - 60)
    page.text(W / 2, 870, words["team"], 46, INK, width=W - 60)
    page.save("thumbnail_rule_4")

    page = Page(W, H, NIGHT)
    page.snow(120, 21)
    page.text(W / 2, 90, words["capsule"], 66, YELLOW, 5, W - 80)
    sprite(page, f"ui_goods_thumbnail_{FESTIVAL_CAPSULE}", W / 2, 290, 430)
    page.text(W / 2, 480, words["featured"], 40, WHITE, width=W - 60)
    for n, disc in enumerate(EVENT["featured_discs"]):
        sprite(page, f"ui_disc_thumbnail_{disc}", 90 + n * 147.5, 600, 136)
    for y, who, count, fill in ((770, words["winners"], EVENT["winner_discs"], YELLOW), (890, words["others"], EVENT["other_discs"], SNOW)):
        page.slab(60, y - 50, 710, y + 50, fill, 32)
        page.text(120, y, who, 42, INK, anchor="lm", width=330 if LANG == "en" else 305)
        page.text(650, y, words["discs" if count > 1 else "disc"].format(count), 42, INK, anchor="rm", width=200)
    page.save("thumbnail_rule_5")


for LANG in LANGUAGES:
    (OUT if LANG == "en" else OUT / LANG).mkdir(parents=True, exist_ok=True)
    draw_pictures()
    pictures = list((OUT if LANG == "en" else OUT / LANG).glob("*.png"))
    print(LANG, len(pictures), "pictures,", sum(p.stat().st_size for p in pictures) // 1024, "KB")
