"""Walks the bot's 1.6 routes on the test backend (tests/test_backend.py): bug reports with pictures, Blackthorn
achievements, the website's leaderboards, hall of fame, roadmap votes, public profiles and showcase.
    python tests/smoke_site16.py [--api http://localhost:8799]"""
import argparse
import base64
import hashlib
import io
import json
import secrets
import sys
import urllib.error
import urllib.parse
import urllib.request

ap = argparse.ArgumentParser()
ap.add_argument("--api", default="http://localhost:8799")
A = ap.parse_args().api
FAILS = []


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *a, **k):
        return None


def call(method, path, body=None, token=None, follow=True, cookie=None, raw_body=None):
    data = raw_body if raw_body is not None else (json.dumps(body).encode() if body is not None else None)
    req = urllib.request.Request(A + path if path.startswith("/") else path, method=method, data=data)
    if data is not None:
        req.add_header("Content-Type", "application/json")
    if token:
        req.add_header("Authorization", "Bearer " + token)
    if cookie:
        req.add_header("Cookie", cookie)
    opener = urllib.request.build_opener() if follow else urllib.request.build_opener(NoRedirect)
    try:
        with opener.open(req, timeout=60) as r:
            return r.status, r.read(), r.headers
    except urllib.error.HTTPError as e:
        return e.code, e.read(), e.headers
    except (ConnectionError, urllib.error.URLError) as e:   # (a refused huge upload can close the connection)
        return 0, str(e).encode(), {}


def j(raw):
    try:
        return json.loads(raw)
    except ValueError:
        return {"_raw": raw[:200]}


def check(name, cond, extra=""):
    print(("PASS " if cond else "FAIL ") + name + (f"  ({extra})" if extra else ""))
    if not cond:
        FAILS.append(name)


def sign_in(port=50556):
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
    st, raw, _ = call("POST", "/launcher/token", {"code": code, "verifier": verifier})
    return j(raw).get("token")


def web_sign_in():
    """The website's sign-in: login -> pretend Discord -> callback, which sets the pg_web cookie."""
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


def png(w=1200, h=700, colour=(30, 60, 160)):
    from PIL import Image
    out = io.BytesIO()
    Image.new("RGB", (w, h), colour).save(out, "PNG")
    return base64.b64encode(out.getvalue()).decode()


def state():
    return j(call("GET", "/launcher/test/state")[1])


def main():
    call("POST", "/launcher/test/set", {"identity": "tester", "conn": True, "discord": "ok", "site_seed": True})
    tok = sign_in()
    check("signed in (tester)", tok is not None)

    # ---- bug reports with pictures ----
    st, raw, _ = call("POST", "/launcher/bug", {"game": "blackthorn", "title": "Door in Ward C", "what": "The door opens into the wall."})
    check("bug: needs sign-in", st == 401, st)
    st, raw, _ = call("POST", "/launcher/bug", {"game": "blackthorn", "title": "x", "what": "y"}, tok)
    check("bug: too short is refused", st == 400 and j(raw).get("error") == "too_short", raw[:80])
    st, raw, _ = call("POST", "/launcher/bug", {"game": "nope", "title": "Door in Ward C", "what": "The door opens into the wall."}, tok)
    check("bug: unknown game is refused", st == 400 and j(raw).get("error") == "bad_game", raw[:80])
    before = len(state()["bug_posts"])
    st, raw, _ = call("POST", "/launcher/bug", {
        "game": "blackthorn", "title": "Door in Ward C", "what": "The door opens into the wall and I fell through.", "steps": "Walk into it.",
        "where": "Ward C", "version": "1.0.12.0", "platform": "PC", "pc": {"os": "Windows 10", "cpu": "i7", "gpu": "Quadro", "ram": "32 GB"},
        "log": "line one\nline two", "pictures": [{"name": "a.png", "data": png()}, {"name": "junk", "data": base64.b64encode(b"not a picture").decode()}]}, tok)
    d = j(raw)
    check("bug: a tester's Blackthorn report is posted", st == 200 and d.get("pictures") == 1 and d.get("skipped") == 1, raw[:160])
    posts = state()["bug_posts"]
    p = posts[-1] if len(posts) > before else {}
    check("bug: in the testers' channel, picture + log attached, picture in the card",
          p.get("files") == ["bug_1.jpg", "Player_1.0.12.0.log"] and p.get("image") == "attachment://bug_1.jpg" and "PC" in p.get("fields", []), p)
    check("bug: the picture is a fresh, small JPEG", 0 < (p.get("sizes") or [0])[0] < 400_000, p.get("sizes"))
    st, raw, _ = call("POST", "/launcher/bug", {"game": "rngquest", "title": "Pet stuck", "what": "My pet is stuck in the wall of the lobby.",
                                                 "platform": "Roblox", "pictures": [{"data": png(500, 300)}] * 6}, tok)
    pub = state()["public_bug_posts"]
    check("bug: an RNG Quest report goes to the public channel, at most 4 pictures",
          st == 200 and j(raw).get("pictures") == 4 and pub and pub[-1]["files"] == ["bug_1.jpg", "bug_2.jpg", "bug_3.jpg", "bug_4.jpg"], raw[:120])
    big = json.dumps({"game": "rngquest", "title": "Huge", "what": "x" * 20, "log": "y" * (25 * 1024 * 1024)}).encode()
    st, raw, _ = call("POST", "/launcher/bug", token=tok, raw_body=big)
    check("bug: a body over 24 MB is refused", st in (413, 0), st)
    st, raw, _ = call("GET", "/launcher/bugs/mine", token=tok)
    mine = j(raw).get("reports", [])
    check("bugs/mine: both reports, open", st == 200 and {r["title"] for r in mine} >= {"Door in Ward C", "Pet stuck"} and all(r["status"] == "open" for r in mine[:2]),
          [(r["title"], r["label"]) for r in mine])

    # ---- achievements ----
    st, raw, _ = call("POST", "/launcher/achievements", {"game": "blackthorn", "earned": {"ch1_done": 1765000000, "lights_on": 0, "made_up": 1}}, tok)
    d = j(raw)
    check("achievements: synced (unknown ids ignored)", st == 200 and d.get("earned") == 2 and sorted(d.get("new", [])) == ["ch1_done", "lights_on"] and d.get("of") == 17, raw[:200])
    st, raw, _ = call("POST", "/launcher/achievements", {"game": "blackthorn", "earned": {"ch1_done": 1765000000, "lights_on": 0}}, tok)
    check("achievements: the same again is nothing new", j(raw).get("new") == [], raw[:120])
    st, raw, _ = call("GET", "/launcher/achievements/stats")
    check("achievements: rarity", j(raw).get("players") == 1 and j(raw).get("rarity", {}).get("ch1_done") == 100, raw[:120])
    st, raw, _ = call("GET", "/launcher/profile", token=tok)
    check("profile: includes the achievements", (j(raw).get("achievements") or {}).get("earned") == 2, (j(raw).get("achievements") or {}).get("earned"))
    call("POST", "/launcher/achievements", {"game": "blackthorn", "hide": True}, tok)
    st, raw, _ = call("GET", "/launcher/profile", token=tok)
    check("achievements: turned off, the bot forgets them", j(raw).get("achievements") is None and j(call("GET", "/launcher/achievements/stats")[1]).get("players") == 0)
    call("POST", "/launcher/achievements", {"game": "blackthorn", "earned": {"ch1_done": 1765000000}}, tok)

    # ---- the website: leaderboards and hall of fame ----
    st, raw, _ = call("GET", "/launcher/site/boards")
    rows = [r for b in j(raw).get("week", []) + j(raw).get("season", []) for r in b.get("rows", [])]
    check("site boards: Roblox names, never Discord names", st == 200 and rows and all("member" not in r for r in rows) and rows[0]["name"] == "Kxra", raw[:120])
    st, raw, _ = call("GET", "/launcher/site/hall")
    h = j(raw)
    check("hall of fame: the rarest roll first", st == 200 and h.get("rarest") and h["rarest"][0].get("odds") == 2500000 and "Kxra" in h["rarest"][0]["text"], raw[:200])

    # ---- the website: sign-in, roadmap votes ----
    st, raw, _ = call("POST", "/launcher/web/vote", {"id": "7001", "way": "up"})
    check("vote: needs sign-in", st == 401, st)
    cookie = web_sign_in()
    check("website sign-in sets the cookie", cookie is not None)
    st, raw, _ = call("GET", "/launcher/web/roadmap", cookie=cookie)
    d = j(raw)
    items = {i["id"]: i for s in d.get("sections", []) for i in s["items"]}
    check("roadmap: signed in, cards with ids and votes", st == 200 and d.get("signed_in") and items.get("7001", {}).get("up") == 2 and items.get("7003", {}).get("open") is False,
          {k: (v["up"], v["down"], v["open"]) for k, v in items.items()})
    st, raw, _ = call("POST", "/launcher/web/vote", {"id": "7001", "way": "up"}, cookie=cookie)
    check("vote up: counts as their vote", st == 200 and j(raw).get("up") == 3 and j(raw).get("mine") == "up", raw[:120])
    st, raw, _ = call("POST", "/launcher/web/vote", {"id": "7002", "way": "down"}, cookie=cookie)
    check("vote down on an approved card", st == 200 and j(raw).get("down") == 2, raw[:120])
    st, raw, _ = call("GET", "/launcher/web/roadmap", cookie=cookie)
    items = {i["id"]: i for s in j(raw).get("sections", []) for i in s["items"]}
    check("roadmap: shows your own votes", items["7001"]["mine"] == "up" and items["7002"]["mine"] == "down")
    st, raw, _ = call("POST", "/launcher/web/vote", {"id": "7001", "way": "none"}, cookie=cookie)
    check("vote taken back", j(raw).get("up") == 2 and j(raw).get("mine") is None, raw[:120])
    st, raw, _ = call("POST", "/launcher/web/vote", {"id": "7003", "way": "up"}, cookie=cookie)
    check("a done card takes no votes", st == 400, st)
    st, raw, _ = call("GET", "/launcher/web/roadmap")
    check("roadmap signed out: no votes of your own", j(raw).get("signed_in") is False and all(i["mine"] is None for s in j(raw)["sections"] for i in s["items"]))

    # ---- the website: public profiles ----
    st, raw, _ = call("GET", "/launcher/web/public", cookie=cookie)
    check("public profile: off unless switched on", st == 200 and j(raw).get("public") is False and j(raw).get("slug") == "test-tester", raw[:160])
    st, raw, _ = call("GET", "/launcher/site/profile/test-tester")
    check("a private profile isn't there", st == 404, st)
    st, raw, _ = call("POST", "/launcher/web/public", {"public": True, "slug": "A!", "show": {}}, cookie=cookie)
    check("public profile: a bad address is refused", st == 400 and j(raw).get("error") == "bad_slug", raw[:120])
    st, raw, _ = call("POST", "/launcher/web/public", {"public": True, "slug": "tester-one", "show": {"roblox": False, "level": True}}, cookie=cookie)
    check("public profile: switched on", st == 200 and j(raw).get("public") is True and j(raw).get("url", "").endswith("/profile/?u=tester-one"), raw[:160])
    st, raw, _ = call("GET", "/launcher/site/profile/tester-one")
    p = j(raw)
    check("public profile: shows what they chose, nothing private",
          st == 200 and p.get("name") == "Test Tester" and "roblox" not in p and "level" in p and (p.get("achievements") or {}).get("earned") == 1
          and not any(k in p for k in ("joined", "id", "discord", "playtime")) and p.get("roles") == ["Blackthorn Tester"], sorted(p))
    st, raw, _ = call("GET", "/launcher/site/profiles")
    check("profiles list and tester board", st == 200 and [r["slug"] for r in j(raw).get("profiles", [])] == ["tester-one"], raw[:200])
    call("POST", "/launcher/web/public", {"public": False, "slug": "tester-one"}, cookie=cookie)
    st, raw, _ = call("GET", "/launcher/site/profile/tester-one")
    check("public profile: off again, gone at once", st == 404, st)
    call("POST", "/launcher/web/public", {"public": True, "slug": "tester-one"}, cookie=cookie)

    # ---- the website: the showcase ----
    st, raw, _ = call("GET", "/launcher/site/showcase")
    items = j(raw).get("items", [])
    check("showcase: only the picture its poster shared", st == 200 and [i["id"] for i in items] == ["8001"], [i["id"] for i in items])
    check("showcase: credit, caption without Discord emoji, link to their public profile",
          items and items[0]["name"] == "Test Tester" and items[0]["caption"] == "My first Divine roll!!" and items[0]["profile"] == "tester-one", items[:1])
    st, raw, h = call("GET", "/launcher/site/showcase/img/8001.jpg")
    check("showcase: the saved picture is a clean JPEG", st == 200 and raw[:2] == b"\xff\xd8" and b"secret place" not in raw, (st, len(raw)))
    st, raw, _ = call("GET", "/launcher/site/showcase/img/8002.jpg")
    check("showcase: an unshared picture isn't served", st == 404, st)


main()
print("\n" + ("ALL PASSED" if not FAILS else f"{len(FAILS)} FAILED: {FAILS}"))
sys.exit(1 if FAILS else 0)
