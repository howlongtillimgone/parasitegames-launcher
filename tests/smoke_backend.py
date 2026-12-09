"""Walks the launcher's API on the test backend (tests/test_backend.py) the way the launcher does, without the launcher.
    python tests/smoke_backend.py [--api http://localhost:8799]"""
import argparse
import base64
import hashlib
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


def call(method, path, body=None, token=None, follow=True):
    req = urllib.request.Request(A + path if path.startswith("/") else path, method=method,
                                 data=json.dumps(body).encode() if body is not None else None)
    if body is not None:
        req.add_header("Content-Type", "application/json")
    if token:
        req.add_header("Authorization", "Bearer " + token)
    opener = urllib.request.build_opener() if follow else urllib.request.build_opener(NoRedirect)
    try:
        with opener.open(req, timeout=20) as r:
            raw = r.read()
            return r.status, raw, r.headers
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


def sign_in(port=50555):
    verifier = base64.urlsafe_b64encode(secrets.token_bytes(32)).rstrip(b"=").decode()
    challenge = base64.urlsafe_b64encode(hashlib.sha256(verifier.encode()).digest()).rstrip(b"=").decode()
    lstate = secrets.token_urlsafe(12)
    loc = f"/launcher/login?challenge={challenge}&port={port}&state={lstate}"
    for _ in range(5):   # login -> pretend Discord -> back to the launcher's loopback address
        st, raw, h = call("GET", loc, follow=False)
        if st not in (301, 302, 303, 307):
            return None, f"stopped at {st} {raw[:120]}"
        loc = h["Location"]
        if loc.startswith(f"http://127.0.0.1:{port}/"):
            break
    q = urllib.parse.parse_qs(urllib.parse.urlparse(loc).query)
    if q.get("state", [""])[0] != lstate:
        return None, "state mismatch"
    if "error" in q:
        return None, "error=" + q["error"][0]
    code = q["code"][0]
    st, raw, _ = call("POST", "/launcher/token", {"code": code, "verifier": "wrong" + verifier[5:]})
    check("token refuses a wrong verifier", st == 400 and j(raw).get("error") in ("bad_verifier", "expired"), st)
    # (the code was used up by the wrong try: sign in again properly)
    verifier = base64.urlsafe_b64encode(secrets.token_bytes(32)).rstrip(b"=").decode()
    challenge = base64.urlsafe_b64encode(hashlib.sha256(verifier.encode()).digest()).rstrip(b"=").decode()
    loc = f"/launcher/login?challenge={challenge}&port={port}&state={lstate}"
    for _ in range(5):
        st, raw, h = call("GET", loc, follow=False)
        loc = h["Location"]
        if loc.startswith(f"http://127.0.0.1:{port}/"):
            break
    code = urllib.parse.parse_qs(urllib.parse.urlparse(loc).query)["code"][0]
    st, raw, _ = call("POST", "/launcher/token", {"code": code, "verifier": verifier})
    if st != 200:
        return None, f"token {st} {raw[:120]}"
    st2, raw2, _ = call("POST", "/launcher/token", {"code": code, "verifier": verifier})
    check("a code works only once", st2 == 400, st2)
    return j(raw)["token"], ""


def main():
    call("POST", "/launcher/test/set", {"identity": "tester", "conn": True, "discord": "ok", "reset_links": True})
    st, raw, _ = call("GET", "/launcher/catalog")
    cat = j(raw)
    check("catalog", st == 200 and len(cat.get("games", [])) == 3, [g["key"] for g in cat.get("games", [])])
    st, raw, _ = call("GET", "/launcher/me")
    check("me needs sign-in", st == 401, st)
    st, raw, _ = call("GET", "/launcher/login?challenge=short&port=1&state=x", follow=False)
    check("login refuses bad input", st == 400, st)

    tok, why = sign_in()
    check("sign in (tester)", tok is not None, why)
    if not tok:
        return
    st, raw, _ = call("GET", "/launcher/me", token=tok)
    me = j(raw)
    check("me: tester", st == 200 and me.get("tester") and me.get("member"), {k: me.get(k) for k in ("member", "tester", "staff")})
    check("me: Discord's Roblox connection offered", (me.get("discord_roblox") or {}).get("name") == "DiscordConnectedRbx")
    check("me: apply link", (me.get("apply") or {}).get("url", "").startswith("https://discord.com/channels/"))

    st, raw, _ = call("GET", "/launcher/build?game=blackthorn-pc", token=tok)
    b = j(raw)
    check("build for a tester", st == 200 and b.get("version") and b.get("url"), {k: b.get(k) for k in ("version", "size", "file")})
    if b.get("url"):
        req = urllib.request.Request(b["url"], headers={"Range": "bytes=0-1023"})
        with urllib.request.urlopen(req, timeout=20) as r:
            part = r.read()
            check("download link serves ranges", r.status == 206 and len(part) == 1024 and part[:2] == b"MZ", r.status)
        bad = b["url"].replace("sig=", "sig=0")
        st, _, _ = call("GET", bad)
        check("a tampered link is refused", st == 403, st)

    # the bot has just restarted and hasn't got the member list yet: "starting", never "not a tester"
    call("POST", "/launcher/test/set", {"ready": False})
    st, raw, _ = call("GET", "/launcher/me", token=tok)
    check("just restarted -> 503 starting (not 'not a member')", st == 503 and j(raw).get("error") == "starting", st)
    st, raw, _ = call("GET", "/launcher/build?game=blackthorn-pc", token=tok)
    check("just restarted -> build says starting too", st == 503 and j(raw).get("error") == "starting", st)
    call("POST", "/launcher/test/set", {"ready": True})

    # the role goes: access ends at the next check
    call("POST", "/launcher/test/set", {"identity": "member"})
    st, raw, _ = call("GET", "/launcher/me", token=tok)
    check("role removed -> not a tester", st == 200 and j(raw).get("tester") is False and j(raw).get("member") is True)
    st, raw, _ = call("GET", "/launcher/build?game=blackthorn-pc", token=tok)
    check("role removed -> no build", st == 403 and j(raw).get("error") == "not_tester", st)
    call("POST", "/launcher/test/set", {"identity": "outsider"})
    st, raw, _ = call("GET", "/launcher/build?game=blackthorn-pc", token=tok)
    check("left the server -> no build", st == 403 and j(raw).get("error") == "not_member", st)
    call("POST", "/launcher/test/set", {"identity": "staff"})
    st, raw, _ = call("GET", "/launcher/me", token=tok)
    check("staff count as testers", j(raw).get("tester") is True and j(raw).get("staff") is True)
    call("POST", "/launcher/test/set", {"identity": "tester"})

    # Roblox: the account connected to their Discord
    st, raw, _ = call("POST", "/launcher/roblox/discord", {}, token=tok)
    check("link via Discord's connection", st == 200 and j(raw).get("linked"), raw[:120])
    st, raw, _ = call("GET", "/launcher/me", token=tok)
    check("me shows the link", (j(raw).get("roblox") or {}).get("name") == "DiscordConnectedRbx")
    st, raw, _ = call("POST", "/launcher/roblox/start", {}, token=tok)
    check("Roblox sign-in refused while linked", st == 409, st)
    st, raw, _ = call("POST", "/launcher/roblox/unlink", {}, token=tok)
    check("unlink", st == 200, raw[:80])

    # Roblox: its own sign-in (OAuth 2.0 + PKCE), through the pretend Roblox page
    st, raw, _ = call("POST", "/launcher/roblox/start", {}, token=tok)
    url = j(raw).get("url", "")
    check("Roblox sign-in link", st == 200 and "code_challenge=" in url and "code_challenge_method=S256" in url, st)
    st, raw, _ = call("GET", url)   # follows: pretend Roblox -> the bot's callback page
    check("Roblox callback page says linked", st == 200 and b"Linked!" in raw, raw[:200])
    st, raw, _ = call("GET", "/launcher/me", token=tok)
    check("me shows the Roblox sign-in link", (j(raw).get("roblox") or {}).get("id") == "5550001")
    st, raw, _ = call("GET", url)
    check("a Roblox sign-in link works once", st == 200 and b"expired" in raw)

    st, raw, _ = call("GET", "/launcher/update")
    check("launcher update (none released yet)", st == 200 and j(raw).get("version") is None, raw[:100])

    # cancelled sign-in goes back to the launcher with an error
    call("POST", "/launcher/test/set", {"discord": "cancel"})
    t2, why = sign_in(port=50556)
    check("cancelled sign-in", t2 is None and "cancelled" in why, why)
    call("POST", "/launcher/test/set", {"discord": "ok"})

    st, _, _ = call("POST", "/launcher/logout", {}, token=tok)
    st, raw, _ = call("GET", "/launcher/me", token=tok)
    check("signed out", st == 401, st)
    st, raw, _ = call("GET", "/launcher/test/state")
    print("events:", *j(raw).get("events", [])[-8:], sep="\n  ")


main()
print("\n" + ("ALL PASSED" if not FAILS else f"{len(FAILS)} FAILED: {FAILS}"))
sys.exit(1 if FAILS else 0)
