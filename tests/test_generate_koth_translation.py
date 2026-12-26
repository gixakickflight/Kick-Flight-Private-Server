"""generate_translations.py: the KotH table is separate, idempotent and keeps hand edits."""

import importlib.util
import json
import tempfile
import unittest
from pathlib import Path

REPO = Path(__file__).resolve().parents[1]
KEYS = ["koth.name", "koth.description", "koth.contested", "koth.overtime", "koth.captured",
        "koth.rule1Title", "koth.rule1", "koth.rule2Title", "koth.rule2", "koth.rule3Title", "koth.rule3",
        "koth.openRule", "koth.gained", "koth.blocked"]


def load_generator(root: Path):
    spec = importlib.util.spec_from_file_location("generate_translations", REPO / "scripts/generate_translations.py")
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    module.MASTER = root / "masters_translation.json"
    module.KOTH_MASTER = root / "koth_translation.json"
    module.PREFAB_KEYS = root / "localize_keys.json"
    module.LITERALS = root / "stringliteral.json"
    module.write_rows(module.MASTER, [{"id": 1, "key": "common.ok", "text": "OK"}])
    module.PREFAB_KEYS.write_text(json.dumps(["koth.name", "koth.other"]))
    module.LITERALS.write_text(json.dumps([{"value": "koth.captured"}]))
    return module


def rows(path: Path):
    return json.loads(path.read_text(encoding="utf-8"))


class KothTranslationTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.module = load_generator(Path(temp.name))

    def test_generated_once_and_idempotent(self):
        self.module.main()
        first = self.module.KOTH_MASTER.read_bytes(), self.module.MASTER.read_bytes()
        self.module.main()
        self.assertEqual(first, (self.module.KOTH_MASTER.read_bytes(), self.module.MASTER.read_bytes()))
        self.assertEqual(KEYS, [r["key"] for r in rows(self.module.KOTH_MASTER)])
        self.assertFalse([r for r in rows(self.module.MASTER) if r["key"].startswith("koth.")])

    def test_hand_edits_and_extra_rows_are_kept(self):
        self.module.write_rows(self.module.KOTH_MASTER, [
            {"key": "koth.extra", "text": "Extra"}, {"key": "koth.overtime", "text": "SUDDEN DEATH"},
            {"key": "koth.name", "text": "Name: {0}"}])
        self.module.main()
        result = {r["key"]: r["text"] for r in rows(self.module.KOTH_MASTER)}
        self.assertEqual(KEYS + ["koth.extra"], list(result))
        self.assertEqual("SUDDEN DEATH", result["koth.overtime"])
        self.assertEqual("Extra", result["koth.extra"])
        self.assertEqual("King of the Hill", result["koth.name"])

    def test_tracked_file_is_up_to_date(self):
        self.assertEqual(rows(REPO / "config/koth_translation.json"),
                         [{"key": k, "text": self.module.KOTH_TEXTS[k]} for k in KEYS])


if __name__ == "__main__":
    unittest.main()
