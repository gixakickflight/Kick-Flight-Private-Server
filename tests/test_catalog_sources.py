"""Catalog source guards (deploy precheck fails when a shipped source is missing)."""
import hashlib
import json
import subprocess
from pathlib import Path

REPO = Path(__file__).resolve().parents[1]
COMMITTED_DIRS = ("content/resources/fenix-localize/", "content/resources/english-stamps/")


def _sources(path):
    data = json.loads((REPO / path).read_text(encoding="utf-8-sig"))
    found = []

    def walk(o):
        if isinstance(o, dict):
            if o.get("sourcePath") and o.get("enabled", True):
                found.append(o)
            for v in o.values():
                walk(v)
        elif isinstance(o, list):
            for v in o:
                walk(v)

    walk(data)
    return found


def _tracked():
    out = subprocess.run(["git", "ls-files"], cwd=REPO, check=True, capture_output=True, text=True).stdout
    return set(out.splitlines())


def test_committed_bundles_never_point_to_local():
    tracked = _tracked()
    committed = {Path(f).name: f for f in tracked if f.startswith(COMMITTED_DIRS) and f.endswith(".bundle")}
    for cfg in ("config/resources/catalog.json", "config/resources/title-minimum.json"):
        for e in _sources(cfg):
            sp = e["sourcePath"]
            if Path(sp).name in committed:
                assert sp == committed[Path(sp).name], f"{cfg}: {e.get('requestPath', e.get('id'))} -> {sp}"
                if "sha256" in e:
                    assert hashlib.sha256((REPO / sp).read_bytes()).hexdigest() == e["sha256"], sp


def test_non_local_sources_are_tracked():
    tracked = _tracked()
    for e in _sources("config/resources/catalog.json"):
        sp = e["sourcePath"]
        if not sp.startswith((".local/", "../")):  # .local/ and sibling asset repo are provisioned by deploy
            assert sp in tracked, f"{e['requestPath']} source not in repo: {sp}"


def test_disc_level_up_guide_is_served_in_every_language():
    # The client opens the "Disc Lv Up" window whether or not its picture exists, and shows it empty without one.
    names = {
        e["logicalName"]: e for e in _sources("config/resources/title-minimum.json") if "banner/inapp/" in e.get("logicalName", "")
    }
    languages = ("de", "en", "es", "fr", "ja", "ko", "pt", "zh")
    assert set(names) == {f"Unity AssetBundle ui/localize/{lang}/banner/inapp/repro_inapp_02.unity3d" for lang in languages}
    tracked = _tracked()
    assert all(e["sourcePath"] in tracked for e in names.values())


def test_every_festival_picture_is_served_in_every_language():
    # A missing one leaves its place in the festival windows empty.
    names = {
        e["logicalName"]: e for e in _sources("config/resources/title-minimum.json") if "banner/festival/" in e.get("logicalName", "")
    }
    pictures = sorted(path.stem for path in (REPO / "assets/generated/festival").glob("*.png"))
    assert len(pictures) == 15
    languages = ("en", "ja", "es", "pt", "zh")
    assert set(names) == {
        f"Unity AssetBundle ui/localize/{lang}/banner/festival/6/{name}.unity3d" for lang in languages for name in pictures
    }
    for lang in languages[1:]:
        assert sorted(path.stem for path in (REPO / "assets/generated/festival" / lang).glob("*.png")) == pictures
    tracked = _tracked()
    assert all(e["sourcePath"] in tracked for e in names.values())
