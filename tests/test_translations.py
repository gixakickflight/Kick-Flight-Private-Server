#!/usr/bin/env python3
"""Every player-visible text exists in ja/es/pt/zh, keeps its placeholders and tags, and is not a stub."""
import contextlib
import importlib.util
import io
import json
import re
import shutil
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
I18N = ROOT / "config" / "i18n"
LANGUAGES = ("ja", "es", "pt", "zh")
TOKEN = re.compile(r"\{\d+(?::[^}]*)?\}|</?(?:color|size|b|i)(?:=[^>]*)?>")

# Keys whose real meaning is not known (help pages of modes nobody can open); they stay as generated English.
UNRESOLVED = re.compile(r"^(battleRuleDescription\.(festival.*|flagBattle|scramble50.*)|error\.message\.invalidSpd|remainDateTimeFormat\..*|replay\.zip|tutorial\.usm)$")

# Master columns the server translates; proper names (discs) and ids (stamps, ranks, fields) are not listed.
MASTER_COLUMNS = {
    "masters_kicker": ("name", "shortName", "nameSpelling", "voiceActorName", "cv"),
    "masters_kicker_costume": ("costumeName",),
    "masters_kicker_detail": (
        "kickerIntroductionText", "profileText", "profile",
        "kickerSkillName", "kickerSkillShortText", "kickerSkillLongText", "kickerSkillDescription",
        "specialSkillName", "specialSkillShortText", "specialSkillLongText", "specialSkillDescription",
        "kickerAbilityName", "kickerAbilityShortText", "kickerAbilityLongText", "abilityName", "abilityDescription"),
    "masters_battle_rule": ("name", "seasonName", "festivalName"),
    "masters_battle_rule_parameter": ("description", "subRuleName"),
    "masters_battle_replay_channel": ("name",),
    "masters_chat_room": ("name",),
    "masters_gear": ("name",),
    "masters_gear_skill": ("name",),
    "masters_skill": ("description",),
    "masters_gacha_group": ("name", "informationText", "noticeText"),
    "masters_honor": ("name",),
    "masters_disc_gacha": ("lotteryDiscRarityGroupName",),
    "masters_guardian_balance": ("name",),
}
INTERNAL_SKILL = re.compile(r"Guardian\.skillId")


def generator():
    spec = importlib.util.spec_from_file_location("generate_translations", ROOT / "scripts" / "generate_translations.py")
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def load(name):
    return json.loads((ROOT / "config" / f"{name}.json").read_text(encoding="utf-8"))


def psv(pattern, width):
    rows = []
    for path in sorted(I18N.glob(pattern)):
        for number, line in enumerate(path.read_text(encoding="utf-8").split("\n"), 1):
            if not line or line.startswith("# "):
                continue
            cells = line.split("|")
            assert len(cells) == width, f"{path.name}:{number}: {len(cells)} columns"
            rows.append([c.replace("\\n", "\n") for c in cells])
    return rows


def tokens(text):
    return sorted(TOKEN.findall(text))


class UiTextTest(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        rows = psv("ui*.psv", 6) + psv("official.psv", 6)
        cls.rows = {r[0]: r[1:] for r in rows}
        assert len(cls.rows) == len(rows), "a key appears twice"
        cls.english = {r["key"]: r["text"] for r in load("masters_translation")}
        cls.koth = {r["key"]: r["text"] for r in load("koth_translation")}

    def test_every_key_is_translated(self):
        missing = [k for k in [*self.english, *self.koth]
                   if not UNRESOLVED.match(k) and (k not in self.rows or not all(self.rows[k][1:]))]
        self.assertEqual(missing, [])

    def test_english_master_matches_the_tables(self):
        stale = [k for k, r in self.rows.items() if r[0] and not k.startswith("koth.") and self.english.get(k) != r[0]]
        self.assertEqual(stale, [], "rerun scripts/generate_translations.py")

    def test_placeholders_and_tags_match_english(self):
        bad = []
        for key, (_, *translated) in self.rows.items():
            english = self.english.get(key, self.koth.get(key))
            if english is None or key.startswith("datetimeFormat.") or key.startswith("leftDatetimeFormat."):
                continue
            for language, text in zip(LANGUAGES, translated):
                # The game's own translations sometimes drop or add a tag; only ours are held to English.
                if tokens(text) != tokens(english) and key not in self.official_keys():
                    bad.append((key, language, english, text))
        self.assertEqual(bad, [])

    @staticmethod
    def official_keys():
        return {r[0] for r in psv("official.psv", 6)}

    def test_no_stub_text(self):
        for key, text in self.english.items():
            # Rule help pages may be blanked on purpose where a banner replaces them.
            if key not in generator().intentional_blanks():
                self.assertTrue(text.strip(), key)
            self.assertNotEqual(text.strip().lower(), "text", key)
        for key in ("common.possession", "battleRule.openRuleText2", "battleRule.openRuleText3", "present.countAttention",
                    "inGameTutorial.startDescriptionFormat", "inGameTutorial.endDescriptionFormat"):
            for text in [self.english[key], *self.rows[key][1:]]:
                self.assertNotIn("{0}", text, key)

    def test_brand_strings(self):
        self.assertEqual(self.english["common.copy"], "©Fenix")
        self.assertEqual(self.english["common.dataSize"], "Data size")


class MasterTextTest(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        rows = psv("masters.psv", 5)
        cls.rows = {r[0]: r[1:] for r in rows}
        assert len(cls.rows) == len(rows), "an English text appears twice"

    def test_every_master_text_is_translated(self):
        missing = set()
        for table, columns in MASTER_COLUMNS.items():
            for row in load(table):
                for column in columns:
                    text = row.get(column)
                    if isinstance(text, str) and text and not INTERNAL_SKILL.search(text):
                        if not re.fullmatch(r"STP\d+", text) and text not in self.rows:
                            missing.add((table, text))
        for entry in load("badge_rule_catalog")["entries"]:
            if entry.get("name") and entry["name"] not in self.rows:
                missing.add(("badge", entry["name"]))
        self.assertEqual(sorted(missing), [])

    def test_translations_are_complete_and_keep_placeholders(self):
        for english, translated in self.rows.items():
            for text in translated:
                self.assertTrue(text.strip(), english)
                self.assertEqual(tokens(text), tokens(english), english)


# Reviewed values that are meant to read the same as English. Anything else identical is untranslated text.
PROPER_NAMES = re.compile(
    r"^(Tsubame|Ruriha|Coco|Kite|Owlbert|Pitophy|Grenhawk|Anna|Jay|Yuyan|Diatrius|Buzzy Big|Hitagi|Sid"
    r"|Coco Guamrail|Anna Starling|Fenix|Kick-Flight|Anarchy in the KF|Aeroheads"  # kickers, brand, channels
    r"|(CV: )?(Yuma Uchida|Ayane Sakura|Hiromi Igarashi|Kaito Ishikawa|Nobuhiko Okamoto|Shizuka Ishigami"
    r"|Tomokazu Sugita|Saori Hayami|Hiroyuki Yoshino|Koki Uchiyama|Hiroki Yasumoto|Subaru Kimura|Houko Kuwashima"
    r"|Showtaro Morikubo|Azumi Waki|Yuki Kuwahara|Kouki Uchiyama|Mutsumi Tamura|Miku Ito|Shizuka Ito"
    r"|Yu Kobayashi|Tetsu Inada|Rika Tachibana)"  # voice actors
    r"|Div\.1|\d+cm)$")
ALLOWED_KEYS = {
    "all": {"common.copy", "dataTransfer.loginSelectGameCenter", "dataTransfer.loginSelectGooglePlay",
            "dataTransfer.registerSelectGameCenter", "dataTransfer.registerSelectGooglePlay",
            "datetimeFormat.hour", "datetimeFormat.month", "leftDatetimeFormat.hm", "leftDatetimeFormat.hms",
            "leftDatetimeFormat.ms", "ranking.world", "socialGiftee.tweetTag"},
    # The game's own ja/zh wording keeps these in English.
    "ja": {"common.loading", "common.ok", "common.tips", "common.characterVoiceFormat", "gacha.discSystem",
           "gacha.newDisc", "gacha.skip"},
    "zh": {"common.loading", "common.ok", "common.tips", "common.officialTwitter", "gacha.discSystem",
           "gacha.newDisc", "gacha.skip"},
    # Words that are the same in the language.
    "es": {"common.officialTwitter", "error.title.chatRoomCommentMaxLength", "error.title.chatRoomCommentMinLength",
           "error.title.chatRoomCommentNgWord", "error.title.invalidSpd", "ranking.local"},
    "pt": {"common.menuTitle", "common.ok", "common.officialTwitter", "error.title.chatRoomCommentMaxLength",
           "error.title.chatRoomCommentMinLength", "error.title.chatRoomCommentNgWord", "ranking.local"},
}
# Abbreviations and loanwords that are the correct word on screen. Mode and match type names never belong here.
_SKILL_TYPES = {f"{p}.{t}" for p in ("skillCategoryType", "type") for t in ("attack", "buff", "heal", "move", "trap", "warp")}
_STATS = {"common.levelTitle", "common.up", "common.skillGaugeMax", "sort.attack", "sort.level", "sortType.attack", "sortType.level"}
_LOAN = {"battle.single", "matching.single", "common.chat", "common.kicker", "common.social", "common.sum",
         "common.tutorial", "conditionType.panda", "missionListType.festival", "weaponType.japaneseSword",
         "weaponType.nunchaku", "weaponType.throwingStar", "{0}pt"} | {f"common.battlePlayerCount{n}vs{n}" for n in range(1, 5)}
for _language, _keys in {
        "all": {"common.mvp", "inGameTutorial.moveDistanceUnit",
                "common.info"},  # only the 60x60 round info button shows it
        "ja": _SKILL_TYPES | _STATS | {"battleSummary.mvpCount", "setting.bgm", "setting.se", "sortType.hp"},
        "zh": _SKILL_TYPES | _STATS | {"sort.hp", "sortType.hp"},
        "es": _LOAN | {"battleSummary.mvpCount", "sort.hp", "sortType.hp"},
        "pt": _LOAN | {"battleSummary.mvpCount", "sort.hp", "sortType.hp", "common.offline", "common.online",
                       "common.replay", "weaponType.drone", "weaponType.laser", "type.buff",
                       "skillCategoryType.buff"}}.items():
    ALLOWED_KEYS[_language] |= _keys
for _language in ("es", "pt"):
    ALLOWED_KEYS[_language].add("common.copyright")  # "Copyright" by the user's choice: the full term is too long
MODE_NAMES = ("Scramble", "Flag Flight", "Flag Battle", "Rapid Ball", "King of the Hill",
              "Regular Match", "Ranked Match", "Custom Match", "Season Match", "Fenix Festival")
LETTERS = re.compile("[A-Za-z]")


class UntranslatedTextTest(unittest.TestCase):
    def test_no_translation_is_left_in_english(self):
        left = []
        served = {r["key"]: r["text"] for name in ("masters_translation", "koth_translation") for r in load(name)}
        for row in psv("ui*.psv", 6) + psv("official.psv", 6):
            # An empty en column means "the English master row"; compare with what is actually served.
            key, english = row[0], row[1] or served.get(row[0], "")
            for language, text in zip(LANGUAGES, row[2:]):
                if (text == english and LETTERS.search(english)
                        and key not in ALLOWED_KEYS["all"] | ALLOWED_KEYS[language]):
                    left.append((key, language, english))
        for english, *translated in psv("masters.psv", 5):
            for language, text in zip(LANGUAGES, translated):
                if text == english and LETTERS.search(english) and not PROPER_NAMES.match(english):
                    left.append(("masters", language, english))
        self.assertEqual(left, [])

    def test_no_translation_keeps_an_english_mode_name(self):
        left = []
        for rows, first in ((psv("ui*.psv", 6) + psv("official.psv", 6), 2), (psv("masters.psv", 5), 1)):
            for row in rows:
                left += [(row[0], name) for text in row[first:] for name in MODE_NAMES if name in text]
        self.assertEqual(left, [])


# Names that Scramble and Rapid Ball had before; they must not come back in anything a player reads.
OLD_MODE_NAMES = ("crystal scramble", "クリスタルスクランブル", "disputa de cristales", "disputa de cristais", "水晶爭奪戰", "balón veloz", "balon veloz")
PLAYER_TEXT_SOURCES = (
    "config/i18n/*.psv", "config/masters_*.json", "config/koth_translation.json", "config/badge_rule_catalog.json",
    "src/KickFlight.BootstrapApi/*.cs", "scripts/generate_translations.py", "assets/generated/help-banners/texts.json")


class RenamedModeTest(unittest.TestCase):
    def test_old_mode_names_are_gone(self):
        found = []
        for pattern in PLAYER_TEXT_SOURCES:
            for path in ROOT.glob(pattern):
                for number, line in enumerate(path.read_text(encoding="utf-8-sig").split("\n"), 1):
                    if path.suffix == ".cs":
                        line = re.split(r"(?:^|\s)//", line)[0]  # comments are not player text
                    found += [(path.name, number, old) for old in OLD_MODE_NAMES if old in line.lower()]
        self.assertEqual(found, [])

    def test_spanish_calls_ranked_matches_clasificatoria(self):
        for pattern, width in (("ui*.psv", 6), ("official.psv", 6), ("masters.psv", 5)):
            for row in psv(pattern, width):
                text = row[width - 3].lower().replace("\n", " ")
                for old in ("partida de rango", "batalla de rango", "la de rango"):
                    self.assertNotIn(old, text, row[0])

    def test_spanish_and_portuguese_spellings_stay_apart(self):
        for pattern, width in (("ui*.psv", 6), ("official.psv", 6), ("masters.psv", 5)):
            for row in psv(pattern, width):
                self.assertNotIn("Barulho", row[width - 3], row[0])
                self.assertNotIn("Barullo", row[width - 2], row[0])


class ExchangeShopTextTest(unittest.TestCase):
    """The client's Kick Point exchange keys describe the only goods-shop product, which costs Jet Coin."""

    def rows(self):
        return {r[0]: r[1:] for r in psv("ui*.psv", 6)}

    def test_exchange_popups_name_jet_coin(self):
        rows = self.rows()
        for key in ("exchangeConfirm.message", "common.lackKickPoint"):
            english, japanese, spanish, portuguese, chinese = rows[key]
            self.assertIn("ジェットコイン", japanese, key)
            for text in (english, spanish, portuguese, chinese):
                self.assertIn("Jet Coin", text, key)
                self.assertNotIn("Kick P", text, key)

    def test_limit_label_reads_as_unlimited(self):
        # The client draws this label without a number; no listed product has a purchase limit.
        self.assertEqual(self.rows()["exchange.limit"], ["No limit", "無制限", "Sin límite", "Sem limite", "無上限"])

    def test_gear_equip_confirmation_fits_one_line(self):
        # GearSetConfirmWindow shows one line only; "¿Equipar este engranaje?" was cut after "este".
        for text in self.rows()["gear.setConfirm"][1:]:
            self.assertLessEqual(len(text), 13, text)


class IntentionalBlankTest(unittest.TestCase):
    def test_generator_keeps_listed_blank_rows_blank(self):
        module = generator()
        listed = "battleRuleDescription.scramble1"
        unlisted = "common.copy"
        self.assertIn(listed, module.intentional_blanks())
        with tempfile.TemporaryDirectory() as temp:
            master, koth = Path(temp, "masters_translation.json"), Path(temp, "koth_translation.json")
            rows = load("masters_translation")
            for row in rows:
                if row["key"] in (listed, unlisted):
                    row["text"] = ""
            master.write_text(json.dumps(rows), encoding="utf-8")
            shutil.copy(module.KOTH_MASTER, koth)
            module.MASTER, module.KOTH_MASTER = master, koth
            with contextlib.redirect_stdout(io.StringIO()):
                module.main()
            texts = {r["key"]: r["text"] for r in json.loads(master.read_text(encoding="utf-8"))}
        self.assertEqual(texts[listed], "")
        self.assertNotEqual(texts[unlisted], "")


class CodeTextTest(unittest.TestCase):
    """Player-facing sentences the server writes itself: mission titles, the festival and refused spends."""

    def test_every_server_written_text_is_translated(self):
        rows = {r[0] for r in psv("masters.psv", 5)}
        source = ROOT / "src/KickFlight.BootstrapApi"
        read = lambda name: (source / name).read_text(encoding="utf-8")
        texts = set(re.findall(r'new\("mission\.[^"]+", \d+, \w+, \w+, "([^"]+)"', read("Otomo/EconomyMissions.cs")))
        texts.update(re.findall(r'BuildupRefused\(context, "([^"]+)"\)', read("DemoSessionApi.cs")))

        event = json.loads((ROOT / "config/festival_settings.json").read_text(encoding="utf-8"))
        texts.update([event["name"], event["theme"]])
        texts.update(team["name"] for team in event["teams"])
        texts.update(text for page in event["rules"] for text in page.values())
        code = read("FestivalEvent.cs")
        texts.update(re.findall(r'yield return \("[\w.]+", "([^"]+)"\)', code))

        catalog = load("badge_rule_catalog")["entries"]
        kinds = {"battle_count", "registration_complete", "login_days", "wins_total", "kicker_wins", "mode_wins",
                 "queue_wins", "mvp_count", "rank", "win_streak", "disc_upgrades", "stat_total"}
        for entry in catalog:
            rule = entry.get("requirements") or {}
            if rule.get("kind") in kinds and (rule.get("target") or 0) > 0:
                title = (entry.get("description") or "").removeprefix("Recognizes the listed achievement: ").strip()
                texts.add(title or entry["name"])

        self.assertGreater(len(texts), 150)
        self.assertEqual(sorted(texts - rows), [])


if __name__ == "__main__":
    unittest.main()
