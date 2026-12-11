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


DMS = []   # DMs the bot sent (notify.py, reminders.py, ops.py's outage alerts): {"to", "title", "text"}


class Member:
    def __init__(self, uid, name, roles, staff=False):
        self.id, self.display_name, self.roles, self.staff = int(uid), name, [Role(r) for r in roles], staff
        self.display_avatar = type("A", (), {"url": "https://cdn.discordapp.com/embed/avatars/0.png"})()
        self.mention, self.bot = f"<@{self.id}>", False

    def __str__(self):
        return self.display_name

    async def send(self, content=None, embed=None, view=None, **kw):
        DMS.append({"to": str(self.id), "title": embed.title if embed else None, "text": (embed.description if embed else content) or ""})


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


_POST_IDS = __import__("itertools").count(int(time.time() * 1000))


class Chan:
    def __init__(self, cid, name, msgs=()):
        self.id, self.name, self.msgs = cid, name, list(msgs)
        self.mention = f"<#{cid}>"
        self.sent = []

    async def history(self, limit=50):
        for m in self.msgs[:limit]:
            yield m

    async def send(self, content=None, embed=None, files=None, **kw):
        """A post (the crash catcher's report): kept to look at, with a thread like Discord's."""
        mid = next(_POST_IDS)
        embeds = kw.get("embeds") or []
        embed = embed or (embeds[0] if embeds else None)   # (unique across channels and runs: the bug tracker keys reports by message id)
        sizes = []
        for f in files or []:   # (how big each upload is: the bug reporter's pictures are checked to be fresh JPEGs)
            try:
                f.fp.seek(0, 2); sizes.append(f.fp.tell()); f.fp.seek(0)
            except Exception:
                sizes.append(None)
        self.sent.append({"title": embed.title if embed else None, "fields": [f.name for f in embed.fields] if embed else [],
                          "files": [f.filename for f in files or []], "sizes": sizes,
                          "image": embed.image.url if embed and embed.image else None, "content": content,
                          "titles": [e.title for e in embeds] or ([embed.title] if embed else []),
                          "text": (embed.description or "") if embed else "",
                          "buttons": [getattr(c, "custom_id", None) for c in (kw["view"].children if kw.get("view") else [])]})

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
CHANNELS["📮・site-contact"] = Chan(16, "📮・site-contact")
CHANNELS["🐛・bug-reports"] = Chan(17, "🐛・bug-reports")
CHANNELS["📦・releases"] = Chan(20, "📦・releases")             # (release drafts, outage alerts, the weekly report)
CHANNELS["🔒・tester-builds"] = Chan(21, "🔒・tester-builds")   # (a posted draft lands here)
CHANNELS["🧾・update-logs"] = Chan(22, "🧾・update-logs")


# ---- the website's 1.6 parts: a suggestions channel with cards, and a show-off channel with a shared picture --------
class SuggestChan(Chan):
    async def fetch_message(self, mid):
        m = next((x for x in self.msgs if x.id == int(mid)), None)
        if m is None:
            raise LookupError("no such message")
        return m


class Reaction:
    def __init__(self, emoji, users):
        self.emoji, self._users = emoji, users

    async def users(self, limit=100):
        for u in self._users[:limit]:
            yield u


class ShowMsg:
    """A member's post with a picture; shared=True: they reacted 🌐 to it themselves."""
    def __init__(self, mid, hours_ago, author_id, name, text, shared, other_reacted=False):
        self.id, self.content, self.created_at = mid, text, _at(-hours_ago)
        self.author = NS(id=author_id, display_name=name, bot=False)
        self.webhook_id, self.embeds = None, []
        self.attachments = [NS(content_type="image/png", size=20000, url=f"http://127.0.0.1:{args.port}/launcher/test/pic.png")]
        who = [self.author] if shared else []
        if other_reacted:
            who = [NS(id=999, display_name="someone else", bot=False)]
        self.reactions = [Reaction("🌐", who)] if who else []


CHANNELS["💡・suggestions"] = SuggestChan(18, "💡・suggestions", [
    Msg(7001, 30, None, "A pet that follows you into dungeons"), Msg(7002, 40, None, "Controller support in the launcher"),
    Msg(7003, 50, None, "A Halloween event")])
CHANNELS["✨・drops-and-flex"] = Chan(19, "✨・drops-and-flex", [
    ShowMsg(8001, 2, 424242424242424242, "Test Tester", "My first Divine roll!! <:gem:123>", shared=True),
    ShowMsg(8002, 3, 5150, "Someone", "not shared", shared=False),
    ShowMsg(8003, 4, 5151, "Another", "someone else reacted", shared=False, other_reacted=True)])   # (launcher 1.6's bug reports from players who aren't testers)   # (the website's contact form: site_api.py)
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

    owner_id = 1111

    def __init__(self):
        self.by_id = {777000777: Member(777000777, "Other Tester", ["Blackthorn Tester"])}   # (a tester who never uses the launcher)
        self.scheduled_events = EVENTS

    @property
    def members(self):
        return list(self.by_id.values())

    def get_member(self, uid):
        return self.by_id.get(int(uid))

    async def fetch_member(self, uid):
        raise LookupError("not a member")


class Bot:
    def __init__(self):
        self.guilds = [Guild()]
        self.ready = True
        self.user = NS(id=999999)

    def get_user(self, uid):
        return self.guilds[0].get_member(uid) or Member(uid, f"user {uid}", [])

    async def fetch_user(self, uid):
        return self.get_user(uid)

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
           "games": [{"key": "blackthorn", "name": "Blackthorn", "tester_reports": "🔒・tester-bugs", "builds": "🔒・tester-builds",
                      "ping": ["Blackthorn Tester"], "colour": "#ba1c18"},
                     {"key": "rngquest", "name": "RNG Quest", "builds": "🧾・update-logs"}], "feedback": {"game": "blackthorn"},
           "ops": {"channel": "📦・releases", "launcher_channel": "📢・announcements"}, "notify": {"dm_gap_seconds": 0},
           "health": {"cooldown_hours": 6},
           "channels": {"reports": "🐛・bug-reports"}, "features": {"suggestions": "💡・suggestions"},
           "site": {"url": PUBLIC}}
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
    g.by_id.pop(int(USER_ID), None)
    ident = STATE["identity"]
    if ident in ("tester", "member", "staff"):
        roles = ["Blackthorn Tester"] if ident == "tester" else ["Admin"] if ident == "staff" else ["RNG Quest"]
        g.by_id[int(USER_ID)] = Member(USER_ID, "Test Tester", roles, staff=ident == "staff")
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
    if body.get("site_seed"):   # the website's 1.6 parts: two roadmap cards to vote on, one done
        from features import store
        s = store("suggestions.json", {})
        s.data.clear()
        s.data.update({"7001": {"up": [1, 2], "down": [], "status": "planned"}, "7002": {"up": [], "down": [3], "status": "approved"},
                       "7003": {"up": [4], "down": [], "status": "done"}})
        s.touch()
        import site_profiles
        site_profiles.P().data["users"].clear()
        site_profiles.P().touch()
        import launcher_achievements
        launcher_achievements.S().data["users"].clear()
        launcher_achievements.S().touch()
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


async def test_picture(request):
    """A small PNG (with a made-up text chunk, which the showcase's fresh copy must drop) for the showcase's download."""
    import io
    from PIL import Image, PngImagePlugin
    im = Image.new("RGB", (900, 600), (120, 30, 30))
    info = PngImagePlugin.PngInfo()
    info.add_text("Location", "secret place")
    out = io.BytesIO()
    im.save(out, "PNG", pnginfo=info)
    return web.Response(body=out.getvalue(), content_type="image/png")


async def test_state(request):
    return web.json_response({"state": STATE, "links": linking.links().data["by_discord"],
                              "sessions": len(api.S().data["sessions"]), "events": EVENTS[-40:],
                              "bug_posts": CHANNELS["🔒・tester-bugs"].sent, "public_bug_posts": CHANNELS["🐛・bug-reports"].sent, "contact_posts": CHANNELS["📮・site-contact"].sent, "playtime": extras.playtime().data["users"],
                              "feedback": feedback.S().data["answers"], "dms": DMS[-20:]})


# ---- launcher 1.5's Xbox install: a pretend Xbox Device Portal (Developer Mode), on the port below this one, over
# plain http (a real Xbox is https on 11443 with its own certificate). Basic sign-in, the CSRF cookie and header, the
# multipart upload (main package first), the install state, the package list and starting the app, like the real one.
# 1.7.1, after starting it failed on a real console: the token comes URL-encoded in the cookie and has to go back
# decoded, a replaced build stays listed for a while, and modes for consoles that want the token as-is, the app id
# alone, or a forced stop.
XBOX_MODES = {"token": "decoded", "launch": "both", "stop": "plain"}
XBOX = {"user": "selftest", "password": "xbox-pass", "tokens": set(), "csrf_rejects": 0, "uploads": [], "installed": None, "stale": None,
        "state": [], "launched": [], "pending": None, "running": False, "stopped": 0, "forced": 0, "removed": [], "screenshots": 0, "logs": 0,
        "modes": dict(XBOX_MODES)}


def _xbox_auth(request):
    want = "Basic " + base64.b64encode(f"{XBOX['user']}:{XBOX['password']}".encode()).decode()
    return request.headers.get("Authorization", "") == want


def _xbox_cookie(request):
    """The CSRF-Token cookie exactly as the client sent it back (or None)."""
    for part in request.headers.get("Cookie", "").split(";"):
        name, _, value = part.strip().partition("=")
        if name == "CSRF-Token":
            return value
    return None


def _xbox_csrf(request):
    """Like 2026 consoles: the token (base64, so with '=' and often '+' or '/') is URL-encoded in the cookie, and the
    X-CSRF-Token header has to be the decoded token. Mode "raw": a console that wants it exactly as the cookie has it."""
    import urllib.parse
    raw = _xbox_cookie(request)
    token = urllib.parse.unquote(raw) if raw else None
    want = raw if XBOX["modes"]["token"] == "raw" else token
    ok = token in XBOX["tokens"] and request.headers.get("X-CSRF-Token") == want
    if not ok:
        XBOX["csrf_rejects"] += 1
    return ok


@web.middleware
async def xbox_token_cookie(request, handler):
    """Any signed-in answer to a client without a good CSRF cookie hands out a new token (the console's first answer does)."""
    import urllib.parse
    r = await handler(request)
    raw = _xbox_cookie(request)
    if request.path.startswith(("/api/", "/ext/")) and _xbox_auth(request) and (raw is None or urllib.parse.unquote(raw) not in XBOX["tokens"]):
        XBOX["issued"] = XBOX.get("issued", 0) + 1
        if XBOX["issued"] % 4 == 0:   # every 4th: nothing to URL-encode (18 bytes: no "=", and no "+" or "/" drawn)
            token = "+"
            while "+" in token or "/" in token:
                token = base64.b64encode(secrets.token_bytes(18)).decode()
        else:   # (16 bytes: always ends in "==", so the cookie has "%3D%3D")
            token = base64.b64encode(secrets.token_bytes(16)).decode()
        XBOX["tokens"].add(token)
        r.headers.add("Set-Cookie", f"CSRF-Token={urllib.parse.quote(token, safe='')}; Path=/")
    return r


async def xbox_info(request):
    if not _xbox_auth(request):
        return web.Response(status=401)
    return web.json_response({"ComputerName": "SELFTEST-XBOX", "OsVersion": "10.0.26100.0", "ConsoleType": "Xbox Series X"})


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
    raw = _xbox_cookie(request) or ""
    XBOX["uploads"].append({"package": main, "parts": parts, "plain_token": raw == __import__("urllib.parse").parse.unquote(raw)})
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
        if XBOX["installed"] and XBOX["installed"]["Name"] == name:
            XBOX["stale"] = {"package": XBOX["installed"], "lists": 3}   # (the replaced build stays listed for the next 3 lists)
        XBOX["installed"] = {"Name": name, "PackageFullName": f"{name}_{ver}_x64__selftest01", "PackageFamilyName": f"{name}_selftest01",
                             "PackageRelativeId": f"{name}_selftest01!App", "Version": {"Major": major, "Minor": minor, "Build": build, "Revision": rev}}
    return web.Response(status=code)


async def xbox_packages(request):
    if not _xbox_auth(request):
        return web.Response(status=401)
    pk = [{"Name": "Microsoft.XboxDevices", "PackageFullName": "Microsoft.XboxDevices_1.0.0.0_x64__8wekyb3d8bbwe", "PackageRelativeId": "Microsoft.XboxDevices_8wekyb3d8bbwe!App",
           "Version": {"Major": 1, "Minor": 0, "Build": 0, "Revision": 0}}]
    if XBOX["stale"]:
        pk.append(XBOX["stale"]["package"])   # (listed before the new one, so "the first Blackthorn" is the wrong one)
        XBOX["stale"]["lists"] -= 1
        if XBOX["stale"]["lists"] <= 0:
            XBOX["stale"] = None
    if XBOX["installed"]:
        pk.append(XBOX["installed"])
    return web.json_response({"InstalledPackages": pk})


async def xbox_launch(request):
    if not _xbox_auth(request):
        return web.Response(status=401)
    if not _xbox_csrf(request):
        return web.Response(status=403, text="CSRF token missing")
    appid = base64.b64decode(request.query.get("appid", "")).decode()
    pkg = base64.b64decode(request.query.get("package", "")).decode()
    mode = XBOX["modes"]["launch"]
    if mode == "never" or (mode == "appid_only" and pkg):
        return web.Response(status=403)
    if mode == "signin":   # (what a real console answered with no profile signed in: 0x8004090A)
        return web.json_response({"ErrorMessage": "Failed to launch the application.", "ErrorCode": -2147219190}, status=400)
    inst = XBOX["installed"]
    if not inst or appid != inst["PackageRelativeId"] or (pkg and pkg != inst["PackageFullName"]):
        return web.json_response({"Reason": "The package isn't installed (or is being replaced).", "Success": False}, status=404)
    XBOX["launched"].append({"appid": appid, "package": pkg})
    XBOX["running"] = True
    return web.Response(status=200)


# ---- 1.7: what's running, stopping, removing, a screenshot, and the game's log from its app folder ----
async def xbox_processes(request):
    if not _xbox_auth(request):
        return web.Response(status=401)
    procs = [{"ImageName": "XboxDevHome.exe", "PackageFullName": "Microsoft.XboxDevices_1.0.0.0_x64__8wekyb3d8bbwe", "ProcessId": 100}]
    if XBOX["running"] and XBOX["installed"]:
        procs.append({"ImageName": "Blackthorn.exe", "PackageFullName": XBOX["installed"]["PackageFullName"], "ProcessId": 4242, "AppName": "Blackthorn"})
    return web.json_response({"Processes": procs})


async def xbox_stop(request):
    if not _xbox_auth(request):
        return web.Response(status=401)
    if not _xbox_csrf(request):
        return web.Response(status=403, text="CSRF token missing")
    pkg = base64.b64decode(request.query.get("package", "")).decode()
    forced = request.query.get("forcestop", "").lower() in ("yes", "true")
    if XBOX["modes"]["stop"] == "forced" and not forced:
        return web.Response(status=403)
    if not XBOX["installed"] or pkg != XBOX["installed"]["PackageFullName"]:
        return web.json_response({"Reason": "No such app", "Success": False}, status=404)
    XBOX["running"] = False
    XBOX["stopped"] += 1
    XBOX["forced"] += 1 if forced else 0
    return web.Response(status=200)


async def xbox_uninstall(request):
    if not _xbox_auth(request):
        return web.Response(status=401)
    if not _xbox_csrf(request):
        return web.Response(status=403, text="CSRF token missing")
    pkg = request.query.get("package", "")
    if not XBOX["installed"] or pkg != XBOX["installed"]["PackageFullName"]:
        return web.json_response({"Reason": "No such package", "Success": False}, status=404)
    XBOX["removed"].append(pkg)
    XBOX["installed"] = XBOX["stale"] = None
    XBOX["running"] = False
    return web.Response(status=200)


async def xbox_screenshot(request):
    if not _xbox_auth(request):
        return web.Response(status=401)
    from PIL import Image
    out = _io.BytesIO()
    Image.new("RGB", (1920, 1080), (20, 60, 30)).save(out, "PNG")
    XBOX["screenshots"] += 1
    return web.Response(body=out.getvalue(), content_type="image/png")


async def xbox_file(request):
    if not _xbox_auth(request):
        return web.Response(status=401)
    q = request.query
    if (q.get("knownfolderid") == "LocalAppData" and XBOX["installed"] and q.get("packagefullname") == XBOX["installed"]["PackageFullName"]
            and q.get("path") == "\\TempState" and q.get("filename") == "UnityPlayer.log"):
        XBOX["logs"] += 1
        # (a path with this PC's user name in it: the launcher must take it out before the log goes anywhere)
        return web.Response(text="Unity Player log (pretend Xbox)\nLoading C:\\Users\\" + os.environ.get("USERNAME", "someone") + "\\x\nWard C door opened\n")
    return web.Response(status=404)


async def xbox_test_state(request):
    out = {k: XBOX[k] for k in ("uploads", "installed", "launched", "running", "stopped", "forced", "removed", "screenshots", "logs", "csrf_rejects", "modes")}
    out["stale"] = XBOX["stale"]["package"]["PackageFullName"] if XBOX["stale"] else None
    return web.json_response(out)


async def xbox_test_reset(request):
    XBOX.update({"tokens": set(), "csrf_rejects": 0, "uploads": [], "installed": None, "stale": None, "state": [], "launched": [], "pending": None,
                 "running": False, "stopped": 0, "forced": 0, "removed": [], "screenshots": 0, "logs": 0, "modes": dict(XBOX_MODES)})
    return web.json_response({"ok": True})


async def xbox_test_mode(request):
    """How this pretend console behaves: token decoded|raw, launch both|appid_only|never|signin, stop plain|forced (JSON; missing = default)."""
    d = await request.json()
    XBOX["modes"] = {k: d.get(k, v) for k, v in XBOX_MODES.items()}
    XBOX["csrf_rejects"] = 0
    return web.json_response({"ok": True, "modes": XBOX["modes"]})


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
    xa = web.Application(client_max_size=1 << 31, middlewares=[xbox_token_cookie])
    xa.router.add_get("/api/os/info", xbox_info)
    xa.router.add_post("/api/app/packagemanager/package", xbox_install)
    xa.router.add_get("/api/app/packagemanager/state", xbox_state)
    xa.router.add_get("/api/app/packagemanager/packages", xbox_packages)
    xa.router.add_post("/api/taskmanager/app", xbox_launch)
    xa.router.add_delete("/api/taskmanager/app", xbox_stop)
    xa.router.add_delete("/api/app/packagemanager/package", xbox_uninstall)
    xa.router.add_get("/api/resourcemanager/processes", xbox_processes)
    xa.router.add_get("/ext/screenshot", xbox_screenshot)
    xa.router.add_get("/api/filesystem/apps/file", xbox_file)
    xa.router.add_get("/xbox/test/state", xbox_test_state)
    xa.router.add_post("/xbox/test/reset", xbox_test_reset)
    xa.router.add_post("/xbox/test/mode", xbox_test_mode)
    runner = web.AppRunner(xa)
    await runner.setup()
    await web.TCPSite(runner, "127.0.0.1", port).start()
    print(f"pretend Xbox Device Portal on http://127.0.0.1:{port}", flush=True)


# ---- the 2026-12-09 overhaul: sessions, new-release DMs, release drafts, stats, outage alerts, reminders -----------------
import launcher_sessions  # noqa: E402
import launcher_stats  # noqa: E402
import notify  # noqa: E402
import ops  # noqa: E402
import release_drafts  # noqa: E402
import reminders  # noqa: E402
import site_status  # noqa: E402
for _m in (launcher_sessions, launcher_stats, notify, ops, release_drafts, reminders):
    _m.ctx, _m.bot_ref = Ctx(), BOT_OBJ
ops.incident_changes()   # (the alerts' first look, as at the bot's start: what's there already isn't news)
ANNOUNCED = []


async def _fake_announce(guild, game_key, version, notes, link=None, ping=True, by=None):
    """bot.do_announce: the post in the game's builds channel, then what bot.on_message does with it (the DMs)."""
    g = next(x for x in Ctx.CFG["games"] if x["key"] == game_key)
    ch = CHANNELS[g["builds"]]
    e = NS(title=f"{g['name']} {version}", description=notes, colour=None)
    posted = await ch.send("@Blackthorn Tester" if ping else None, embed=NS(title=e.title, fields=[], image=None, description=notes))
    ANNOUNCED.append({"game": game_key, "version": version, "ping": ping, "by": by, "link": link})
    await notify.on_post(NS(id=posted.id, guild=BOT_OBJ.guilds[0], embeds=[e], webhook_id=None, author=BOT_OBJ.user,
                            channel=ch, jump_url=posted.jump_url))
    return posted.jump_url

release_drafts.announce = lambda: _fake_announce


async def test_ops(request):
    """One step of the overhaul's own checks (tests/smoke_ops.py)."""
    body = await request.json()
    a = body.get("action")
    g = BOT_OBJ.guilds[0]
    if a == "leave":
        return web.json_response({"ended": launcher_sessions.on_leave(g.get_member(USER_ID) or Member(USER_ID, "Test Tester", []))})
    if a == "drafts_reset":
        release_drafts.D().data.update({"seen": [], "seeded": False, "drafts": {}})
        CHANNELS["📦・releases"].sent.clear()
        return web.json_response({"ok": True})
    if a == "drafts_scan":
        made = await release_drafts.scan()
        return web.json_response({"made": made, "cards": CHANNELS["📦・releases"].sent})
    if a == "drafts_publish":
        d = release_drafts.D().data["drafts"][str(body["id"])]
        url = await release_drafts.publish(d, bool(body.get("ping")), "Test Staff")
        if d["kind"] == "launcher":   # (bot.on_message sees the bot's own post: the DMs)
            ch = CHANNELS["📢・announcements"]
            await notify.on_post(NS(id=int(url.rsplit("/", 1)[-1]), guild=g, webhook_id=None, author=BOT_OBJ.user, channel=ch, jump_url=url,
                                    embeds=[NS(title=ch.sent[-1]["title"], description=ch.sent[-1]["text"], colour=None)]))
        await asyncio.sleep(0.3)   # (the DMs go out in the background)
        return web.json_response({"url": url, "draft": d, "announced": ANNOUNCED[-3:], "dms": DMS[-10:],
                                  "announcements": CHANNELS["📢・announcements"].sent[-3:]})
    if a == "notify_post":   # a post the bot made in a channel: what on_post makes of it
        ch = CHANNELS[body["channel"]]
        mid = int(body.get("id") or next(_POST_IDS))   # (the same id twice: sent once)
        await notify.on_post(NS(id=mid, guild=g, embeds=[NS(title=body["title"], description="notes", colour=None)], webhook_id=None,
                                author=BOT_OBJ.user, channel=ch, jump_url=f"https://discord.com/channels/{GUILD_ID}/{ch.id}/{mid}"))
        await asyncio.sleep(0.3)
        return web.json_response({"dms": DMS[-10:]})
    if a == "incident":   # the status page opening or closing an outage, then one look by the alerts
        inc = site_status.S().data["incidents"]
        if body.get("open"):
            inc.append({"component": body["component"], "start": int(time.time()) - 120, "end": None, "detail": "HTTP 502"})
        else:
            for i in inc:
                if i["component"] == body["component"] and not i.get("end"):
                    i["end"] = int(time.time())
        lines = await ops.check_incidents()
        return web.json_response({"lines": [t for _, _, t in lines], "posts": CHANNELS["📦・releases"].sent[-3:], "dms": DMS[-5:]})
    if a == "weekly":
        e = launcher_stats.weekly_embed()
        return web.json_response({"title": e.title, "fields": {f.name: f.value for f in e.fields}})
    if a == "testerstats":
        e, data = await launcher_stats.tester_report(g)
        return web.json_response({"data": data, "description": e.description, "fields": {f.name: f.value for f in e.fields}})
    if a == "remind":
        now = int(time.time())
        r, err = reminders.add(USER_ID, reminders.parse_when(body.get("when", "in 2h")), "feed the cat")
        if err:
            return web.json_response({"error": err})
        sent = await reminders.tick(now=r["at"] + 1)
        bad = [reminders.add(USER_ID, reminders.parse_when(w), "x")[1] for w in ("whenever", "30s", "in 90d")]
        return web.json_response({"at": r["at"], "in": r["at"] - now, "sent": sent, "dm": DMS[-1:], "refused": bad,
                                  "boss": reminders.next_boss(now, True, 5)})
    if a == "limits":   # config.json > launcher > limits, for one check (None takes it away)
        if body.get("limits") is None:
            Ctx.CFG["launcher"].pop("limits", None)
        else:
            Ctx.CFG["launcher"]["limits"] = body["limits"]
        return web.json_response({"ok": True})
    if a == "api_embed":
        e = ops.api_embed()
        return web.json_response({"description": e.description, "fields": [f.name for f in e.fields]})
    return web.json_response({"error": "no such action"}, status=400)


async def test_crash(request):
    raise RuntimeError("a pretend crash, for the error answer")


async def test_site_roadmap(request):
    """The website's roadmap route (site_api.py lives in the bot, not in launcher_api): the bot's real studio roadmap file."""
    import roadmap as rm
    return web.json_response({"studio": rm.public_studio(), "sections": []})


# (The showcase and the public profiles are the bot's own routes, already in launcher_api's app, with the test data.)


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
    app.router.add_get("/launcher/test/pic.png", test_picture)
    app.router.add_post("/launcher/test/ops", test_ops)
    app.router.add_get("/launcher/test/crash", test_crash)
    app.router.add_get("/launcher/site/roadmap", test_site_roadmap)

    await api.web_server(app, "127.0.0.1", args.port)
    await start_fake_xbox(args.port - 1)
    print(f"test backend ready on {PUBLIC} (data in {WORK / 'data'})", flush=True)
    asyncio.create_task(flusher())
    await asyncio.Event().wait()


if __name__ == "__main__":
    asyncio.run(main())
