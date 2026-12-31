#!/usr/bin/env python3
"""Every text key used by the "Balance announcements" UI must exist in both es and en (needs node)."""
import json
import re
import shutil
import subprocess
import unittest
from pathlib import Path

HERE = Path(__file__).resolve().parent


def used_keys():
    html = (HERE / "index.html").read_text(encoding="utf-8")
    block = html[html.index("NEWS-UI-BEGIN"):html.index("NEWS-UI-END")]
    keys = set(re.findall(r'"(news\.\w+)"', block))
    keys |= set(re.findall(r'"(news\.\w+|tabs\.news)"', html)) - {"news"}
    # The "How to write" rows also look up "<key>Example".
    keys |= {key + "Example" for key in keys if re.match(r"news\.help(?!Title)", key) and not key.endswith("Example")}
    return sorted(keys)


@unittest.skipUnless(shutil.which("node"), "node is not installed")
class NewsTextTests(unittest.TestCase):
    def test_keys_exist_in_both_languages(self):
        keys = used_keys()
        self.assertGreater(len(keys), 150)
        script = (
            "const i = require(%s); const keys = %s; const out = [];"
            "for (const lang of ['es','en']) { i.setLang(lang);"
            " for (const k of keys) { const v = k.split('.').reduce((o, p) => o && o[p], i.dictionaries && i.dictionaries[lang]);"
            "  const text = i.t(k); if (text === k || (i.dictionaries && typeof v !== 'string')) out.push(lang + ':' + k); } }"
            "console.log(JSON.stringify(out));"
        ) % (json.dumps(str(HERE / "i18n.js")), json.dumps(keys))
        done = subprocess.run(["node", "-e", script], capture_output=True, text=True, check=True)
        self.assertEqual(json.loads(done.stdout), [])

    def test_news_groups_match(self):
        """t() falls back to the other language, so compare the two groups themselves."""
        source = (HERE / "i18n.js").read_text(encoding="utf-8")
        groups = re.findall(r"^      news: \{\n(.*?)^      \},$", source, re.M | re.S)
        self.assertEqual(len(groups), 2)
        es, en = (set(re.findall(r"^        (\w+):", group, re.M)) for group in groups)
        self.assertEqual(es, en)
        self.assertEqual(sorted(k for k in used_keys() if k.startswith("news.") and k[5:] not in es), [])


if __name__ == "__main__":
    unittest.main()
