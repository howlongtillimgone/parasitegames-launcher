"""A stand-in for the bot, for testing the launcher on this PC without touching the real bot or Discord.

It runs the bot's real launcher_api.py (same routes, same sign-in, session, tester and download code) with:
  - a pretend server: members and roles kept here, switched with POST /launcher/test/set
  - a pretend Discord and Roblox sign-in page that approves at once as whoever /launcher/test/set says
  - builds from a folder (FolderSource) instead of the GitHub repo: tests/work/releases.json
  - its own data folder (tests/work/data), so the bot's real data/ is never read or written

    python tests/test_backend.py [--port 8799]

Nothing here talks to Discord, Roblox's sign-in or GitHub. (Roblox's public game API is what the launcher calls itself.)"""
import argparse
import asyncio
import base64
import hashlib
import json
import os
import re
import secrets
import sys
import time
from pathlib import Path

HERE = Path(__file__).resolve().parent
BOT = HERE.parents[1] / "BlackthornUnity" / "Tools" / "discord" / "bot"
WORK = HERE / "work"
sys.path.insert(0, str(BOT))

ap = argparse.ArgumentParser()
ap.add_argument("--port", type=int, default=8799)
args = ap.parse_args()
PUBLIC = f"http://localhost:{args.port}"

(WORK / "data").mkdir(parents=True, exist_ok=True)
import features  # noqa: E402  (the bot's; its stores must point at the test folder before anything opens one)
features.DATA = WORK / "data"
import linking  # noqa: E402
import launcher_api as api  # noqa: E402
from aiohttp import web  # noqa: E402

# Roblox's OAuth app: pretend values, only so the routes are switched on (no request ever goes to Roblox)
os.environ["ROBLOX_OAUTH_CLIENT_ID"] = "test-client"
os.environ["ROBLOX_OAUTH_SECRET"] = "test-secret"
os.environ.pop("GITHUB_TOKEN", None)
# The bot's real launch-ticket key (its .env), so a test build the self-test starts accepts the ticket (never printed)
if (BOT / ".env").exists():
    for _line in (BOT / ".env").read_text(encoding="utf-8").splitlines():
        if _line.startswith("LAUNCHER_TICKET_KEY="):
            os.environ["LAUNCHER_TICKET_KEY"] = _line.split("=", 1)[1].strip()

GUILD_ID = 1557149248364085270
APPLY_ID = 1579000000000000001


class Role:
    def __init__(self, name):
        self.name = name


class Member:
    def __init__(self, uid, name, roles, staff=False):
        self.id, self.display_name, self.roles, self.staff = int(uid), name, [Role(r) for r in roles], staff
        self.display_avatar = type("A", (), {"url": "https://cdn.discordapp.com/embed/avatars/0.png"})()


class Channel:
    def __init__(self, cid, name):
        self.id, self.name = cid, name


import datetime as _dt
from types import SimpleNamespace as NS


def _at(hours):
    return _dt.datetime.now(_dt.timezone.utc) + _dt.timedelta(hours=hours)


class Msg:
    """Just enough of a Discord message for launcher_api.msg_item."""
    def __init__(self, mid, hours_ago, title=None, text="", content="", author="ParasiteGames", channel="", image=None):
        self.id, self.content, self.created_at = mid, content, _at(-hours_ago)
        self.jump_url = f"https://discord.com/channels/{GUILD_ID}/1/{mid}"
        self.author = NS(display_name=author, bot=True)
        self.webhook_id, self.attachments, self.channel = None, [], NS(name=channel)
        self.embeds = [NS(title=title, description=text, fields=[], image=NS(url=image), thumbnail=NS(url=None), author=None)] if title or text else []


class Chan:
    def __init__(self, cid, name, msgs=()):
        self.id, self.name, self.msgs = cid, name, list(msgs)
        self.sent = []

    async def history(self, limit=50):
        for m in self.msgs[:limit]:
            yield m

    async def send(self, content=None, embed=None, files=None, **kw):
        """A post (the crash catcher's report): kept to look at, with a thread like Discord's."""
        mid = 9000 + len(self.sent)
        self.sent.append({"title": embed.title if embed else None, "fields": [f.name for f in embed.fields] if embed else [],
                          "files": [f.filename for f in files or []]})

        class Posted:
            id, channel, jump_url = mid, self, f"https://discord.com/channels/{GUILD_ID}/{self.id}/{mid}"

            async def create_thread(self, name, auto_archive_duration=None):
                class Th:
                    id = mid + 1

                    async def send(self, *a, **k):
                        return None
                return Th()
        return Posted()


CHANNELS = {
    "📝・apply": Chan(APPLY_ID, "📝・apply"),
    "📢・announcements": Chan(11, "📢・announcements", [
        Msg(101, 20, "🩸 Blackthorn: Chapter 3 is coming to the PC test", "Testers: **Beneath Blackthorn** lands in the next build. "
            "Bring headphones.", channel="📢・announcements"),
        Msg(102, 70, "🎉 RNG Quest hit 12,000 visits!", "Thank you! A code is up in #🎟️・codes for the next 7 days.", channel="📢・announcements")]),
    "👀・sneak-peeks": Chan(12, "👀・sneak-peeks", [
        Msg(103, 40, "👀 Sneak peek: the Forgotten Ward", "Something is waiting in Ward C. More soon.", channel="👀・sneak-peeks")]),
    "🎲・live-drops": Chan(13, "🎲・live-drops", [
        Msg(104, 0.2, "✨ ULTIMATE roll!", "**Kxra** rolled **Voidcaller's Edge** (1 in 2,500,000) in RNG Quest"),
        Msg(105, 0.9, "🥚 HUGE hatch", "**pixelpaws** hatched a **Huge Phantom Unicorn**"),
        Msg(106, 2.5, "👑 World boss down", "**The Ironclad Leviathan** fell to 6 players in 1:42")]),
    "🎯・weekly-challenge": Chan(14, "🎯・weekly-challenge", [
        Msg(107, 30, "🎯 Weekly challenge: Dungeon Delvers", "Clear **40 dungeons** this week. Linked members who make it get a prize "
            "in the game and 🏅 Weekly Champion until Monday.")]),
}
CHANNELS["🔒・tester-bugs"] = Chan(15, "🔒・tester-bugs")
CHANNELS["📮・site-contact"] = Chan(16, "📮・site-contact")   # (the website's contact form: site_api.py)
EVENTS = [NS(name="Dev Q&A: Blackthorn", description="Ask the team anything about Blackthorn's PC test.", start_time=_at(26), end_time=_at(27),
             status=NS(name="scheduled"), location=None, channel=NS(name="🎙️ Dev Q&A"), url=f"https://discord.com/events/{GUILD_ID}/1",
             cover_image=None, user_count=23),
          NS(name="Admin abuse weekend", description="Boosts, loot rain and free Admin Eggs in RNG Quest all weekend.", start_time=_at(80),
             end_time=_at(128), status=NS(name="scheduled"), location="RNG Quest", channel=None, url=f"https://discord.com/events/{GUILD_ID}/2",
             cover_image=None, user_count=58)]


class Guild:
    id = GUILD_ID
    name = "ParasiteGames"
    icon = None
    member_count = 1234

    def __init__(self):
        self.members = {}
        self.scheduled_events = EVENTS

    def get_member(self, uid):
        return self.members.get(int(uid))

    async def fetch_member(self, uid):
        raise LookupError("not a member")


class Bot:
    def __init__(self):
        self.guilds = [Guild()]
        self.ready = True

    def is_ready(self):   # /launcher/test/set {"ready": false} pretends the bot has just restarted
        return self.ready

    def get_guild(self, gid):
        return self.guilds[0] if int(gid) == GUILD_ID else None

    async def fetch_guild(self, gid, with_counts=False):
        return NS(approximate_member_count=1234, approximate_presence_count=187)


BOT_OBJ = Bot()
EVENTS = []


class Ctx:
    CFG = {"launcher": {"public_url": PUBLIC, "port": args.port, "folder": str(WORK), "check_minutes": 1,
                        "offline_hours": 12, "apply_channel": "📝・apply", "invite": "https://discord.gg/7FPT94V4gB"},
           "blackthorn_area": {"role": "Blackthorn Tester"}, "staff_roles": ["Admin"], "link": {"reward": False},
           "games": [{"key": "blackthorn", "name": "Blackthorn", "tester_reports": "🔒・tester-bugs"}], "feedback": {"game": "blackthorn"}}
    cfg = staticmethod(lambda: Ctx.CFG)
    is_staff = staticmethod(lambda m: getattr(m, "staff", False))
    text_channel = staticmethod(lambda g, name: CHANNELS.get(name))
    event = staticmethod(lambda kind, text: EVENTS.append(f"{kind}: {text}"))

    @staticmethod
    async def log(guild, text, colour=None):
        EVENTS.append(f"log: {text}")


api.register(BOT_OBJ, Ctx())
import roadmap  # noqa: E402  (the website's roadmap reads its sections)
roadmap.ctx = Ctx()
linking.ctx = Ctx()
linking.bot_ref = BOT_OBJ

# ---- who's signing in, and what they are in the pretend server -------------------------------------------------------
USER_ID = "424242424242424242"
STATE = {"identity": "tester", "conn": True, "discord": "ok", "roblox_user": {"sub": "5550001", "preferred_username": "TestRobloxUser"}}


def apply_identity():
    g = BOT_OBJ.guilds[0]
    g.members.pop(int(USER_ID), None)
    ident = STATE["identity"]
    if ident in ("tester", "member", "staff"):
        roles = ["Blackthorn Tester"] if ident == "tester" else ["Admin"] if ident == "staff" else ["RNG Quest"]
        g.members[int(USER_ID)] = Member(USER_ID, "Test Tester", roles, staff=ident == "staff")
    api.MEMBER_CACHE.clear()


apply_identity()


def fake_authorize_url(state):
    return f"{PUBLIC}/launcher/test/discord?state={state}"


api.discord_ready = lambda: True
api.discord_authorize_url = fake_authorize_url
api.ROBLOX_OAUTH = PUBLIC + "/launcher/test/roblox"


async def fake_discord(request):
    """Discord's approve page, approving at once (or cancelling)."""
    state = request.query.get("state", "")
    if STATE["discord"] == "cancel":
        raise web.HTTPFound(f"{PUBLIC}/launcher/callback?error=access_denied&state={state}")
    info = api.LOGINS.pop(state, None)
    if info is None:
        return web.Response(text="unknown state", status=400)
    me = {"id": USER_ID, "username": "test.tester", "global_name": "Test Tester", "avatar": None}
    conns = [{"type": "roblox", "id": "5550002", "name": "DiscordConnectedRbx", "verified": True}] if STATE["conn"] else []
    return await api.finish_login(info, me, conns)


ROBLOX_CODES = {}


async def fake_roblox_authorize(request):
    q = request.query
    assert q.get("code_challenge_method") == "S256" and q.get("client_id") == "test-client"
    assert q.get("redirect_uri") == api.roblox_redirect(), q.get("redirect_uri")
    code = "rbx-" + q["state"][:8]
    ROBLOX_CODES[code] = q["code_challenge"]
    raise web.HTTPFound(f"{q['redirect_uri']}?code={code}&state={q['state']}")


async def fake_roblox_exchange(code, verifier):
    challenge = ROBLOX_CODES.pop(code, None)
    if challenge is None or api.b64url(hashlib.sha256(verifier.encode()).digest()) != challenge:
        raise RuntimeError("PKCE check failed")
    return dict(STATE["roblox_user"])


api.roblox_exchange = fake_roblox_exchange


async def fake_link_member(info, roblox_id, roblox_name):
    """linking.link_member without Discord or Roblox: the same store and the same already-taken rule."""
    taken = linking.by_roblox(roblox_id)
    if taken and taken != int(info["user"]):
        return f"{roblox_name} is already linked to another member of the server."
    L = linking.links()
    L.data["by_discord"][str(info["user"])] = {"id": roblox_id, "name": roblox_name, "display": roblox_name, "at": int(time.time())}
    L.touch()
    L.flush()
    EVENTS.append(f"link: {info['user']} -> {roblox_name} ({roblox_id})")
    return f"Linked to Roblox **{roblox_name}** (@{roblox_name})."


async def fake_unlink_member(guild, discord_id, reason):
    r = linking.links().data["by_discord"].pop(str(discord_id), None)
    linking.links().touch()
    linking.links().flush()
    return r


linking.link_member = fake_link_member
linking.unlink_member = fake_unlink_member

# ---- launcher 1.2's extras: the feedback store is the real one (in work/data); posting to Discord and Roblox is pretend
import io as _io  # noqa: E402
import feedback  # noqa: E402
import launcher_extras as extras  # noqa: E402
import rngquest  # noqa: E402
from PIL import Image, ImageDraw  # noqa: E402

feedback.ctx = Ctx()


async def _fake_post_answer(g, user, build, a, again):
    EVENTS.append(f"feedback: {user.display_name} on {build}: fun {a['fun']} scary {a['scary']} ran {a['ran']} crash {a['crash']}")


async def _fake_refresh_summary(g, build):
    EVENTS.append(f"feedback summary refreshed: {build}")

feedback.post_answer = _fake_post_answer
feedback.refresh_summary = _fake_refresh_summary


async def _fake_card(request):
    s = api.session_of(request)
    if s is None:
        return api.err(401, "signed_out", "Sign in with Discord.")
    if not linking.linked(s["user"]):
        return api.err(404, "not_linked", "Link your Roblox account to see your RNG Quest card.")
    im = Image.new("RGB", (1200, 630), (26, 20, 12))
    d = ImageDraw.Draw(im)
    d.rectangle((0, 0, 1199, 629), outline=(212, 165, 44), width=8)
    d.text((60, 60), f"RNG QUEST · {linking.linked(s['user'])['name']} (test card)", fill=(240, 220, 160))
    buf = _io.BytesIO()
    im.save(buf, "PNG")
    return web.Response(body=buf.getvalue(), content_type="image/png")


async def _fake_boards(request):
    rows = [{"name": n, "roblox_id": str(i), "value": v, "member": m} for i, (n, v, m) in enumerate(
        [("Kxra", "12.4K", None), ("pixelpaws", "9.8K", "pixel"), ("TestRobloxUser", "7.1K", "Test Tester"), ("dungeonbro", "5.5K", None)])]
    return api.ok({"week": [{"metric": "Rolls", "name": "High Rollers", "unit": "rolls", "emoji": "🎲", "rows": rows},
                            {"metric": "Clears", "name": "Dungeon Delvers", "unit": "clears", "emoji": "🏰", "rows": rows[:3]}],
                   "season": [{"metric": "Level", "name": "Top Heroes", "unit": "level", "emoji": "👑", "rows": rows}],
                   "season_id": 2, "resets": int(time.time()) + 3 * 86400})

extras.rq_card = _fake_card
extras.rq_boards = _fake_boards
rngquest.codes().data["codes"] = [{"code": "SPOOKY2026", "reward": "50 Rolls + 2 Four-Leaf Elixirs", "expires": int(time.time()) + 5 * 86400, "active": True},
                                  {"code": "WELCOME", "reward": "25 Rolls", "new_only": True, "active": True}]


# ---- test controls -------------------------------------------------------------------------------------------------------
async def test_set(request):
    body = await request.json()
    for k in ("identity", "conn", "discord"):
        if k in body:
            STATE[k] = body[k]
    if "releases" in body:   # replace releases.json
        (WORK / "releases.json").write_text(json.dumps(body["releases"], indent=1), encoding="utf-8")
    if body.get("reset_links"):
        linking.links().data["by_discord"].clear()
        linking.links().touch()
        linking.links().flush()
    if "ready" in body:
        BOT_OBJ.ready = bool(body["ready"])
    if body.get("reset_feedback"):
        feedback.S().data["answers"].clear()
        feedback.S().touch()
    if body.get("expire_sessions"):
        for s in api.S().data["sessions"].values():
            s["exp"] = 0
    if "profile_seed" in body:   # launcher 1.5's profile page: chat XP, plus one fixed bug report this month
        import tracker
        seed = body["profile_seed"]
        lv = features.levels()
        lv.data[USER_ID] = {"xp": int(seed.get("xp", 0)), "messages": int(seed.get("messages", 0))}
        lv.data["999000111"] = {"xp": int(seed.get("xp", 0)) * 2, "messages": 5}   # someone ahead of them
        lv.touch()
        bugs = tracker.S().data.setdefault("bugs", {})
        bugs["selftest-1"] = {"game": "blackthorn", "reporter": int(USER_ID), "at": time.time(), "status": "fixed"}
        tracker.S().touch()
    apply_identity()
    return web.json_response({"ok": True, "state": STATE})


async def test_state(request):
    return web.json_response({"state": STATE, "links": linking.links().data["by_discord"],
                              "sessions": len(api.S().data["sessions"]), "events": EVENTS[-40:],
                              "bug_posts": CHANNELS["🔒・tester-bugs"].sent, "contact_posts": CHANNELS["📮・site-contact"].sent, "playtime": extras.playtime().data["users"],
                              "feedback": feedback.S().data["answers"]})


# ---- launcher 1.5's Xbox install: a pretend Xbox Device Portal (Developer Mode), on the port below this one, over
# plain http (a real Xbox is https on 11443 with its own certificate). Basic sign-in, the CSRF cookie and header, the
# multipart upload (main package first), the install state, the package list and starting the app, like the real one.
XBOX = {"user": "selftest", "password": "xbox-pass", "csrf": None, "uploads": [], "installed": None, "state": [], "launched": [], "pending": None}


def _xbox_auth(request):
    want = "Basic " + base64.b64encode(f"{XBOX['user']}:{XBOX['password']}".encode()).decode()
    return request.headers.get("Authorization", "") == want


def _xbox_csrf(request):
    return XBOX["csrf"] is not None and request.headers.get("X-CSRF-Token") == XBOX["csrf"]


async def xbox_info(request):
    if not _xbox_auth(request):
        return web.Response(status=401)
    XBOX["csrf"] = secrets.token_hex(8)
    r = web.json_response({"ComputerName": "SELFTEST-XBOX", "OsVersion": "10.0.26100.0", "ConsoleType": "Xbox Series X"})
    r.set_cookie("CSRF-Token", XBOX["csrf"])
    return r


async def xbox_install(request):
    if not _xbox_auth(request):
        return web.Response(status=401)
    if not _xbox_csrf(request):
        return web.Response(status=403, text="CSRF token missing")
    main = request.query.get("package", "")
    reader = await request.multipart()
    parts = []
    while True:
        part = await reader.next()
        if part is None:
            break
        h, size = hashlib.sha256(), 0
        while True:
            chunk = await part.read_chunk(1 << 16)
            if not chunk:
                break
            size += len(chunk)
            h.update(chunk)
        parts.append({"name": part.name, "filename": part.filename, "size": size, "sha256": h.hexdigest()})
    XBOX["uploads"].append({"package": main, "parts": parts})
    if not parts or parts[0]["filename"] != main:
        return web.json_response({"Code": -2147024809, "CodeText": "E_INVALIDARG", "Reason": "The main package has to come first.", "Success": False}, status=400)
    m = re.match(r"([^_]+)_(\d+\.\d+\.\d+\.\d+)_", main)
    XBOX["pending"] = (m.group(1), m.group(2)) if m else ("Blackthorn", "1.0.0.0")
    XBOX["state"] = [204, 204, 200]
    return web.Response(status=202)


async def xbox_state(request):
    if not _xbox_auth(request):
        return web.Response(status=401)
    if not XBOX["state"]:
        return web.Response(status=404)
    code = XBOX["state"].pop(0)
    if code == 200 and XBOX["pending"]:
        name, ver = XBOX["pending"]
        XBOX["pending"] = None
        major, minor, build, rev = (int(x) for x in ver.split("."))
        XBOX["installed"] = {"Name": name, "PackageFullName": f"{name}_{ver}_x64__selftest01", "PackageFamilyName": f"{name}_selftest01",
                             "PackageRelativeId": f"{name}_selftest01!App", "Version": {"Major": major, "Minor": minor, "Build": build, "Revision": rev}}
    return web.Response(status=code)


async def xbox_packages(request):
    if not _xbox_auth(request):
        return web.Response(status=401)
    pk = [{"Name": "Microsoft.XboxDevices", "PackageFullName": "Microsoft.XboxDevices_1.0.0.0_x64__8wekyb3d8bbwe", "PackageRelativeId": "Microsoft.XboxDevices_8wekyb3d8bbwe!App",
           "Version": {"Major": 1, "Minor": 0, "Build": 0, "Revision": 0}}]
    if XBOX["installed"]:
        pk.append(XBOX["installed"])
    return web.json_response({"InstalledPackages": pk})


async def xbox_launch(request):
    if not _xbox_auth(request):
        return web.Response(status=401)
    if not _xbox_csrf(request):
        return web.Response(status=403, text="CSRF token missing")
    XBOX["launched"].append({"appid": base64.b64decode(request.query.get("appid", "")).decode(),
                             "package": base64.b64decode(request.query.get("package", "")).decode()})
    return web.Response(status=200)


async def xbox_test_state(request):
    return web.json_response({k: XBOX[k] for k in ("uploads", "installed", "launched")})


async def xbox_test_reset(request):
    XBOX.update({"csrf": None, "uploads": [], "installed": None, "state": [], "launched": [], "pending": None})
    return web.json_response({"ok": True})


# ---- the website's sign-in (site_account.py): Discord pretended the same way, the site at this backend's address
import site_account  # noqa: E402
site_account.site_url = lambda: PUBLIC
site_account.authorize_url = lambda state: f"{PUBLIC}/launcher/test/discord-web?state={state}"


async def _fake_web_exchange(code):
    if code != "web-ok":
        raise RuntimeError("bad code")
    return {"id": USER_ID, "username": "test.tester", "global_name": "Test Tester", "avatar": None}

site_account.exchange = _fake_web_exchange


async def fake_discord_web(request):
    """Discord's approve page for the website, approving at once (or cancelling)."""
    state = request.query.get("state", "")
    if STATE["discord"] == "cancel":
        raise web.HTTPFound(f"{PUBLIC}/launcher/web/callback?error=access_denied&state={state}")
    raise web.HTTPFound(f"{PUBLIC}/launcher/web/callback?code=web-ok&state={state}")


async def start_fake_xbox(port):
    xa = web.Application(client_max_size=1 << 31)
    xa.router.add_get("/api/os/info", xbox_info)
    xa.router.add_post("/api/app/packagemanager/package", xbox_install)
    xa.router.add_get("/api/app/packagemanager/state", xbox_state)
    xa.router.add_get("/api/app/packagemanager/packages", xbox_packages)
    xa.router.add_post("/api/taskmanager/app", xbox_launch)
    xa.router.add_get("/xbox/test/state", xbox_test_state)
    xa.router.add_post("/xbox/test/reset", xbox_test_reset)
    runner = web.AppRunner(xa)
    await runner.setup()
    await web.TCPSite(runner, "127.0.0.1", port).start()
    print(f"pretend Xbox Device Portal on http://127.0.0.1:{port}", flush=True)


async def flusher():
    while True:
        await asyncio.sleep(2)
        for s in features.STORES.values():
            s.flush()


async def main():
    app = api.make_app()
    app.router.add_get("/launcher/test/discord", fake_discord)
    app.router.add_get("/launcher/test/discord-web", fake_discord_web)
    app.router.add_get("/launcher/test/roblox/authorize", fake_roblox_authorize)
    app.router.add_post("/launcher/test/set", test_set)
    app.router.add_get("/launcher/test/state", test_state)
    await api.web_server(app, "127.0.0.1", args.port)
    await start_fake_xbox(args.port - 1)
    print(f"test backend ready on {PUBLIC} (data in {WORK / 'data'})", flush=True)
    asyncio.create_task(flusher())
    await asyncio.Event().wait()


if __name__ == "__main__":
    asyncio.run(main())
