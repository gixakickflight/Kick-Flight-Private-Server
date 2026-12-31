import importlib.util
import json
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location("check_festival_capsules", ROOT / "scripts/otomo/check_festival_capsules.py")
check = importlib.util.module_from_spec(spec)
spec.loader.exec_module(check)

SETTINGS = json.loads((ROOT / "config/festival_settings.json").read_text(encoding="utf-8-sig"))


def documents():
    names = [f"match.capsule.festival.{n}" for n in range(1, 6)]
    gacha = {"pools": [{
        "id": "capsule.festival",
        "cost": [{"amount": 1, "currency": "capsule_festival"}],
        "entries": [{"item": f"disc:{disc}"} for disc in SETTINGS["featured_discs"]],
    }]}
    rules = {
        "currencies": ["capsule_festival"],
        "classes": {name: [{"currency": "capsule_festival", "amount": n}] for n, name in enumerate(names, 1)},
        "entitlements": {"capsule": {"classes": names}},
    }
    return gacha, rules


class FestivalCapsuleCheckTests(unittest.TestCase):
    def problems(self, gacha, rules, settings=SETTINGS):
        with tempfile.TemporaryDirectory() as tmp:
            namespaces = Path(tmp) / "kf/tenant/namespaces"
            namespaces.mkdir(parents=True)
            (namespaces / "economy.gacha.json").write_text(json.dumps(gacha))
            (namespaces / "economy.rules.json").write_text(json.dumps(rules))
            return check.problems(Path(tmp), settings)

    def test_complete_documents_pass(self):
        self.assertEqual(self.problems(*documents()), [])

    def test_missing_pool_is_reported(self):
        gacha, rules = documents()
        gacha["pools"] = []
        self.assertEqual(len(self.problems(gacha, rules)), 1)

    def test_each_missing_class_is_reported(self):
        for size in range(1, 6):
            gacha, rules = documents()
            del rules["classes"][f"match.capsule.festival.{size}"]
            self.assertEqual(len(self.problems(gacha, rules)), 1, size)

    def test_changed_featured_discs_are_reported(self):
        gacha, rules = documents()
        self.assertEqual(len(self.problems(gacha, rules, {**SETTINGS, "featured_discs": [1]})), 1)


if __name__ == "__main__":
    unittest.main()
