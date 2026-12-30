#!/usr/bin/env python3
"""Compose the 770x1010 rule-help pages (one PNG per rule page and language).

The client asks for ui/localize/<language>/banner/battlerule/banner_battle_rule_<type>_<page> and draws its own title
and body over the picture from a single, language-less translation table; those strings are served empty, so the whole
page, text included, is in the picture. Text: assets/generated/help-banners/texts.json. Picture: a match screenshot per
page, assets/generated/help-banners/shots/<page>.png (provenance in shots.json). Font: Noto Sans CJK (SIL OFL), from the
system.

    .local/assets-venv/bin/python scripts/make-help-banner-art.py --out <dir>
"""
from __future__ import annotations

import argparse
import json
import re
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont, ImageOps

ROOT = Path(__file__).resolve().parents[1]
TEXTS = ROOT / "assets/generated/help-banners/texts.json"
SHOTS = TEXTS.with_name("shots")
FONT = Path("/usr/share/fonts/google-noto-sans-cjk-vf-fonts/NotoSansCJK-VF.ttc")
# Only the languages the players use; the other translations stay in texts.json if one is ever needed. "zh" is the
# client's only Chinese (LanguageType.TraditionalChinese, also picked on zh-CN devices), and its art is Traditional.
LANGUAGES = ("en", "es", "ja", "pt", "zh")
JAPANESE_ONLY = ("2_5", "3_6")
SIZE = (770, 1010)

BLACK, WHITE, YELLOW = (17, 17, 17, 255), (255, 255, 255, 255), (255, 220, 0, 255)


def font(size: int, language: str, weight: str = "Black") -> ImageFont.FreeTypeFont:
    # Face order of the variable collection: JP, KR, SC, TC, HK.
    face = {"ko": 1, "zh": 3}.get(language, 0)
    result = ImageFont.truetype(str(FONT), size, index=face)
    # By axis value, not set_variation_by_name: the named instance leaves the advances of the default weight, which
    # crowds the letters and throws accents off.
    result.set_variation_by_axes([{"Bold": 700, "Black": 900}[weight]])
    return result


def wrap(draw, text: str, face, width: int, language: str) -> list[str]:
    """Greedy wrap: by word, or by character for Japanese and Chinese (never starting a line with punctuation)."""
    if language == "zh":
        # Break between clauses when each one fits a line, so no word is split and no line holds two leftover characters.
        clauses = re.findall(r"[^。，]+[。，]?", text)
        if all(draw.textlength(clause, font=face) <= width for clause in clauses):
            lines = [""]
            for clause in clauses:
                if not lines[-1] or draw.textlength(lines[-1] + clause, font=face) <= width:
                    lines[-1] += clause
                else:
                    lines.append(clause)
            return lines
    by_character = language in ("ja", "zh")
    tokens = list(text) if by_character else text.split(" ")
    joiner = "" if by_character else " "
    lines = [""]
    for token in tokens:
        candidate = lines[-1] + (joiner if lines[-1] else "") + token
        if draw.textlength(candidate, font=face) <= width or not lines[-1] or token in "、。，．！？：；%％）」":
            lines[-1] = candidate
        else:
            lines.append(token)
    return lines


def text_block(draw, title: str, body: str, language: str) -> None:
    size = 60
    while draw.textlength(title, font=font(size, language)) > 710:
        size -= 2
    draw.text((385, 70), title, font=font(size, language), fill=BLACK, anchor="mm")
    draw.polygon([(255, 116), (525, 116), (515, 128), (245, 128)], fill=YELLOW)
    size = 36
    while True:
        face = font(size, language, "Bold")
        lines = wrap(draw, body, face, 690, language)
        if len(lines) <= 3 and all(draw.textlength(line, font=face) <= 710 for line in lines):
            break
        size -= 2
    top = 205 - (len(lines) - 1) * (size * 0.7)
    for index, line in enumerate(lines):
        draw.text((385, top + index * size * 1.4), line, font=face, fill=BLACK, anchor="mm")


def photo(page, source: Path) -> None:
    """The screenshot, scaled to fill a rounded frame under the text."""
    box = (30, 285, 740, 985)
    size = (box[2] - box[0], box[3] - box[1])
    scaled = ImageOps.fit(Image.open(source).convert("RGBA"), size, Image.LANCZOS)
    mask = Image.new("L", size, 0)
    ImageDraw.Draw(mask).rounded_rectangle([0, 0, size[0] - 1, size[1] - 1], radius=28, fill=255)
    page.paste(scaled, box[:2], mask)
    ImageDraw.Draw(page).rounded_rectangle(box, radius=28, outline=YELLOW, width=8)


def render(key: str, language: str, texts: dict) -> Image.Image:
    page = Image.new("RGBA", SIZE, WHITE)
    title, body = texts[key][language]
    text_block(ImageDraw.Draw(page), title, body, language)
    photo(page, SHOTS / f"{key}.png")
    # 256 colours: the bundles (lossless RGBA32 + LZ4) come out about a third the size.
    return page.convert("RGB").quantize(256, dither=Image.Dither.NONE).convert("RGBA")


def pages(language: str) -> list[str]:
    texts = json.loads(TEXTS.read_text(encoding="utf-8"))
    return [key for key in texts if not key.startswith("_") and (language == "ja" or key not in JAPANESE_ONLY)]


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--languages", default=",".join(LANGUAGES))
    args = parser.parse_args()
    if not FONT.is_file():
        raise SystemExit(f"missing font {FONT} (install Noto Sans CJK)")
    texts = json.loads(TEXTS.read_text(encoding="utf-8"))
    count = 0
    for language in args.languages.split(","):
        (args.out / language).mkdir(parents=True, exist_ok=True)
        for key in pages(language):
            render(key, language, texts).save(args.out / language / f"banner_battle_rule_{key}.png")
            count += 1
    print(f"composed {count} pages into {args.out}")


if __name__ == "__main__":
    main()
