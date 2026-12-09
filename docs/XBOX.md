# Installing on an Xbox

Testers with an Xbox in Developer Mode can install Blackthorn's Xbox test build from the launcher. The launcher talks
to the console's **Device Portal** over the home network; nothing about the Xbox goes through the studio's server.

## The Xbox edition (1.7)

A game whose catalog entry has Xbox test builds (`"xbox": {"tag_prefix": "blackthorn-xbox-v", "identity": "Blackthorn"}`
on its PC entry) gets an **Xbox edition**, made by the launcher itself (`GameEntry.XboxEdition`): a third pill on the
game's page, with its own big button (SET UP YOUR XBOX, INSTALL ON XBOX, UPDATE ON XBOX, PLAY ON XBOX), its own Build
tab, a tag in the library and a taskbar task. The catalog doesn't change, so older launchers aren't affected. The bot
knows the edition by its PC entry's key (`ParentKey`).

## Setting up the console

The setup guide (the button, or Settings > Xbox) has four steps: Developer Mode (the Xbox Dev Mode app), Device Portal
(Dev Home > Remote Access Settings, with a user name and password), finding the Xbox, and signing in.

- **Finding it** (`XboxFinder.Look`): an mDNS question for Windows Device Portal (`_wdp._tcp.local`), and a quick knock
  on port 11443 of every address on this PC's own home networks (10/8, 172.16/12, 192.168/16 only). A candidate counts
  when `/api/os/info` answers like Device Portal without a password (401 or 200). No password is tried while searching.
  The address can also be typed.
- **Checking** (`XboxFinder.Check`) goes step by step and says what to do at the step that fails: nothing answers at
  the address, something answers but not Device Portal, a different certificate than before, a wrong user name or
  password, the app list.
- **Several Xboxes**: each one set up is remembered (`Settings.XboxConsoles`: name, address, user, certificate, and the
  password encrypted for the Windows user with DPAPI, if remembered). One is in use; the Build tab can switch.

## The protocol

Device Portal answers on `https://<address>:11443` with the console's own self-signed certificate.

- **The certificate** is accepted the first time and remembered (its thumbprint), per console. A different certificate
  at the same address later is refused, in case something else is answering there.
- **Signing in** is HTTP Basic, with the Device Portal user name and password.
- **CSRF**: the first request (`GET /api/os/info`) gets a `CSRF-Token` cookie. Every request that changes something
  sends it back in an `X-CSRF-Token` header.
- **Installing**: `POST /api/app/packagemanager/package?package=<main package file>` with one multipart upload: the main
  package (`.msix`) first, then its dependencies (`.appx`, e.g. Microsoft.VCLibs). Each part is named after its file.
- **Waiting**: `GET /api/app/packagemanager/state` answers 204 while the Xbox is installing, then 200 when it's done
  (a JSON body with `Success: false` and a `Reason` if it failed).
- **What's installed**: `GET /api/app/packagemanager/packages` lists `InstalledPackages`.
- **Starting / stopping**: `POST` / `DELETE /api/taskmanager/app?appid=<base64 relative id>&package=<base64 full name>`.
- **Running?**: `GET /api/resourcemanager/processes`: the game is running when a process carries its package's full name.
- **Removing**: `DELETE /api/app/packagemanager/package?package=<full name>` (its saves on the Xbox go with it).
- **A screenshot** for bug reports: `GET /ext/screenshot`.
- **The game's log** for bug reports: `GET /api/filesystem/apps/file?knownfolderid=LocalAppData&packagefullname=...&path=\TempState&filename=UnityPlayer.log`
  (with the names taken out, as on PC).

## Builds and updates

The bot answers `GET /launcher/xbox/build` (the newest, or `&version=`) with short-lived download links, and
`GET /launcher/xbox/builds` with every Xbox build, for testers only. Files are kept in `Downloads\xbox\<version>`.

- **Download ahead** (Settings, on by default): a new build downloads as soon as it's out, when the Xbox has the game.
- **Update by itself** (Settings, off by default): a new build goes on when the Xbox is reachable and the game isn't
  running, with a note in the notifications.
- **Older builds**: any build can be put back. Going back means removing the newer one first, which deletes the game's
  saves on the Xbox, so the launcher asks.

The first time a build is on a console, the tester sets its app type to Game in Dev Home, so it gets the console's
full power.

## Playtime and feedback

While the launcher runs, it looks once a minute whether the game is running on the Xbox. A session counts in tester
playtime as `<version>-Xbox`, and after a long one the build's feedback form comes up (the bot keeps PC and Xbox
feedback apart: `1.0.11.0-PC`, `1.0.11.0-Xbox`).

## Testing without an Xbox

The test backend (`tests/test_backend.py`) runs a pretend Device Portal on the port below its own, over plain http,
with the same sign-in, CSRF, upload, state, package list, start, stop, process list, removal, screenshot and log file.
The self-test goes through the whole path on it (never searching the real network).
