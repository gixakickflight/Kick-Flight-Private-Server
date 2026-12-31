"""Master strings whose value is dictated by how the client uses them, not by the key name.

The translation master is a single table served for every client language, so one row covers them all.
"""
import ast
import json
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
EXPECTED = {
    # Bound only to the two title screen copyright labels (no copy-to-clipboard button uses it).
    "common.copy": "©Fenix",
    # DownloadConfirmWindow.SetData: string.Format("{0}:{1}MB", text, size). A "{0}" here is shown literally.
    "common.dataSize": "Data size",
}


class ClientStringTests(unittest.TestCase):
    def test_master_values(self):
        master = json.loads((ROOT / "config" / "masters_translation.json").read_text("utf-8"))
        texts = {row["key"]: row["text"] for row in master}
        self.assertEqual(EXPECTED, {key: texts[key] for key in EXPECTED})

    def test_generator_keeps_them(self):
        tree = ast.parse((ROOT / "scripts" / "generate_translations.py").read_text("utf-8"))
        found = {}
        for node in ast.walk(tree):
            if isinstance(node, ast.Dict):
                for key, value in zip(node.keys, node.values):
                    if isinstance(key, ast.Constant) and key.value in EXPECTED:
                        found[key.value] = ast.literal_eval(value)
        self.assertEqual(EXPECTED, found)


if __name__ == "__main__":
    unittest.main()
