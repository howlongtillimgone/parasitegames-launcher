# The backend: the bot's launcher API

The launcher's backend is part of the studio's Discord bot (Python, aiohttp), served at
`https://launcher.parasitegames.studio/launcher/...`. It holds everything secret, so the launcher holds nothing:
the Discord app's secret, a read-only token for the private builds repository, and the private key that signs launch
passes. The bot's code isn't part of this repository; this page describes what the launcher relies on.

Answers are JSON. Errors look like `{"error": "not_tester", "message": "A sentence to show the player."}` with a fitting
HTTP status. "Signed in" means the request carries `Authorization: Bearer <session token>`.

## Errors, limits and headers

Every error is that JSON shape, including the ones the web server makes itself:

| Status | `error` | When |
| --- | --- | --- |
| 400 | `bad_request` (or the route's own code) | a body that isn't a JSON object, a query number that isn't a number |
| 401 | `signed_out` | no session, or it ended |
| 404 | `not_found` | nothing at that address |
| 405 | `method_not_allowed` | the wrong method (the `Allow` header lists the right ones) |
| 413 | `too_large` | a body over the route's size limit |
| 429 | `slow_down` | over a rate limit: wait `Retry-After` seconds |
| 500 | `server_error` | a crash; the message carries an error id (8 hex digits) that's in the bot's log and in `/api` |
| 503 | `starting` | the bot has just started and can't check roles yet: keep what you knew and ask again shortly |

The pages a browser opens (`/launcher/login`, the callbacks, `/launcher/download`) answer errors with a small HTML page instead.

Every answer carries `X-Request-Id` (quote it in a bug report), and `X-RateLimit-Limit` / `X-RateLimit-Remaining` for the
tightest limit that request counted against. Each route keeps its own limits (per player or per address); on top, every
address may make 1,200 requests in 10 minutes (300 of them POSTs). `Server` says `ParasiteGames`, nothing more.

## Signing in

| | |
| --- | --- |
| `GET /launcher/login` | starts Discord sign-in: the launcher opens this in the browser with a PKCE challenge and its loopback port |
| `GET /launcher/callback` | where Discord sends the browser back; the bot then redirects to the launcher's loopback address with a one-time code |
| `POST /launcher/token` | the launcher trades the one-time code and its PKCE verifier for a session token (30 days) |
| `POST /launcher/logout` | ends the session |
| `GET /launcher/me` | who's signed in: Discord name and picture, roles that matter (tester, staff, nightly), the linked Roblox account |
| `GET /launcher/sessions` | signed in: every session of yours, `[{"id", "kind", "device", "client", "made", "seen", "expires", "current"}]`; `kind` is `launcher`, `website` or `other`, `client` the launcher version last seen on it |
| `POST /launcher/sessions/revoke` | `{"id": "<id>"}` ends one, `{"others": true}` all but this one, `{"all": true}` every one; answers `{"ended", "signed_out"}` |
| `GET /launcher/web/sessions`, `POST /launcher/web/sessions/revoke` | the same for the website, with its sign-in cookie (ending its own session clears the cookie) |

The bot keeps only a SHA-256 hash of each session token; a session's `id` is the first 12 characters of that hash, so it
can't be used to sign in. Leaving the Discord server ends every session of that member at once, and staff can end them
with `/signout`.

## Games and builds

| | |
| --- | --- |
| `GET /launcher/catalog` | the game list (`catalog.json` in the builds repository) |
| `GET /launcher/credits` | the credits for other creators' work in the games (Settings > About > Credits; the same list as the website's /credits/ page) |
| `GET /launcher/build?game=` | testers only: the newest build of a PC game, with a download link GitHub signs for a few minutes (`version=` for an older one, `channel=nightly` for pre-releases) |
| `GET /launcher/builds?game=` | every build, for going back to an older one |
| `GET /launcher/files?game=&version=` | testers only: the build's file list for smaller updates ([UPDATES.md](UPDATES.md)) |
| `GET /launcher/files/pack?game=&tag=` | testers only: a fresh signed link to a release's pack |
| `GET /launcher/xbox/build?game=` | testers only: the newest Xbox build's packages ([XBOX.md](XBOX.md)) |
| `GET /launcher/xbox/builds?game=` | testers only: every Xbox build, newest first, for putting an older one back (1.7) |
| `POST /launcher/ticket` | testers only: a launch pass for a test build on this PC |
| `GET /launcher/update` | the newest launcher version (public), for the launcher updating itself |
| `GET /launcher/download` | a redirect to the newest launcher installer (the website's download button) |
| `GET /launcher/media?game=&i=` | a gallery picture from the builds repository |

## Launch passes

`POST /launcher/ticket` with `{"game", "pc"}`, where `pc` is the first 32 hex digits of
`SHA-256("ParasiteGames|" + Windows MachineGuid in lower case)`. The bot checks the tester role live, then signs:

```
base64url(payload) + "." + base64url(signature)
payload = {"v": 1, "game", "uid", "name", "pc", "iat", "exp"}      (exp: 12 hours later)
signature = RSA-2048, PKCS#1 v1.5, SHA-256
```

The launcher hands it to the game in the `PG_LAUNCH_TICKET` environment variable; the game checks it with the public
key built into it. It's a deterrent against shared builds, not DRM.

## Players and community

| | |
| --- | --- |
| `GET /launcher/profile` | signed in: Discord roles and chat level, tester stats, the linked Roblox account, playtime |
| `GET`/`POST /launcher/playtime` | a tester's playtime per build |
| `GET`/`POST /launcher/feedback` | a build's five-question feedback form |
| `POST /launcher/crash` | a test build's crash report (log and error, names taken out on the PC) |
| `POST /launcher/roblox/discord` | link the Roblox account connected to Discord |
| `POST /launcher/roblox/start`, `GET /launcher/roblox/callback` | link with Roblox's own sign-in (OAuth 2.0 with PKCE) |
| `POST /launcher/roblox/unlink` | unlink |
| `GET /launcher/news` | news from the studio's Discord channels |
| `GET /launcher/community` | members online, Discord events, world boss times, live drops, the community goal |
| `GET /launcher/rngquest/card` | signed in and linked: the player's RNG Quest card (a picture) |
| `GET /launcher/rngquest/codes` | RNG Quest's live codes |
| `GET /launcher/rngquest/boards` | RNG Quest's weekly and season leaderboards |
| `POST /launcher/bug` | a bug report with up to 4 pictures (and a PC game's log), filed like Discord's /report and tracked; up to 24 MB |
| `GET /launcher/bugs/mine` | signed in: your bug reports and where each one stands |
| `POST /launcher/achievements` | signed in: Blackthorn's earned achievements from the save on the PC (or `hide` to take them off) |
| `GET /launcher/achievements/stats` | how many synced players have each achievement |
| `GET /launcher/notify` | signed in: the new-release DMs, `{"kinds": [{"key", "name", "emoji", "on", "allowed"}]}`: `blackthorn` (test builds, testers only), `launcher`, `rngquest` |
| `POST /launcher/notify` | `{"blackthorn": true, "launcher": false}` switches them (a kind you aren't allowed is left off); answers like the GET. Needs membership of the Discord server, since the bot sends the DMs |

## The website's live parts

| | |
| --- | --- |
| `GET /launcher/site/stats` | the games' Roblox numbers |
| `GET /launcher/site/roadmap` | the roadmap |
| `GET /launcher/site/status` | the status page: live checks, 30 days of uptime, recent incidents |
| `POST /launcher/site/contact` | the contact form, into a private staff channel |
| `GET /launcher/site/boards` | RNG Quest's leaderboards with Roblox names only |
| `GET /launcher/site/hall` | the hall of fame, from RNG Quest's live drops: the rarest finds, records, HUGE hatches, world bosses |
| `GET /launcher/web/roadmap`, `POST /launcher/web/vote` | the roadmap with votes; a vote on the site is the member's own vote in Discord |
| `GET /launcher/web/whoami` | the site's account button: signed in or not, your name and picture (from the session alone) |
| `GET`/`POST /launcher/web/public` | your public profile's settings (off unless switched on) |
| `GET /launcher/site/profile/{name}`, `GET /launcher/site/profiles` | public profiles, and the list of them (with the tester board) |
| `GET /launcher/site/showcase`, `GET /launcher/site/showcase/img/{id}.jpg` | the community showcase: pictures their posters shared with a 🌐 reaction |

## Staff

| | |
| --- | --- |
| `GET /launcher/admin/metrics` | a signed-in staff member: requests, answers by kind, timings (p50/p95/max) and rate-limited requests per route since the bot started and over the last hour, the last 25 crashes with their error ids, the status checks, open outages, and session counts |

Most endpoints are rate-limited per player or per address (see [Errors, limits and headers](#errors-limits-and-headers)).
