#!/usr/bin/env python3
"""Complete config/masters_translation.json with every key the client looks up.

Why: `LocalizeText` / `LocalizeTextMeshPro` components in the UI prefabs and `LocalizeManager.GetText(Enum)`
resolve their text through `MasterManager.TranslationMaster.GetText(key)`; a key that is not in the served
Translation master renders as an EMPTY string. The master we serve was hand-made (536 rows, 300+ of them
"Xxx: {0}" placeholders), so the settings window, most menus and the disc type labels (ATK/TRAP/MOVE/HEAL/BUFF/WARP
= `skillCategoryType.<value>`) came out blank.

Key sources (all merged here):
  * docs/localize_keys.json - the `TranslationInfo._key` of the LocalizeText / LocalizeTextMeshPro / SkewedText
    components in the APK's UI prefabs (extracted from assets/bin/Data/data.unity3d with UnityPy: MonoBehaviours
    whose m_Script is LocalizeText 268 / LocalizeTextMeshPro 544 / SkewedText 3281, length-prefixed strings that
    look like `section.name`);
  * ENUM_KEYS - LocalizeManager.GetText(Enum) builds `<TypeName first-lower>.<ValueName first-lower>` for the 13 enums
    passed to it (PoseDirectionType, PresentListType, SortType, RoleType, MissionListType, GearColorType, ConditionType,
    WeaponType, SkillCategoryType, BattleRuleType, AttackDistanceType, AttackType, AttributeType);
  * code literals of libil2cpp (`section.name` strings in stringliteral.json) whose section already exists in one of
    the two lists above.

Texts: TEXTS below for the screens people actually read (settings, menus, disc types, enum names); everything else
falls back to the key's last segment split into words ("nameEditWarning" -> "Name Edit Warning"), which is also what
replaces the old "Xxx: {0}" placeholders (a `{0}` is kept only when the key says it is a format). Existing real
translations are never touched. Rerun after editing TEXTS:

    python scripts/generate_translations.py

Japanese, Spanish and Portuguese live in config/i18n/*.psv (key|en|ja|es|pt); their `en` column, when filled, is
copied into the English table here. The server overlays the other three per client language (MasterLocalization).

The same run writes the KotH texts to config/koth_translation.json (never into the main table, which is served
even with KotH switched off).
"""
import json
import re
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
MASTER = ROOT / "config" / "masters_translation.json"
KOTH_MASTER = ROOT / "config" / "koth_translation.json"
PREFAB_KEYS = ROOT / "docs" / "localize_keys.json"
I18N = ROOT / "config" / "i18n"
LITERALS = ROOT.parent / "Kick-Flight-Assets" / "server_revival_analysis" / "il2cpp" / "stringliteral.json"

ENUM_KEYS = {
    "poseDirectionType": ["Default", "Right", "Left", "Up", "Down"],
    "presentListType": ["None", "Limited", "Unlimited", "History"],
    "sortType": ["Default", "Level", "Rarity", "Attack", "Hp", "Amount", "Get", "KickerCompatibility", "CoolTime"],
    "roleType": ["Speed", "Support", "Attack", "Tank"],
    "missionListType": ["None", "Daily", "Limited", "Badge", "Season", "Festival"],
    "gearColorType": ["Red", "Green", "Yellow", "Blue", "White"],
    "conditionType": ["None", "AttackRate", "SpeedRate", "DefenseRate", "DamageRate", "Poison", "Paralysis", "Burn", "Stun",
                      "Silent", "Drain", "Regeneration", "Inhale", "BlowoffCollider", "Restrainted", "Restraint", "Prison",
                      "Dot", "Smog", "SmogDisturb", "SmogProtection", "Gravity", "Confusion", "PullIn", "Stealth", "Panda",
                      "ShieldForward", "ShieldAll", "AttackSpeedRate", "RocketLauncherTarget", "AutoMove",
                      "BoostHealSpeedRate", "SpecialSkillGaugeRate", "OneShotKiller"],
    "weaponType": ["Sword", "TwoGuns", "Hammer", "ThrowingStar", "Drone", "RocketLauncher", "Gun", "PunchGlove", "Bowgun",
                   "Shield", "Bat", "Nunchaku", "JapaneseSword", "Laser"],
    "skillCategoryType": ["Attack", "Heal", "Buff", "Trap", "Warp", "Move"],
    "battleRuleType": ["Scramble50", "FlagBattle", "BallShoot", "Trial"],
    "attackDistanceType": ["Short", "Long"],
    "attackType": ["WeaponDirect", "WeaponBullet", "Skill", "KickerSkill", "SpecialSkill", "Condition", "TrapSkill",
                   "SummonTrapAttack", "Ability", "DashAttack"],
    "attributeType": ["None", "Fire", "Water", "Wind"],
}

TEXTS = {
    # TitleMaintenanceWindow outside the Title scene (a 503 maintenance answer from the API)
    "error.maintenanceTitle": "Maintenance",
    "error.maintenanceDescription": "The server is under maintenance. Please try again in a few minutes.",
    # Forced-update window (a 1400 answer from the API when x-app-application-version is below the minimum)
    "error.title.forceUpdateToTitle": "Update required",
    "error.message.forceUpdateToTitle": "A new version of Kick Flight is available. Download it from kick-flight-fenix.us.ci and install it to keep playing.",
    # disc type labels (SkillCategoryTypeExtensions.GetName) and the disc list filter
    "skillCategoryType.attack": "ATK", "skillCategoryType.heal": "HEAL", "skillCategoryType.buff": "BUFF",
    "skillCategoryType.trap": "TRAP", "skillCategoryType.warp": "WARP", "skillCategoryType.move": "MOVE",
    "type.all": "All", "type.attack": "ATK", "type.heal": "HEAL", "type.buff": "BUFF", "type.trap": "TRAP",
    "type.warp": "WARP", "type.move": "MOVE",
    "attackDistanceType.short": "Short range", "attackDistanceType.long": "Long range",
    "roleType.speed": "Speed", "roleType.support": "Support", "roleType.attack": "Attack", "roleType.tank": "Tank",
    "attributeType.none": "None", "attributeType.fire": "Fire", "attributeType.water": "Water", "attributeType.wind": "Wind",
    "weaponType.sword": "Sword", "weaponType.twoGuns": "Twin guns", "weaponType.hammer": "Hammer",
    "weaponType.throwingStar": "Shuriken", "weaponType.drone": "Drone", "weaponType.rocketLauncher": "Rocket launcher",
    "weaponType.gun": "Gun", "weaponType.punchGlove": "Gauntlets", "weaponType.bowgun": "Bowgun", "weaponType.shield": "Shield",
    "weaponType.bat": "Bat", "weaponType.nunchaku": "Nunchaku", "weaponType.japaneseSword": "Katana", "weaponType.laser": "Laser",
    "battleRuleType.scramble50": "Scramble", "battleRuleType.flagBattle": "Flag Flight",
    "battleRuleType.ballShoot": "Rapid Ball", "battleRuleType.trial": "Trial",
    "sortType.default": "Default", "sortType.level": "Lv", "sortType.rarity": "Rarity", "sortType.attack": "ATK",
    "sortType.hp": "HP", "sortType.amount": "Owned", "sortType.get": "Obtained", "sortType.kickerCompatibility": "Kicker match",
    "sortType.coolTime": "Cooldown",
    "sort.switchTitle": "Sort", "sort.displayOrder": "Order", "sort.hp": "HP", "sort.rarity": "Rarity", "sort.amount": "Owned",
    "sort.default": "Default", "sort.attack": "ATK", "sort.level": "Lv",
    "filter.title": "Filter", "filter.rarity": "Rarity", "filter.attribute": "Attribute", "filter.type": "Type", "rarity.all": "All",
    "conditionType.poison": "Poison", "conditionType.paralysis": "Paralysis", "conditionType.burn": "Burn",
    "conditionType.stun": "Stun", "conditionType.silent": "Skill seal", "conditionType.regeneration": "Regeneration",
    "conditionType.attackRate": "ATK change", "conditionType.speedRate": "Speed change", "conditionType.damageRate": "Damage cut",
    "conditionType.defenseRate": "DEF change", "conditionType.drain": "Drain", "conditionType.stealth": "Stealth",
    "conditionType.shieldForward": "Front shield", "conditionType.shieldAll": "Shield", "conditionType.confusion": "Confusion",
    "conditionType.prison": "Prison", "conditionType.gravity": "Gravity", "conditionType.inhale": "Vortex",
    "conditionType.oneShotKiller": "One-shot", "conditionType.panda": "Panda", "conditionType.autoMove": "Auto move",
    "conditionType.boostHealSpeedRate": "Boost recovery", "conditionType.specialSkillGaugeRate": "SS gauge",
    "conditionType.attackSpeedRate": "Attack speed",
    "attackType.weaponDirect": "Basic attack", "attackType.weaponBullet": "Basic attack", "attackType.skill": "Disc",
    "attackType.kickerSkill": "Kicker Skill", "attackType.specialSkill": "Special Skill", "attackType.condition": "Status effect",
    "attackType.trapSkill": "Trap", "attackType.summonTrapAttack": "Turret", "attackType.ability": "Passive",
    "attackType.dashAttack": "Dash attack",
    # settings window (OutGameSettingWindow / InGameSettingWindow / Setting*CategoryView)
    "setting.title": "Settings", "setting.battle": "Battle", "setting.graphics": "Graphics", "setting.sound": "Sound",
    "setting.textChat": "Text chat", "setting.execute": "Apply", "setting.exit": "Quit",
    "setting.battleControlDefault": "Default", "setting.battleControlReverse": "Reversed",
    "setting.dominantLeftHand": "Left-handed", "setting.dominantRightHand": "Right-handed",
    "setting.graphicsLow": "Low", "setting.graphicsMiddle": "Medium", "setting.graphicsHigh": "High", "setting.graphicsCustom": "Custom",
    "setting.exitTraining": "Quit training", "setting.exitTrainingTitle": "Quit training?",
    "setting.exitTrial": "Quit trial", "setting.exitTrialTitle": "Quit trial?", "setting.trialSettingTitle": "Trial settings",
    "setting.exitTutorial": "Quit tutorial", "setting.exitTutorialTitle": "Quit tutorial?",
    "setting.exitReplay": "Quit replay", "setting.exitReplayTitle": "Quit replay?",
    # Trial settings window row labels (SkewedText components of TrialSettingWindow; were never extracted)
    "setting.infinitySkill": "Infinite cooldowns", "setting.activeGuardian": "Guardian",
    "setting.enemySpMax": "Fill enemy SP",
    "setting.assistKickTurn": "Assist kick turn", "setting.flickSensitivity": "Flick sensitivity",
    "setting.moveAttackFreeCurve": "Charge turn rate", "setting.swipeSensitivity": "Swipe sensitivity",
    "setting.dominantHand": "Dominant hand", "setting.tapLockOn": "Tap lock-on",
    "setting.reverseVerticalSwipe": "Reverse vertical swipe", "setting.reverseVerticalFlick": "Reverse vertical flick",
    "setting.reverseHorizontalSwipe": "Reverse horizontal swipe", "setting.reverseHorizontalFlick": "Reverse horizontal flick",
    "setting.graphicsAntiAliasing": "Anti-aliasing", "setting.graphicsBloom": "Bloom", "setting.graphicsBlur": "Blur",
    "setting.graphicsDof": "Depth of field", "setting.graphicsResolutin": "Resolution",
    "setting.graphicsShadow": "Shadows", "setting.graphicsStencil": "Stencil mask",
    "setting.bgm": "BGM", "setting.se": "SE", "setting.voice": "Voice", "setting.vibration": "Vibration",
    "cacheClear.description": "Delete the downloaded game data. It will be downloaded again the next time you play.",
    "common.cacheClear": "Clear cache", "common.language": "Language", "common.languageChangeTitle": "Change language",
    "language.change": "Change language", "languageChangeConfirm.description": "Change the language? The game will restart.",
    "tutorial.graphicSettingDescription": "You can change the graphics quality in Settings.",
    # main menus / common
    "common.menuOtherTitle": "Other", "common.battleMode": "Battle mode", "common.battlePlayerCount": "{0} players",
    "common.start": "Start", "common.playStart": "Play", "common.live": "Live", "common.watching": "Watching",
    "common.watchAr": "AR view", 
    # Named by client usage, not by key: common.copy labels only the title screen's copyright texts, and the
    # client formats common.dataSize as "<text>:<size>MB".
    "common.copy": "©Fenix", "common.dataSize": "Data size",
"common.search": "Search", "common.sort": "Sort", "common.social": "Social",
    "common.exchange": "Exchange", "common.up": "UP", "common.sum": "Total", "common.stage": "Stage", "common.scout": "Scout",
    "common.newTitle": "NEW", "common.agree": "Agree", "common.disagree": "Disagree", "common.termsOfServiceAgree": "I agree to the Terms of Service",
    "common.privacyPolicyAgree": "I agree to the Privacy Policy", "common.paid": "Paid", "common.tweet": "Tweet",
    "common.officialTwitter": "Official Twitter", "common.facebookAuth": "Facebook login", "common.purchaseAlert": "Purchase alert",
    "common.premiumMemberBonus": "Premium bonus", "common.confirmPurchase": "Confirm purchase",
    "common.kickerPurchaseConfirm": "Buy this Kicker?", "common.kickerPurchaseExecute": "Buy",
    "common.notPossession": "Not owned", "common.notPossessDisc": "You do not own this disc",
    "common.possession": "Possessed: {0}", "common.possessionableDisk": "Discs you can own", "common.rankUpDiskRelease": "Unlocked at rank up",
    "common.untilHolding": "Held until", "common.monthName": "{0}", "common.yearName": "{0}",
    "common.inputNameDescription": "Enter your name.", "common.nameEditDescription": "Enter a new name.",
    "common.userIdTitleFormat": "User ID: {0:D12}",
    "common.nameEditWarning": "Names that break the rules may be changed.",
    "common.nameChangeRuleDescription": "Up to 10 characters.", "common.nameChangeRuleWarning": "Offensive names are not allowed.",
    "common.idSearchDialogDescription": "Enter a player ID.",
    "disc.swapTitle": "Swap discs", "game.crystalLost": "Crystals lost", "battle.continueBattle": "Continue",
    "result.regularEndRankMessage": "Rank at the end of the season", "boost.empty": "No boost", "trial.title": "Trial",
    "mission.clearMessage": "Mission complete!", "challenge.addReward": "Bonus reward", "badge.set": "Set badge",
    "present.empty": "No presents", "present.limitAttention": "Some presents expire soon", "present.countAttention": "Old presents are deleted when the list is full",
    "download.downloading": "Downloading...", "download.downloadingAttention": "Please do not close the app while downloading.",
    "download.confirmDescription": "Download the latest game data?", "download.recommendWifi": "A Wi-Fi connection is recommended.",
    "gacha.newDisc": "NEW", "gacha.discSystem": "About discs", "gacha.discFragmentGet": "Disc fragments obtained",
    "gacha.battleRankDiscProvisionRate": "Drop rates", "shop.stampGet": "Stamp obtained",
    "shop.exchangeDiscFragmentEmpty": "No disc fragments", "shop.exchangeDiscFragmentDescription": "Exchange fragments for discs",
    "shop.exchangeDiscFragmentPrecautions": "Fragments cannot be refunded.", "shop.limitAttentionMessage": "Limited-time offer",
    "gear.bonus": "Gear bonus", "gear.bonusDescription": "Same-color gear grants a bonus.", "gear.setExecute": "Equip",
    "gear.setConfirm": "Equip this gear?", "gear.setPositionTitle": "Choose a slot", "gear.setCostumeTitle": "Choose a costume",
    "gear.analysisExecute": "Analyse", "gear.analysisSet": "Analyse", "gear.analysisDetail": "Analysis details",
    "gear.deleteDescription": "Delete this gear?", "gear.overrideDescription": "Replace the equipped gear?",
    "review.androidButton": "Rate on Google Play", "review.androidMessage1": "Enjoying Kick-Flight?",
    "review.androidMessage2": "A review would help us a lot!", "replay.empty": "No replays",
    "replay.invalidVersionAnnounce": "This replay was recorded with another version.",
}

# Order is the order of config/koth_translation.json. The game serves its texts in English only.
KOTH_TEXTS = {
    "koth.name": "King of the Hill",
    "koth.description": "Hold your own zone; enemies inside block it. First to 100%, or the highest percent at time-up, wins.",
    "koth.contested": "CONTESTED",
    "koth.overtime": "OVERTIME",
    "koth.captured": "ZONE CAPTURED",
    # Rules popup pages and ranked-open text (read by libkfpatch, hooks_koth_ui.c). The tunable values are not quoted.
    "koth.rule1Title": "Hold your zone",
    "koth.rule1": "Each team has its own zone. Stay inside yours to fill your percentage. It never goes down.",
    "koth.rule2Title": "Block the enemy",
    "koth.rule2": "A living enemy inside your zone stops your progress. Movement is slower inside the zones.",
    "koth.rule3Title": "Win the match",
    "koth.rule3": "First to 100% wins, or the higher percentage at time-up. A tie goes to overtime.",
    "koth.openRule": "Hold your own zone and keep enemies out of it.",
}

# Historical hand-written values that should now be generated from TEXTS. Keep this list narrow so rerunning
# the generator preserves all other existing translations.
LEGACY_TEXTS = {
    "common.userIdTitleFormat": {"User ID Title {0}"},
}


def words(segment: str) -> str:
    seg = re.sub(r"(Format|Title|Description|Message|Text)$", "", segment) or segment
    parts = re.findall(r"[A-Z]?[a-z0-9]+|[A-Z]+(?![a-z])", seg)
    text = " ".join(parts).strip()
    return (text[:1].upper() + text[1:]) if text else segment


def fallback(key: str) -> str:
    last = key.split(".")[-1]
    text = words(last)
    if last.endswith("Format") or last.endswith("Count"):
        text += " {0}"
    return text


PLACEHOLDER = re.compile(r"^[A-Z][a-z]*: \{0\}$")


def write_rows(path: Path, rows: list) -> None:
    path.write_text(json.dumps(rows, ensure_ascii=False, indent=1) + "\n", encoding="utf-8")


def generate_koth() -> None:
    """Fill the KotH table; hand-edited texts and extra rows are kept, canonical keys come first."""
    rows = json.loads(KOTH_MASTER.read_text(encoding="utf-8")) if KOTH_MASTER.exists() else []
    texts = {r["key"]: r["text"] for r in rows}
    if len(texts) != len(rows):
        raise SystemExit(f"{KOTH_MASTER.name}: duplicate keys, fix them by hand")
    for key, text in KOTH_TEXTS.items():
        if key not in texts or PLACEHOLDER.match(texts[key]):
            texts[key] = text
    order = list(KOTH_TEXTS) + [r["key"] for r in rows if r["key"] not in KOTH_TEXTS]
    write_rows(KOTH_MASTER, [{"key": key, "text": texts[key]} for key in order])
    print(f"{KOTH_MASTER.name}: {len(order)} rows")


def i18n_english() -> dict:
    """English fixes and official texts: the `en` column of config/i18n/ui*.psv and official.psv."""
    texts = {}
    for path in sorted(I18N.glob("*.psv")):
        if path.name == "masters.psv":
            continue
        for line in path.read_text(encoding="utf-8").split("\n"):
            if not line or line.startswith("# "):
                continue
            key, en = line.split("|")[:2]
            if en and not key.startswith("koth."):
                texts[key] = en.replace("\\n", "\n")
    return texts


def intentional_blanks() -> set:
    """Keys listed in config/i18n/intentional_blank.txt: blank on purpose, never refilled."""
    path = I18N / "intentional_blank.txt"
    lines = path.read_text(encoding="utf-8").split("\n") if path.exists() else []
    return {line.strip() for line in lines if line.strip() and not line.startswith("#")}


def main() -> None:
    rows = json.loads(MASTER.read_text(encoding="utf-8"))
    by_key = {r["key"]: r for r in rows}
    wanted = set(json.loads(PREFAB_KEYS.read_text(encoding="utf-8")))
    for section, values in ENUM_KEYS.items():
        for v in values:
            wanted.add(f"{section}.{v[:1].lower() + v[1:]}")
    sections = {k.split(".")[0] for k in wanted} | {k.split(".")[0] for k in by_key}
    if LITERALS.exists():
        for lit in (x["value"] for x in json.loads(LITERALS.read_text(encoding="utf-8"))):
            if re.match(r"^[a-z][A-Za-z0-9]*\.[A-Za-z0-9_]+$", lit) and lit.split(".")[0] in sections:
                wanted.add(lit)
    wanted = {k for k in wanted if not k.startswith("koth.")}  # those live in koth_translation.json
    keep_blank = {k for k in intentional_blanks() if k in by_key and by_key[k]["text"] == ""}
    added = fixed = 0
    next_id = max(r["id"] for r in rows) + 1
    for key in sorted(wanted | set(by_key)):
        if key in by_key:
            row = by_key[key]
            if row["text"] in LEGACY_TEXTS.get(key, set()):
                row["text"] = TEXTS.get(key, fallback(key)); fixed += 1
            elif PLACEHOLDER.match(row["text"]):
                row["text"] = TEXTS.get(key, fallback(key)); fixed += 1
            elif key in TEXTS and row["text"] != TEXTS[key] and row["text"].lower() == fallback(key).lower():
                row["text"] = TEXTS[key]; fixed += 1
            continue
        row = {"id": next_id, "key": key, "text": TEXTS.get(key, fallback(key))}
        next_id += 1
        rows.append(row); by_key[key] = row; added += 1
    for key, text in i18n_english().items():
        if key not in by_key:
            row = {"id": next_id, "key": key, "text": text}
            next_id += 1
            rows.append(row); by_key[key] = row; added += 1
        elif by_key[key]["text"] != text:
            by_key[key]["text"] = text; fixed += 1
    for key in keep_blank:
        by_key[key]["text"] = ""
    write_rows(MASTER, rows)
    print(f"masters_translation.json: {len(rows)} rows ({added} added, {fixed} placeholders replaced)")
    generate_koth()


if __name__ == "__main__":
    main()
