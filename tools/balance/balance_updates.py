"""Server side of the balance posts feature (/api/balance-updates/*).

The panel forwards a FIXED list of calls to the API's loopback-only /admin/balance-updates routes; it is
never a generic proxy.  The API port is unpublished on the VPS, so the default transport is curl inside the
API container.  Request bodies travel on stdin and the command is an argument list (no shell).
"""
import json
import os
import re
import shlex
import subprocess
import time

API_CONTAINER = os.environ.get("KF_BALANCE_API_CONTAINER", "deploy-api-1")
CONTAINER = os.environ.get(
    "KF_BALANCE_UPDATES_CONTAINER", os.environ.get("KF_BALANCE_ADMIN_CONTAINER", API_CONTAINER)
)
# Base command that accepts curl arguments.  Local development without docker: KF_BALANCE_UPDATES_CMD=curl
COMMAND = shlex.split(os.environ.get("KF_BALANCE_UPDATES_CMD", "")) or ["docker", "exec", "-i", CONTAINER, "curl"]
BASE_URL = os.environ.get(
    "KF_BALANCE_UPDATES_INTERNAL_URL", "http://127.0.0.1:8080/admin/balance-updates"
).rstrip("/")
TIMEOUT = float(os.environ.get("KF_BALANCE_UPDATES_TIMEOUT", "20"))
ANNOUNCE_TIMEOUT = float(os.environ.get("KF_BALANCE_UPDATES_ANNOUNCE_TIMEOUT", "15"))
ANNOUNCE_INTERVAL = 0.5
ANNOUNCE_CALL_TIMEOUT = 5.0
# The player-facing page, linked from the panel once a post is published.
PUBLIC_URL = os.environ.get("KF_BALANCE_PUBLIC_URL") or "https://kick-flight-fenix.us.ci/updates/balance"

PREFIX = "/api/balance-updates"
MAX_BODY_BYTES = 128 * 1024
LANGUAGES = ("en", "es", "ja", "zh", "pt")
ID_RE = re.compile(r"\A[a-f0-9]{32}\Z")

_ID = r"/posts/(?P<id>[^/]+)"
_LANG = _ID + r"/translations/(?P<lang>[^/]+)"
_EDIT = ("revision", "title", "body", "sourceLang")

# (method, path pattern, forwarded body fields, whether the session user is sent as `actor`).
# The API path is the matched panel path itself, so nothing outside this list can be reached.
ROUTES = tuple(
    (method, re.compile(r"\A" + pattern + r"\Z"), fields, actor)
    for method, pattern, fields, actor in (
        ("GET", r"/status", None, False),
        ("GET", r"/entities", None, False),
        ("GET", r"/posts", None, False),
        ("GET", _ID, None, False),
        ("POST", r"/posts", ("title", "body", "sourceLang"), True),
        ("PUT", _ID, _EDIT, True),
        ("POST", _ID + r"/(?:publish|unpublish|dismiss|delete|merge-auto)", ("revision",), True),
        ("POST", r"/preview", ("lang", "title", "body", "sourceLang"), False),
        ("POST", _ID + r"/preview", ("lang", "title", "body"), False),
        ("PUT", _LANG, ("revision", "title", "body"), True),
        ("POST", _LANG + r"/accept", ("revision",), True),
        ("POST", _LANG + r"/retry", (), True),
    )
)


def error(code):
    return {"errors": [{"code": code}]}


def call(method, path, payload=None, timeout=None):
    """(status, JSON) from the API.  An unreachable or garbled API is 503 with a machine code."""
    timeout = TIMEOUT if timeout is None else timeout
    argv = COMMAND + ["-sS", "--max-time", "%g" % timeout, "-w", "\n%{http_code}", "-X", method]
    body = None
    if payload is not None:
        argv += ["-H", "Content-Type: application/json", "--data-binary", "@-"]
        body = json.dumps(payload).encode("ascii")
    argv.append(BASE_URL + path)
    try:
        # The margin covers docker exec start-up; curl's own --max-time is the real limit.
        completed = subprocess.run(
            argv, input=body if body is not None else b"", stdout=subprocess.PIPE,
            stderr=subprocess.PIPE, timeout=timeout + 2,
        )
    except subprocess.TimeoutExpired:
        return 503, error("api_timeout")
    except OSError:
        return 503, error("api_unreachable")
    if completed.returncode != 0:
        return 503, error("api_timeout" if completed.returncode == 28 else "api_unreachable")
    text, _, code = completed.stdout.decode("utf-8", "replace").rpartition("\n")
    if not code.isdigit() or not 200 <= int(code) <= 599:
        return 503, error("api_bad_response")
    status = int(code)
    try:
        return status, json.loads(text)
    except ValueError:
        if status < 300:
            return 503, error("api_bad_response")
        return status, error({404: "not_found", 413: "request_too_large"}.get(status, "api_error"))


def match(method, subpath):
    """(fields, send_actor, groups) of the route, or None."""
    for route_method, pattern, fields, actor in ROUTES:
        found = pattern.match(subpath) if route_method == method else None
        if found:
            return fields, actor, found.groupdict()
    return None


def forward(method, subpath, raw_body, username):
    """Validate one panel request and run the matching API call."""
    route = match(method, subpath)
    if route is None:
        return 404, error("not_found")
    fields, send_actor, groups = route
    if "id" in groups and not ID_RE.match(groups["id"]):
        return 404, error("not_found")
    if "lang" in groups and groups["lang"] not in LANGUAGES:
        return 422, error("unsupported_language")
    if method == "GET":
        return call(method, subpath)
    try:
        received = json.loads(raw_body.decode("utf-8"))
    except (ValueError, RecursionError):
        received = None
    if not isinstance(received, dict):
        return 422, error("invalid_json")
    payload = {name: received[name] for name in fields if name in received}
    for name in ("lang", "sourceLang"):
        if payload.get(name) is not None and payload[name] not in LANGUAGES:
            return 422, error("unsupported_language")
    if send_actor:
        payload["actor"] = username
    status, result = call(method, subpath, payload)
    if status == 200 and subpath.endswith("/publish") and isinstance(result, dict):
        result["publicUrl"] = PUBLIC_URL
    return status, result


# --------------------------------------------------------------------------- #
# Announcement draft state around "apply"
# --------------------------------------------------------------------------- #

def _fingerprint(post):
    """What counts as "something new" in a draft.  Revision alone does not (translations bump it)."""
    pending = post.get("pendingAuto") or {}
    return json.dumps([post.get("changes"), pending.get("changes")], sort_keys=True)


def _read_draft(post_id, timeout):
    if not isinstance(post_id, str) or not ID_RE.match(post_id):
        return None
    status, post = call("GET", "/posts/" + post_id, timeout=timeout)
    if status != 200 or not isinstance(post, dict):
        return None
    return {"id": post_id, "revision": post.get("revision"), "fingerprint": _fingerprint(post)}


def snapshot():
    """State before the restart: {"bootId", "draftId", "draft"}, or None when it cannot be read."""
    try:
        status, state = call("GET", "/status", timeout=ANNOUNCE_CALL_TIMEOUT)
        if status != 200:
            return None
        draft_id = state.get("autoDraftId")
        return {
            "bootId": state.get("bootId"),
            "draftId": draft_id,
            "draft": _read_draft(draft_id, ANNOUNCE_CALL_TIMEOUT) if draft_id else None,
        }
    except Exception:  # noqa: BLE001 - announcing is best effort and must never break an apply
        return None


def _announcement(state, post_id=None, code=None):
    return {"state": state, "postId": post_id, "code": code}


def announcement(before):
    """Wait for the restarted API to finish its diff and describe the auto-draft."""
    try:
        deadline = time.monotonic() + ANNOUNCE_TIMEOUT
        old_boot = before and before["bootId"]
        code = "api_unreachable"
        while True:
            remaining = deadline - time.monotonic()
            status, state = call("GET", "/status", timeout=max(0.5, min(ANNOUNCE_CALL_TIMEOUT, remaining)))
            if status == 404:
                return _announcement("unavailable", code="not_found")
            if status == 200:
                boot = state.get("bootId")
                if not boot or boot == old_boot:
                    code = "no_new_boot"
                elif state.get("diffState") == "failed":
                    return _announcement("unavailable", code="diff_failed")
                elif state.get("diffState") == "ready":
                    break
                else:
                    code = "diff_pending"
            else:
                code = state["errors"][0]["code"]
            if time.monotonic() + ANNOUNCE_INTERVAL >= deadline:
                return _announcement("unavailable", code=code)
            time.sleep(ANNOUNCE_INTERVAL)

        draft_id = state.get("autoDraftId")
        if state.get("storeError"):
            return _announcement("unavailable", draft_id, "store_error")
        if not draft_id:
            return _announcement("no_changes")
        draft = _read_draft(draft_id, ANNOUNCE_CALL_TIMEOUT)
        if draft is None:
            return _announcement("unavailable", draft_id, "draft_unreadable")
        if before is None or (before["draftId"] == draft_id and before["draft"] is None):
            return _announcement("draft_ready", draft_id, "previous_unknown")
        old = before["draft"]
        if old and old["id"] == draft_id and old["fingerprint"] == draft["fingerprint"]:
            return _announcement("draft_unchanged", draft_id)
        return _announcement("draft_ready", draft_id)
    except Exception:  # noqa: BLE001
        return _announcement("unavailable", code="api_bad_response")
