"""Every language gets its festival pictures in the served resource lists (zh is otherwise left out of them)."""
import base64
import json
from pathlib import Path

REPO = Path(__file__).resolve().parents[1]
LANGUAGES = ("en", "es", "ja", "pt", "zh")


def test_every_language_has_its_festival_pictures_in_the_served_lists():
    pictures = sorted(path.stem for path in (REPO / "assets/generated/festival").glob("*.png"))
    assert len(pictures) == 15
    revision = json.loads((REPO / "config/resources/title-minimum.json").read_text(encoding="utf-8-sig"))["revision"]
    # A fresh install and every earlier cache; the current revision's list is empty by design.
    for from_revision in range(revision):
        suffix = f"-from-{from_revision}" if from_revision else ""
        fixture = json.loads((REPO / f"config/fixtures/resource-list-12345{suffix}.json").read_text(encoding="utf-8"))
        body = base64.b64decode(fixture["bodyBase64"])
        missing = [
            f"{language}/{picture}"
            for language in LANGUAGES
            for picture in pictures
            if f"ui/localize/{language}/banner/festival/6/{picture}.unity3d".encode() not in body
        ]
        assert not missing, f"from {from_revision}: {missing}"
