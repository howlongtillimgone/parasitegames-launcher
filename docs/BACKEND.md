# The backend: the bot's launcher API

The launcher's backend is part of the studio's Discord bot (Python, aiohttp), served at
`https://launcher.parasitegames.studio/launcher/...`. It holds everything secret, so the launcher holds nothing:
the Discord app's secret, a read-only token for the private builds repository, and the private key that signs launch
passes. The bot's code isn't part of this repository; this page describes what the launcher relies on.

Answers are JSON. Errors look like `{"error": "not_tester", "message": "A sentence to show the player."}` with a fitting
HTTP status. "Signed in" means the request carries `Authorization: Bearer <session token>`.

## Signing in

| | |
| --- | --- |
| `GET /launcher/login` | starts Discord sign-in: the launcher opens this in the browser with a PKCE challenge and its loopback port |
| `GET /launcher/callback` | where Discord sends the browser back; the bot then redirects to the launcher's loopback address with a one-time code |
| `POST /launcher/token` | the launcher trades the one-time code and its PKCE verifier for a session token (30 days) |
| `POST /launcher/logout` | ends the session |
| `GET /launcher/me` | who's signed in: Discord name and picture, roles that matter (tester, staff, nightly), the linked Roblox account |

The bot keeps only a SHA-256 hash of each session token.

## Games and builds

| | |
| --- | --- |
| `GET /launcher/catalog` | the game list (`catalog.json` in the builds repository) |
| `GET /launcher/build?game=` | testers only: the newest build of a PC game, with a download link GitHub signs for a few minutes (`version=` for an older one, `channel=nightly` for pre-releases) |
| `GET /launcher/builds?game=` | every build, for going back to an older one |
| `GET /launcher/files?game=&version=` | testers only: the build's file list for smaller updates ([UPDATES.md](UPDATES.md)) |
| `GET /launcher/files/pack?game=&tag=` | testers only: a fresh signed link to a release's pack |
| `GET /launcher/xbox/build?game=` | testers only: the newest Xbox build's packages ([XBOX.md](XBOX.md)) |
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

## The website's live parts

| | |
| --- | --- |
| `GET /launcher/site/stats` | the games' Roblox numbers |
| `GET /launcher/site/roadmap` | the roadmap |
| `GET /launcher/site/status` | the status page: live checks, 30 days of uptime, recent incidents |
| `POST /launcher/site/contact` | the contact form, into a private staff channel |

Most endpoints are rate-limited per player or per address.
