#!/usr/bin/env python3
"""Small copies of tools/balance/icons for the public balance pages (embedded into the API).

Run after adding or replacing an icon: python3 scripts/generate_balance_web_icons.py
"""
from pathlib import Path

from PIL import Image

ROOT = Path(__file__).resolve().parent.parent
SOURCE = ROOT / "tools" / "balance" / "icons"
TARGET = ROOT / "src" / "KickFlight.BootstrapApi" / "BalanceUpdates" / "icons"
# Twice the largest size a page shows (88 CSS px).
MAX_SIZE = (192, 192)


def main() -> None:
    TARGET.mkdir(parents=True, exist_ok=True)
    sources = sorted([*SOURCE.glob("disc_*.png"), *SOURCE.glob("kicker_*.png")])
    for source in sources:
        with Image.open(source) as image:
            small = image.convert("RGBA")
            small.thumbnail(MAX_SIZE, Image.Resampling.LANCZOS)
            small.quantize(256, method=Image.Quantize.FASTOCTREE).save(TARGET / source.name, optimize=True)
    for stale in TARGET.glob("*.png"):
        if not (SOURCE / stale.name).exists():
            stale.unlink()
    print(f"{len(sources)} icons written to {TARGET}")


if __name__ == "__main__":
    main()
