#!/usr/bin/env python3
"""Browser tests of "Balance announcements": the real panel server against a fake API (Firefox).

Skipped when playwright is not installed.  Set KF_NEWS_SHOTS=<dir> to also save screenshots.
"""
import base64
import copy
import html
import json
import os
import re
import threading
import unittest

import test_balance_updates as base

try:
    from playwright.sync_api import expect, sync_playwright
except ImportError:  # pragma: no cover
    sync_playwright = None

POST_ID = base.POST_ID
NEW_ID = "a" * 32
SHOTS = os.environ.get("KF_NEWS_SHOTS")
PNG = base64.b64decode("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==")
ENTITIES = [
    {"kind": "disc", "id": 101, "names": {"en": "Fire Dragon", "ja": "ファイアドラゴン"}},
    {"kind": "disc", "id": 102, "names": {"en": "Ice Wall", "ja": "アイスウォール"}},
    {"kind": "kicker", "id": 1, "names": {"en": "Jay", "ja": "ジェイ"}},
]
BODY = "We made some balance changes.\n\n## Discs\n\n- {{ Fire Dragon }}: damage x1.2 → x1.4\n"


def content(title="Balance changes", body=BODY, **translations):
    return {"sourceLang": "en", "title": title, "body": body, "translations": translations}


def make_post(post_id=POST_ID, title="Balance changes", body=BODY, status="draft", kind="auto"):
    tr = {"es": {"title": "Cambios de equilibrio", "body": "Hemos hecho cambios.", "origin": "auto", "state": "ready"},
          "ja": {"title": "", "body": "", "origin": "auto", "state": "pending"},
          "zh": {"title": "", "body": "", "origin": "auto", "state": "failed", "error": "provider_unavailable"},
          "pt": {"title": "Antigo", "body": "Texto antigo.", "origin": "manual", "state": "outdated"}}
    return {"id": post_id, "kind": kind, "status": status, "revision": 1, "humanEdited": False,
            "working": content(title, body, **tr), "published": None, "pendingAuto": None,
            "changes": [
                {"kind": "disc", "entityId": 101, "field": "damageMax", "before": 1.2, "after": 1.4,
                 "direction": "Buff", "visibility": "Numbers", "note": "damageMax: x1.2 -> x1.4"},
                {"kind": "kicker", "entityId": 1, "field": "speed", "before": 12, "after": 11,
                 "direction": "Nerf", "visibility": "Numbers", "note": "speed: 12 -> 11"},
                {"kind": "disc", "entityId": 102, "field": "effect.trap:1.radius", "before": 2, "after": 3,
                 "direction": "Neutral", "visibility": "Operator", "note": "x"}],
            "notes": [{"code": "may_not_affect_game", "kind": "disc", "entityId": 102},
                      {"code": "check_value", "kind": "kicker", "entityId": 1, "field": "defense"}],
            "updatedBy": "ana", "publishedAt": None, "updatedAt": "2026-12-30T10:00:00Z"}


class Store:
    def reset(self):
        self.boot, self.auto, self.after_restart, self.posts, self.calls = 1, None, None, {}, []


STORE = Store()
STORE.reset()


def unknown(text):
    known = {e["names"]["en"].lower() for e in ENTITIES}
    out = []
    for name in re.findall(r"\{\{([^{}]*)\}\}", text):
        name = name.strip()
        if name.lower() not in known:
            out.append({"name": name, "suggestions": [ENTITIES[0]]})
    return out


class NewsApi(base.FakeApi):
    def answer(self):
        length = int(self.headers.get("Content-Length") or 0)
        data = json.loads(self.rfile.read(length)) if length else None
        if self.path == "/_restart":
            STORE.boot += 1
            if STORE.after_restart:
                STORE.after_restart()
            return self.reply(200, {})
        path = self.path[len(base.ROOT_PATH):]
        STORE.calls.append((self.command, path, data))
        parts = [p for p in path.split("/") if p]
        if path == "/status":
            return self.reply(200, {"bootId": "boot-%d" % STORE.boot, "diffState": "ready", "storeError": None,
                                    "autoDraftId": STORE.auto, "hasNewChanges": bool(STORE.auto), "notes": []})
        if path == "/entities":
            return self.reply(200, ENTITIES)
        if parts[-1] == "preview":
            if "title" not in data:       # a saved post: the real API picks the text itself
                saved = STORE.posts[parts[1]]["working"]
                translation = saved["translations"].get(data["lang"], {})
                shown = translation if translation.get("state") == "ready" else saved
                data = dict(data, title=shown["title"], body=shown["body"])
            page = "<!doctype html><meta charset=utf-8><body style='font:16px sans-serif;padding:16px'><h1>%s</h1><div style='white-space:pre-wrap'>%s</div>" % (
                html.escape(data["title"]), html.escape(data["body"]))
            return self.reply(200, {"html": page, "unknownNames": unknown(data["title"] + data["body"]),
                                    "translationState": "ready"})
        if path == "/posts" and self.command == "GET":
            return self.reply(200, list(STORE.posts.values()))
        if path == "/posts":
            post = make_post(NEW_ID, data["title"], data["body"], kind="manual")
            post["changes"], post["notes"] = [], []
            STORE.posts[NEW_ID] = post
            return self.reply(200, post)
        post = STORE.posts.get(parts[1])
        if not post:
            return self.reply(404, {"errors": [{"code": "not_found"}]})
        if self.command == "GET":
            return self.reply(200, post)
        action = parts[2] if len(parts) > 2 else "update"
        if "revision" in data and data["revision"] != post["revision"]:
            return self.reply(409, {"currentRevision": post["revision"], "savedBy": post["updatedBy"]})
        post["revision"] += 1
        if action == "update":
            post["working"].update({k: data[k] for k in ("title", "body", "sourceLang")})
        elif action == "publish":
            post["status"], post["published"] = "published", copy.deepcopy(post["working"])
        elif action == "unpublish":
            post["status"] = "unpublished"
        elif action in ("delete", "dismiss"):
            del STORE.posts[post["id"]]
        elif action == "translations":
            tr = post["working"]["translations"][parts[3]]
            if parts[-1] == "retry":
                tr.update(state="pending")
                tr.pop("error", None)
            elif parts[-1] == "accept":
                tr.update(state="ready")
            else:
                tr.update(title=data["title"], body=data["body"], state="ready", origin="manual")
        return self.reply(200, post)

    do_GET = do_POST = do_PUT = answer


@unittest.skipIf(sync_playwright is None, "playwright is not installed")
class NewsUiTests(unittest.TestCase):
    send = base.BalanceUpdatesTests.send

    @classmethod
    def setUpClass(cls):
        real, base.FakeApi = base.FakeApi, NewsApi
        try:
            base.BalanceUpdatesTests.__dict__["setUpClass"].__func__(cls)
        finally:
            base.FakeApi = real
        cls.url = "http://127.0.0.1:%d/balance/" % cls.port
        cls.play = sync_playwright().start()
        cls.browser = cls.play.firefox.launch()

    @classmethod
    def tearDownClass(cls):
        cls.browser.close()
        cls.play.stop()
        base.BalanceUpdatesTests.__dict__["tearDownClass"].__func__(cls)

    def setUp(self):
        STORE.reset()
        self.fail_apply.unlink(missing_ok=True)
        self.context = self.browser.new_context(viewport={"width": 1280, "height": 860})
        self.context.route("**/icons/*.png", lambda route: route.fulfill(body=PNG, content_type="image/png"))
        name, value = self.cookie.split("=", 1)
        self.context.add_cookies([{"name": name, "value": value, "domain": "127.0.0.1", "path": "/balance",
                                   "httpOnly": True, "secure": False, "sameSite": "Strict"}])
        self.page = self.context.new_page()
        self.errors = []
        self.page.on("pageerror", lambda error: self.errors.append(str(error)))
        self.page.on("dialog", lambda dialog: dialog.accept())

    def tearDown(self):
        self.context.close()
        self.assertEqual(self.errors, [])

    # -- helpers ----------------------------------------------------------- #

    def open(self):
        self.page.goto(self.url)
        expect(self.page.locator("#list li.item").first).to_be_visible(timeout=20000)

    def apply(self):
        self.page.click("#apply")

    def restart_creates_draft(self, **kwargs):
        def after():
            STORE.posts[POST_ID] = make_post(**kwargs)
            STORE.auto = POST_ID
        STORE.after_restart = after

    def news(self):
        self.page.click("#tabs button[data-tab=news]")

    def edit_first(self):
        STORE.posts[POST_ID] = make_post()
        self.open()
        self.news()
        self.page.click(".news-card [data-act=edit]")
        expect(self.page.locator("#newsBody")).to_be_visible()

    def dialog(self):
        return self.page.locator(".news-dialog")

    def shot(self, name):
        if SHOTS:
            os.makedirs(SHOTS, exist_ok=True)
            self.page.screenshot(path=os.path.join(SHOTS, name + ".png"))

    # -- tests ------------------------------------------------------------- #

    def test_apply_popup_confirm(self):
        self.restart_creates_draft()
        self.open()
        self.apply()
        expect(self.dialog()).to_be_visible(timeout=20000)
        frame = self.dialog().locator("iframe")
        self.assertEqual(frame.get_attribute("sandbox"), "")
        expect(self.page.frame_locator(".news-dialog iframe").locator("h1")).to_have_text("Balance changes")
        states = {lang: self.dialog().locator("[data-act=lang-%s]" % lang).get_attribute("data-state")
                  for lang in ("en", "es", "ja", "zh", "pt")}
        self.assertEqual(states, {"en": "original", "es": "ready", "ja": "pending", "zh": "fallback", "pt": "fallback"})
        for _ in range(8):   # the focus stays inside the pop-up
            self.page.keyboard.press("Tab")
            self.assertTrue(self.page.evaluate("!!document.activeElement.closest('.news-dialog')"))
        self.dialog().locator("[data-act=lang-es]").click()
        expect(self.page.frame_locator(".news-dialog iframe").locator("h1")).to_have_text("Cambios de equilibrio")
        # the saved post is previewed as it is: sent text would replace the original
        self.assertEqual([c[2] for c in STORE.calls if c[1].endswith("/preview") and c[2]["lang"] == "es"],
                         [{"lang": "es"}])
        # a translation arrives without a new revision
        STORE.posts[POST_ID]["working"]["translations"]["ja"].update(state="ready", title="調整", body="本文")
        expect(self.dialog().locator("[data-act=lang-ja]")).to_have_attribute("data-state", "ready", timeout=15000)
        self.dialog().locator("[data-act=confirm]").click()
        expect(self.dialog().locator("a")).to_have_attribute("href", "https://kick-flight-fenix.us.ci/updates/balance")
        expect(self.dialog()).to_contain_text("Cambios de equilibrio")
        # readable on the dark dialog, not the browser's default dark blue
        expect(self.dialog().locator("a")).to_have_css("color", "rgb(77, 163, 255)")
        self.assertEqual(STORE.posts[POST_ID]["status"], "published")

    def test_restart_confirmation_is_plain_text(self):
        asked = []
        self.page.on("dialog", lambda dialog: asked.append(dialog.message))
        self.open()
        for lang, start in (("es", "¿Reiniciar la API"), ("en", "Restart the API")):
            self.page.select_option("#langSelect", lang)
            self.apply()
            expect(self.page.locator(".news-toast")).to_be_visible(timeout=20000)
            self.assertIn(start, asked[-1])
            self.assertNotRegex(asked[-1], r"(?i)docker|command|comando|\{")
            self.assertNotRegex(self.page.locator("#saveStatus").inner_text(), r"(?i)docker")
            self.page.click(".news-toast [data-act='news.close']")

    def test_apply_popup_edit_and_escape(self):
        self.restart_creates_draft()
        self.open()
        self.apply()
        expect(self.dialog()).to_be_visible(timeout=20000)
        self.page.keyboard.press("Escape")
        expect(self.dialog()).to_have_count(0)
        expect(self.page.locator(".news-toast")).to_contain_text("Borradores")
        expect(self.page.locator("#newsBadge")).to_have_text("1")
        self.apply()     # nothing new the second time
        expect(self.page.locator(".news-toast")).to_contain_text("sigue esperando", timeout=20000)
        self.page.click(".news-toast [data-act='news.seeDraft']")
        self.dialog().locator("[data-act=edit]").click()
        expect(self.page.locator("#newsBody")).to_have_value(BODY)

    def test_no_changes(self):
        self.open()
        self.apply()
        expect(self.page.locator(".news-toast")).to_contain_text("No hay cambios que anunciar", timeout=20000)
        self.page.click(".news-toast [data-act='news.writeAnnouncement']")
        expect(self.page.locator("#newsTitle")).to_have_value("")

    def test_failed_apply_has_no_popup(self):
        self.restart_creates_draft()
        self.open()
        self.fail_apply.touch()
        self.apply()
        main = self.page.locator("#saveStatus .line.err")
        expect(main).to_contain_text("No se pudo reiniciar la API", timeout=20000)
        expect(main).not_to_contain_text("apply command")
        expect(self.page.locator("#saveStatus")).to_contain_text("Detalle técnico: apply command exited 3")
        expect(self.dialog()).to_have_count(0)
        expect(self.page.locator(".news-toast")).to_have_count(0)

    def test_apply_in_progress(self):
        self.open()
        self.page.route("**/api/apply", lambda route: route.fulfill(
            status=409, content_type="application/json",
            body=json.dumps({"ok": False, "code": "apply_in_progress", "by": "ana"}))
            if route.request.method == "POST" else route.continue_())
        self.apply()
        expect(self.page.locator(".news-toast")).to_contain_text("ana ya está reiniciando")

    def test_picker_suggestions_and_autosave(self):
        self.open()
        self.news()
        self.page.click("[data-act=new]")
        self.page.fill("#newsTitle", "News")
        body = self.page.locator("#newsBody")
        body.click()
        body.press_sequentially("Hello {{ fir")
        expect(self.page.locator("#newsPicker .opt")).to_have_count(1)
        body.press("Enter")
        expect(body).to_have_value("Hello {{ Fire Dragon }}")
        body.press_sequentially(" {{ アイス")
        body.press("Enter")
        expect(body).to_have_value("Hello {{ Fire Dragon }} {{ Ice Wall }}")
        body.press_sequentially(" and Jay is here, Jayden is not")
        expect(self.page.locator(".news-suggest")).to_have_count(1)
        self.page.click(".news-suggest [data-act=convert]")
        expect(body).to_have_value("Hello {{ Fire Dragon }} {{ Ice Wall }} and {{ Jay }} is here, Jayden is not")
        expect(self.page.locator("#newsSaveState")).to_have_text("Guardado", timeout=10000)
        self.assertEqual(STORE.posts[NEW_ID]["working"]["sourceLang"], "en")
        body.press("Control+a")
        body.press("Control+b")
        self.assertTrue(body.input_value().startswith("**Hello"))

    def test_unknown_name_blocks_publishing_until_fixed(self):
        self.edit_first()
        self.page.fill("#newsBody", "- {{ Fire Dragn }}: better")
        expect(self.page.locator("#newsUnknown")).to_be_visible()
        expect(self.page.locator(".news-marks mark")).to_have_text("{{ Fire Dragn }}")
        self.page.click("[data-act=publish]")
        expect(self.page.locator("#newsNotes")).to_contain_text("No se puede publicar")
        self.assertNotEqual(STORE.posts[POST_ID]["status"], "published")
        self.page.click("#newsUnknown [data-act=fix]")
        expect(self.page.locator("#newsBody")).to_have_value("- {{ Fire Dragon }}: better")
        expect(self.page.locator("#newsUnknown")).to_have_count(0)
        self.page.click("[data-act=publish]")
        expect(self.page.locator("#newsNotes")).to_contain_text("¡Publicado!", timeout=10000)

    def test_conflict_keeps_the_text(self):
        self.edit_first()
        post = STORE.posts[POST_ID]
        post["working"]["body"], post["revision"], post["updatedBy"] = "Somebody else's text", 9, "bea"
        self.page.fill("#newsBody", "My own words")
        expect(self.page.locator("#newsNotes")).to_contain_text("bea guardó cambios", timeout=10000)
        expect(self.page.locator("#newsBody")).to_have_value("My own words")
        self.assertEqual(post["working"]["body"], "Somebody else's text")
        self.page.click("[data-act=take-theirs]")
        expect(self.page.locator("#newsBody")).to_have_value("Somebody else's text")
        self.assertIn("My own words", self.page.locator("#newsKept").input_value())

    def test_background_revision_bump_is_not_a_conflict(self):
        self.edit_first()
        STORE.posts[POST_ID]["revision"] = 5
        self.page.fill("#newsBody", "My own words")
        expect(self.page.locator("#newsSaveState")).to_have_text("Guardado", timeout=10000)
        self.assertEqual(STORE.posts[POST_ID]["working"]["body"], "My own words")

    def test_translations(self):
        STORE.posts[POST_ID] = make_post()
        self.open()
        self.news()
        self.page.click(".news-card [data-act=translations]")
        self.page.click("[data-act=trlang-zh]")
        expect(self.page.locator("#newsTrProblem")).to_contain_text("no está disponible")
        self.page.click("[data-act=trlang-ja]")
        self.page.fill("#newsTrTitle", "typing")
        STORE.posts[POST_ID]["working"]["translations"]["ja"].update(state="ready", title="調整", body="本文")
        expect(self.page.locator("#newsTrStatus")).to_have_text("lista", timeout=15000)
        expect(self.page.locator("#newsTrTitle")).to_have_value("typing")
        self.page.click("[data-act=trlang-pt]")
        expect(self.page.frame_locator(".news-grid iframe").locator("h1")).to_have_text("Antigo")
        self.assertIn(("POST", "/preview", {"lang": "pt", "sourceLang": "pt", "title": "Antigo",
                                            "body": "Texto antigo."}), STORE.calls)
        self.page.click("[data-act=tr-accept]")
        expect(self.page.locator("#newsTrStatus")).to_have_text("lista")
        self.page.click("[data-act=tr-retry]")
        expect(self.page.locator("#newsTrStatus")).to_have_text("traduciendo…")
        self.assertIn(("POST", "/posts/%s/translations/pt/retry" % POST_ID), [c[:2] for c in STORE.calls])

    def test_language_switch_and_list_actions(self):
        STORE.posts[POST_ID] = make_post()
        self.open()
        self.news()
        expect(self.page.locator(".news h1")).to_have_text("Anuncios de balance")
        self.page.select_option("#langSelect", "en")
        expect(self.page.locator(".news h1")).to_have_text("Balance announcements")
        self.page.click(".news-card [data-act=edit]")
        self.page.fill("#newsBody", "Keep me")
        self.page.select_option("#langSelect", "es")
        expect(self.page.locator("#newsBody")).to_have_value("Keep me")
        expect(self.page.locator("[data-act=publish]")).to_have_text("Publicar…")
        expect(self.page.locator("#apply")).to_be_hidden()
        self.page.click("[data-act=back]")
        self.page.click(".news-card [data-act=dismiss]")
        expect(self.page.locator(".news-card")).to_have_count(0)

    def test_value_to_check_is_a_team_note_that_does_not_block(self):
        self.edit_first()
        notes = self.page.locator("#newsChanges .news-change")
        check = notes.filter(has_text="Revisa este valor: Defensa")
        expect(check).to_contain_text("Solo visible para el equipo")
        expect(check.locator("button")).to_have_count(0)
        self.page.select_option("#langSelect", "en")
        expect(notes.filter(has_text="Please check this value: Defense")).to_have_count(1)
        self.page.click("[data-act=publish]")
        expect(self.page.locator("#newsNotes")).to_contain_text("Published!", timeout=10000)

    def test_hostile_title_is_only_text(self):
        evil = '<img src=x onerror="window.pwned=1">'
        STORE.posts[POST_ID] = make_post(title=evil, body=evil)
        self.open()
        self.news()
        expect(self.page.locator(".news-card .title")).to_have_text(evil)
        self.page.click(".news-card [data-act=preview]")
        expect(self.page.frame_locator(".news-dialog iframe").locator("h1")).to_have_text(evil)
        self.assertIsNone(self.page.evaluate("window.pwned || null"))
        self.assertEqual(self.page.locator(".news img[src=x], .news-dialog img[src=x]").count(), 0)

    def test_screenshots(self):
        if not SHOTS:
            self.skipTest("KF_NEWS_SHOTS not set")
        for width, height, size in ((1280, 860, "desktop"), (390, 800, "phone")):
            for lang in ("es", "en"):
                STORE.reset()
                STORE.posts[POST_ID] = make_post()
                STORE.posts[POST_ID]["pendingAuto"] = {"changes": [], "markdown": "", "notes": []}
                published = make_post(NEW_ID, "December adjustments", status="published", kind="manual")
                published["published"] = copy.deepcopy(published["working"])
                STORE.posts[NEW_ID] = published
                STORE.auto = POST_ID
                self.page.set_viewport_size({"width": width, "height": height})
                self.open()
                self.page.select_option("#langSelect", lang)
                self.news()
                expect(self.page.locator(".news-card")).to_have_count(2)
                self.shot("list-%s-%s" % (lang, size))
                self.page.click(".news-card[data-post='%s'] [data-act=preview]" % POST_ID)
                expect(self.page.frame_locator(".news-dialog iframe").locator("h1")).to_be_visible()
                self.shot("popup-%s-%s" % (lang, size))
                self.page.keyboard.press("Escape")
                self.page.click(".news-card[data-post='%s'] [data-act=edit]" % POST_ID)
                expect(self.page.frame_locator(".news-previewcol iframe").locator("h1")).to_be_visible()
                self.shot("editor-%s-%s" % (lang, size))
                if size == "phone":
                    self.page.locator("#newsBody").scroll_into_view_if_needed()
                    self.shot("editor-%s-%s-text" % (lang, size))
                    self.page.locator("#newsChanges").scroll_into_view_if_needed()
                    self.shot("editor-%s-%s-changes" % (lang, size))
                self.page.fill("#newsBody", "Jay and {{ Fire Dragn }} {{ ")
                self.page.locator("#newsBody").click()
                self.page.keyboard.press("Control+End")
                self.page.keyboard.type("i")
                expect(self.page.locator("#newsUnknown")).to_be_visible()
                self.page.locator("#newsBody").scroll_into_view_if_needed()
                self.shot("picker-%s-%s" % (lang, size))
                self.page.click("[data-act=back]")
                self.page.click(".news-card[data-post='%s'] [data-act=translations]" % NEW_ID)
                self.page.click("[data-act=trlang-zh]")
                expect(self.page.frame_locator(".news-grid iframe").locator("h1")).to_be_visible()
                self.assertNotIn("null", self.page.locator(".news").inner_text())
                self.shot("translations-%s-%s" % (lang, size))


if __name__ == "__main__":
    unittest.main()
