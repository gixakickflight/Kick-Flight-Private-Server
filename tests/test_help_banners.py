"""Every rule-help page the client can ask for is in the title catalog, so the server may blank its strings
(HelpBanners.cs) for these languages."""
import json
from pathlib import Path

REPO = Path(__file__).resolve().parents[1]
LANGUAGES = ("en", "es", "ja", "pt", "zh")  # the languages the players use
# Battle rule type -> pages (ResourceUtil.GetBannerBattleRulePath; 4 is King of the Hill via hooks_koth_ui.c).
PAGES = {1: 4, 2: 4, 3: 5, 4: 3}
JAPANESE_EXTRA = {2: 5, 3: 6}


def expected():
    for language in LANGUAGES:
        for rule, pages in PAGES.items():
            if language == "ja":
                pages = JAPANESE_EXTRA.get(rule, pages)
            for page in range(1, pages + 1):
                yield language, rule, page


def test_every_page_is_in_the_catalog_with_its_file():
    entries = json.loads((REPO / "config/resources/title-minimum.json").read_text(encoding="utf-8-sig"))["entries"]
    by_name = {name: entry for entry in entries for name in entry["names"]}
    missing = []
    for language, rule, page in expected():
        name = f"ui/localize/{language}/banner/battlerule/banner_battle_rule_{rule}_{page}.unity3d"
        if name not in by_name or not (REPO / by_name[name]["sourcePath"]).is_file():
            missing.append(name)
    assert not missing


def test_texts_cover_every_page():
    texts = json.loads((REPO / "assets/generated/help-banners/texts.json").read_text(encoding="utf-8"))
    assert all(language in texts[f"{rule}_{page}"] for language, rule, page in expected())
