"""Walks the bot's 2026-12-09 overhaul on the test backend (tests/test_backend.py): JSON errors and rate-limit headers,
sessions and devices, new-release DMs, release drafts, tester stats, the weekly report, /api's numbers, outage alerts and
reminders.
    python tests/smoke_ops.py [--api http://localhost:8799]
It puts tests/work/releases.json back as it found it."""
import argparse
import base64
import hashlib
import json
import secrets
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
from pathlib import Path

ap = argparse.ArgumentParser()
ap.add_argument("--api", default="http://localhost:8799")
A = ap.parse_args().api
FAILS = []
WORK = Path(__file__).resolve().parent / "work"
USER_ID = "424242424242424242"


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *a, **k):
        return None


def call(method, path, body=None, token=None, follow=True, cookie=None):
    data = json.dumps(body).encode() if body is not None else None
    req = urllib.request.Request(A + path if path.startswith("/") else path, method=method, data=data)
    if data is not None:
        req.add_header("Content-Type", "application/json")
    req.add_header("User-Agent", "ParasiteGamesLauncher/1.6.0")
    if token:
        req.add_header("Authorization", "Bearer " + token)
    if cookie:
        req.add_header("Cookie", cookie)
    opener = urllib.request.build_opener() if follow else urllib.request.build_opener(NoRedirect)
    try:
        with opener.open(req, timeout=30) as r:
            return r.status, r.read(), r.headers
    except urllib.error.HTTPError as e:
        return e.code, e.read(), e.headers


def j(raw):
    try:
        return json.loads(raw)
    except ValueError:
        return {"_raw": raw[:200]}


def check(name, cond, extra=""):
    print(("PASS " if cond else "FAIL ") + name + (f"  ({extra})" if extra else ""))
    if not cond:
        FAILS.append(name)


def ops(action, **kw):
    st, raw, _ = call("POST", "/launcher/test/ops", {"action": action, **kw})
    return j(raw)


def sign_in(port=50557):
    verifier = base64.urlsafe_b64encode(secrets.token_bytes(32)).rstrip(b"=").decode()
    challenge = base64.urlsafe_b64encode(hashlib.sha256(verifier.encode()).digest()).rstrip(b"=").decode()
    lstate = secrets.token_urlsafe(12)
    loc = f"/launcher/login?challenge={challenge}&port={port}&state={lstate}"
    for _ in range(5):
        st, raw, h = call("GET", loc, follow=False)
        loc = h["Location"]
        if loc.startswith(f"http://127.0.0.1:{port}/"):
            break
    code = urllib.parse.parse_qs(urllib.parse.urlparse(loc).query)["code"][0]
    st, raw, _ = call("POST", "/launcher/token", {"code": code, "verifier": verifier, "device": "Windows launcher 1.6.0"})
    return j(raw).get("token")


def web_sign_in():
    loc = "/launcher/web/login?next=/account/"
    for _ in range(5):
        st, raw, h = call("GET", loc, follow=False)
        cookie = h.get("Set-Cookie") if h else None
        if cookie and "pg_web=" in cookie:
            return cookie.split(";")[0]
        if st not in (301, 302, 303, 307):
            return None
        loc = h["Location"]
    return None


def errors_and_limits():
    st, raw, h = call("GET", "/launcher/no-such-thing")
    check("an unknown address is a JSON 404", st == 404 and j(raw).get("error") == "not_found", raw[:100])
    check("the Server header names no versions", h.get("Server") == "ParasiteGames", h.get("Server"))
    check("every answer has a request id", len(h.get("X-Request-Id", "")) == 8, h.get("X-Request-Id"))
    st, raw, h = call("DELETE", "/launcher/me")
    check("the wrong method is a JSON 405 with Allow", st == 405 and j(raw).get("error") == "method_not_allowed" and "GET" in h.get("Allow", ""),
          f"{st} {raw[:80]} {h.get('Allow')}")
    st, raw, _ = call("GET", "/launcher/news?limit=abc")
    check("a bad number is a 400, not a crash", st == 400 and j(raw).get("error") == "bad_request", f"{st} {raw[:100]}")
    st, raw, _ = call("GET", "/launcher/news?limit=2")
    check("news?limit=2 gives at most 2", st == 200 and len(j(raw).get("items", [])) <= 2, st)
    st, raw, h = call("GET", "/launcher/test/crash")
    body = j(raw)
    rid = h.get("X-Request-Id", "")
    check("a crash is a JSON 500 with its error id", st == 500 and body.get("error") == "server_error" and rid in body.get("message", "")
          and "Traceback" not in raw.decode(errors="replace"), raw[:160])
    st, raw, h = call("GET", "/launcher/catalog")
    check("answers carry rate-limit headers", st == 200 and h.get("X-RateLimit-Limit") and h.get("X-RateLimit-Remaining") is not None,
          f"{h.get('X-RateLimit-Limit')} / {h.get('X-RateLimit-Remaining')}")
    ops("limits", limits={"unmatched": [3, 60]})
    got = [call("GET", "/launcher/zz-limit-check") for _ in range(4)]
    st, raw, h = got[-1]
    check("over a limit: 429 with Retry-After", st == 429 and j(raw).get("error") == "slow_down" and 0 < int(h.get("Retry-After", "0")) <= 61
          and h.get("X-RateLimit-Remaining") == "0", f"{[g[0] for g in got]} retry {h.get('Retry-After')}")
    ops("limits", limits=None)
    st, raw, _ = call("GET", "/launcher/login?challenge=short&port=1&state=x", follow=False)
    check("a browser page still answers with HTML", st == 400 and b"<!doctype" in raw.lower(), st)
    return rid


def sessions():
    call("POST", "/launcher/test/set", {"identity": "tester", "conn": True, "discord": "ok"})
    a, b = sign_in(), sign_in()
    check("two launcher sign-ins", a and b and a != b)
    st, raw, _ = call("GET", "/launcher/sessions", token=a)
    mine = j(raw).get("sessions", [])
    cur = [s for s in mine if s["current"]]
    check("sessions lists both, this one marked", st == 200 and len(mine) >= 2 and len(cur) == 1 and cur[0]["kind"] == "launcher"
          and cur[0]["device"] == "Windows launcher 1.6.0", [(s["kind"], s["current"]) for s in mine])
    other = next(s["id"] for s in mine if not s["current"])
    st, raw, _ = call("POST", "/launcher/sessions/revoke", {"id": "nothex"}, token=a)
    check("revoke refuses a bad id", st == 400, st)
    st, raw, _ = call("POST", "/launcher/sessions/revoke", {"id": "0" * 12}, token=a)
    check("revoke: an unknown id is a 404", st == 404, st)
    st, raw, _ = call("POST", "/launcher/sessions/revoke", {"id": other}, token=a)
    check("revoke one device", st == 200 and j(raw).get("ended") == 1 and not j(raw).get("signed_out"), raw[:100])
    st, _, _ = call("GET", "/launcher/me", token=b)
    check("that device is signed out", st == 401, st)
    c = sign_in()
    st, raw, _ = call("POST", "/launcher/sessions/revoke", {"others": True}, token=c)
    check("sign out everywhere else", st == 200 and j(raw).get("ended", 0) >= 1, raw[:100])
    st1, _, _ = call("GET", "/launcher/me", token=a)
    st2, _, _ = call("GET", "/launcher/me", token=c)
    check("...the others ended, this one kept", st1 == 401 and st2 == 200, f"{st1} {st2}")
    cookie = web_sign_in()
    check("website sign-in", bool(cookie))
    st, raw, _ = call("GET", "/launcher/web/sessions", cookie=cookie)
    seen = j(raw).get("sessions", [])
    kinds = sorted(s["kind"] for s in seen)
    check("the website sees both kinds, and the launcher's version", st == 200 and "website" in kinds and "launcher" in kinds
          and any(s["kind"] == "launcher" and s.get("client") == "1.6.0" for s in seen), [(s["kind"], s.get("client")) for s in seen])
    st, raw, h = call("POST", "/launcher/web/sessions/revoke", {"all": True}, cookie=cookie)
    check("website: sign out everywhere clears the cookie", st == 200 and j(raw).get("signed_out") and "pg_web=" in (h.get("Set-Cookie") or ""),
          f"{st} {raw[:80]}")
    st, _, _ = call("GET", "/launcher/me", token=c)
    check("...and the launcher too", st == 401, st)
    d = sign_in()
    r = ops("leave")
    st, _, _ = call("GET", "/launcher/me", token=d)
    check("leaving the server ends their sessions", r.get("ended", 0) >= 1 and st == 401, f"{r} {st}")
    return sign_in()


def notify(tok):
    st, raw, _ = call("GET", "/launcher/notify", token=tok)
    kinds = {k["key"]: k for k in j(raw).get("kinds", [])}
    check("notify: three kinds, all off, testers' allowed", st == 200 and set(kinds) == {"blackthorn", "launcher", "rngquest"}
          and not any(k["on"] for k in kinds.values()) and kinds["blackthorn"]["allowed"], raw[:200])
    st, raw, _ = call("POST", "/launcher/notify", {"blackthorn": True, "launcher": True, "bogus": True}, token=tok)
    on = sorted(k["key"] for k in j(raw).get("kinds", []) if k["on"])
    check("notify: turn two on", st == 200 and on == ["blackthorn", "launcher"], on)
    st, raw, _ = call("POST", "/launcher/notify", ["not", "an object"], token=tok)
    check("notify: a JSON list is a 400", st == 400, st)
    post_id = int(time.time() * 1000)   # (a new post and version each run: the store remembers what was sent)
    ver = f"1.0.{post_id % 1000000}.0"
    r = ops("notify_post", channel="🔒・tester-builds", title=f"Blackthorn {ver} · PC", id=post_id)
    got = [d for d in r.get("dms", []) if d["to"] == USER_ID and ver in (d["title"] or "")]
    check("a build post DMs a tester who asked", len(got) == 1, r.get("dms", [])[-2:])
    r = ops("notify_post", channel="🔒・tester-builds", title=f"Blackthorn {ver} · PC", id=post_id)
    got = [d for d in r.get("dms", []) if d["to"] == USER_ID and ver in (d["title"] or "")]
    check("...once (the same post again sends nothing)", len(got) == 1, len(got))
    r = ops("notify_post", channel="🔒・tester-builds", title="🗳️ Played Blackthorn 1.0.99.0?")
    check("a post that isn't a build sends nothing", not any("Played" in (d["title"] or "") for d in r.get("dms", [])))
    r = ops("notify_post", channel="🧾・update-logs", title="RNG Quest 1.9")
    check("RNG Quest updates: off, so nothing", not any("RNG Quest 1.9" in (d["title"] or "") for d in r.get("dms", [])))
    call("POST", "/launcher/test/set", {"identity": "member"})
    st, raw, _ = call("GET", "/launcher/notify", token=tok)
    bt = next((k for k in j(raw).get("kinds", []) if k["key"] == "blackthorn"), {})
    check("not a tester: test builds aren't allowed", st == 200 and bt.get("allowed") is False, bt)
    r = ops("notify_post", channel="🔒・tester-builds", title="Blackthorn 1.0.98.0 · PC")
    check("...and their DM isn't sent", not any("1.0.98.0" in (d["title"] or "") for d in r.get("dms", [])))
    call("POST", "/launcher/test/set", {"identity": "tester"})


def drafts(tok, original):
    ops("drafts_reset")
    call("POST", "/launcher/test/set", {"releases": original})
    r = ops("drafts_scan")
    check("drafts: the first look only remembers what's there", r.get("made") == [] and not r.get("cards"), r)
    asset = str(WORK / "catalog.json")
    new = original + [
        {"tag": "blackthorn-pc-v1.0.13.0", "name": "Blackthorn 1.0.13.0", "notes": "- Chapter 4 greybox\r\n- Fixes", "published": "2026-12-09T09:00:00Z",
         "assets": [{"name": "Blackthorn_TestBuild_1.0.13.0_Setup.exe", "path": asset}]},
        {"tag": "launcher-v9.9.9", "name": "Launcher 9.9.9", "notes": "- Faster", "published": "2026-12-09T09:05:00Z",
         "assets": [{"name": "ParasiteGamesLauncher_Setup_9.9.9.exe", "path": asset}]},
        {"tag": "blackthorn-pc-v1.0.14.0", "name": "nightly", "notes": "", "published": "2026-12-09T09:06:00Z", "prerelease": True,
         "assets": [{"name": "Blackthorn_TestBuild_1.0.14.0_Setup.exe", "path": asset}]},
        {"tag": "blackthorn-xbox-v1.0.13.0", "name": "Xbox", "notes": "Xbox", "published": "2026-12-09T09:07:00Z", "assets": []},
        {"tag": "something-else-v1", "name": "other", "notes": "", "published": "2026-12-09T09:08:00Z",
         "assets": [{"name": "x.exe", "path": asset}]}]
    call("POST", "/launcher/test/set", {"releases": new})
    r = ops("drafts_scan")
    made = {d["tag"]: d for d in r.get("made", [])}
    check("drafts: a new build and a launcher release (not the nightly, the stranger, or the Xbox with no package yet)",
          sorted(made) == ["blackthorn-pc-v1.0.13.0", "launcher-v9.9.9"], sorted(made))
    cards = r.get("cards", [])
    btns = [c.get("buttons") for c in cards]
    check("drafts: two cards in the staff channel with their buttons", len(cards) == 2
          and any(b and any(x and x.startswith("rd:ping:") for x in b) for b in btns)
          and any(b and any(x and x.startswith("rd:post:") for x in b) and not any(x and x.startswith("rd:ping:") for x in b) for b in btns),
          btns)
    b = made.get("blackthorn-pc-v1.0.13.0", {})
    check("drafts: the build's post is ready", b.get("title") == "1.0.13.0 · PC" and b.get("game") == "blackthorn"
          and "\r" not in b.get("notes", ""), b)
    next(x for x in new if x["tag"] == "blackthorn-xbox-v1.0.13.0")["assets"] = [{"name": "Blackthorn_1.0.13.0_x64.msix", "path": asset}]
    call("POST", "/launcher/test/set", {"releases": new})
    r = ops("drafts_scan")
    check("drafts: the Xbox build once its package is up", [d["tag"] for d in r.get("made", [])] == ["blackthorn-xbox-v1.0.13.0"]
          and r["made"][0]["title"] == "1.0.13.0 · Xbox", [d.get("tag") for d in r.get("made", [])])
    r = ops("drafts_scan")
    check("drafts: nothing twice", r.get("made") == [], r.get("made"))
    r = ops("drafts_publish", id=b.get("id"), ping=True)
    ann = (r.get("announced") or [{}])[-1]
    check("drafts: Post + ping goes through announce", ann.get("game") == "blackthorn" and ann.get("version") == "1.0.13.0 · PC"
          and ann.get("ping") is True and ann.get("by") == "Test Staff" and r.get("draft", {}).get("status") == "posted", ann)
    check("...and the tester who asked gets a DM", any(d["to"] == USER_ID and "1.0.13.0" in (d["title"] or "") for d in r.get("dms", [])),
          r.get("dms", [])[-2:])
    lid = made.get("launcher-v9.9.9", {}).get("id")
    r = ops("drafts_publish", id=lid, ping=True)
    post = (r.get("announcements") or [{}])[-1]
    check("drafts: a launcher release goes to announcements, never with a ping", post.get("title") == "ParasiteGames Launcher 9.9.9"
          and not post.get("content"), post)
    check("...with launcher-update DMs for who asked", any(d["to"] == USER_ID and "Launcher 9.9.9" in (d["title"] or "") for d in r.get("dms", [])))
    return new


def stats(tok, crash_id):
    st, raw, _ = call("GET", "/launcher/build?game=blackthorn-pc", token=tok)
    check("a tester downloads the newest build", st == 200 and j(raw).get("version") == "1.0.13.0" and j(raw).get("url"), raw[:120])
    st, raw, _ = call("POST", "/launcher/playtime", {"version": "1.0.13.0", "minutes": 42}, token=tok)
    check("...and plays it", st == 200, st)
    r = ops("testerstats")
    data = r.get("data", {})
    check("testerstats: 1 of 2 testers on 1.0.13.0, the other listed", data.get("newest") == "1.0.13.0" and data.get("testers") == 2
          and data.get("have") == 1 and 777000777 in data.get("behind", []), data)
    row = next((x for x in data.get("rows", []) if x["version"] == "1.0.13.0"), {})
    check("testerstats: the build's row", row.get("downloads") == 1 and row.get("players") == 1 and row.get("hours", 0) >= 0.7, row)
    w = ops("weekly")
    f = w.get("fields", {})
    check("weekly report: people, downloads, launcher versions", "on the launcher" in f.get("People", "")
          and "1.0.13.0" in f.get("Downloads (people)", "") and "1.6.0" in f.get("Launcher versions in use", ""), f)
    st, raw, _ = call("GET", "/launcher/admin/metrics", token=tok)
    check("metrics: not for testers", st == 403, st)
    call("POST", "/launcher/test/set", {"identity": "staff"})
    st, raw, _ = call("GET", "/launcher/admin/metrics", token=tok)
    call("POST", "/launcher/test/set", {"identity": "tester"})
    m = j(raw)
    check("metrics: staff see routes, errors and status", st == 200 and m.get("requests", 0) > 10 and "GET /launcher/build" in m.get("routes", {})
          and any(e["id"] == crash_id for e in m.get("recent_errors", [])) and m.get("status") and m.get("sessions", {}).get("live", 0) >= 1,
          {k: m.get(k) for k in ("requests", "errors", "limited")})
    e = ops("api_embed")
    check("/api's embed", "requests" in (e.get("description") or "") and "Status checks" in e.get("fields", []), e)


def alerts_and_reminders():
    r = ops("incident", component="website", open=True)
    check("an outage opens: a staff post and a DM to the owner", any("🔴" in x and "Website" in x for x in r.get("lines", []))
          and any("Website" in (p.get("text") or "") for p in r.get("posts", [])) and any(d["to"] == "1111" for d in r.get("dms", [])), r)
    r = ops("incident", component="website", open=False)
    check("...and closes", any("🟢" in x and "back after" in x for x in r.get("lines", [])), r.get("lines"))
    r = ops("incident", component="website", open=False)
    check("...said once", r.get("lines") == [], r.get("lines"))
    r = ops("remind", when="in 2h")
    check("a reminder: set 2 h ahead, sent when due", 7190 <= r.get("in", 0) <= 7210 and r.get("sent") == 1
          and (r.get("dm") or [{}])[-1].get("text") == "feed the cat", r)
    check("reminders refuse nonsense, under a minute and over 60 days", all(r.get("refused", [None])), r.get("refused"))
    check("the next duo boss", isinstance(r.get("boss"), int) and (r["boss"] // 3600) % 3 == 2, r.get("boss"))


def main():
    original = json.loads((WORK / "releases.json").read_text(encoding="utf-8"))
    try:
        crash_id = errors_and_limits()
        tok = sessions()
        notify(tok)
        drafts(tok, original)
        stats(tok, crash_id)
        alerts_and_reminders()
        call("POST", "/launcher/notify", {"blackthorn": False, "launcher": False}, token=tok)
    finally:
        call("POST", "/launcher/test/set", {"releases": original, "identity": "tester"})
        ops("drafts_reset")
    print("\nALL PASSED" if not FAILS else f"\n{len(FAILS)} FAILED: " + ", ".join(FAILS))
    sys.exit(1 if FAILS else 0)


if __name__ == "__main__":
    main()
