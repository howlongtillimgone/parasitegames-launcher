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
- **CSRF**: the console's first answer sets a `CSRF-Token` cookie (any answer may renew it). Every request that changes
  something sends the cookie back and the token in an `X-CSRF-Token` header. The token is base64, so the cookie carries
  it URL-encoded (`%3D` for `=`), and the header has to be the **decoded** token: 1.7.0 sent it as the cookie had it,
  so the console turned starting and stopping down with an empty 403 (1.7.1 fixes this). The launcher keeps the
  cookies itself (no CookieContainer, so path and domain rules for an IP-address host don't matter).
- **A 403** on a call that changes something means nothing happened, so the launcher tries again: the token the other
  way (as the cookie has it), then a fresh token both ways. The way that works is remembered for the console (this run).
  Every 403 is logged, never the token. Before the big upload it asks for fresh tokens until one has nothing
  URL-encoded in it (up to 6), so both ways agree, and the upload has one retry.
- **Installing**: `POST /api/app/packagemanager/package?package=<main package file>` with one multipart upload: the main
  package (`.msix`) first, then its dependencies (`.appx`, e.g. Microsoft.VCLibs). Each part is named after its file.
- **Waiting**: `GET /api/app/packagemanager/state` answers 204 while the Xbox is installing, then 200 when it's done
  (a JSON body with `Success: false` and a `Reason` if it failed).
- **What's installed**: `GET /api/app/packagemanager/packages` lists `InstalledPackages`. After an install, the build it
  replaced stays listed for a while (and builds signed under another publisher sit side by side), so the launcher takes
  the build it just put on (or the one it knows is there), else the newest; never just the first listed. (1.7.0 took
  the first, so it once said 1.0.10.0 was on the Xbox right after putting 1.0.11.0 on.)
- **Starting**: `POST /api/taskmanager/app?appid=<base64 PackageRelativeId>&package=<base64 full name>` (each base64,
  then URL-escaped), Microsoft's documented form. If the console turns that down (not for the password), the app id
  alone, as homebrew tools for retail Dev Mode consoles send it. If neither works, the message says to start it from
  Dev Home; the launcher still notices it running. A console with no profile signed in answers 400 with
  `{"ErrorMessage": "Failed to launch the application.", "ErrorCode": -2147219190}` (0x8004090A) and puts a sign-in
  prompt on the TV: the message then says to sign in on the Xbox and press Play again.
- **Stopping**: `DELETE /api/taskmanager/app?package=<base64 full name>`, then with `&forcestop=yes` if that's turned down.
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
Like a real console, its token is URL-encoded in the cookie and has to come back decoded (every 4th token has nothing
to encode), and a replaced build stays listed first for a while. `POST /xbox/test/mode` makes it a console that wants
the token as-is (`token: raw`), the app id alone (`launch: appid_only`), never starts (`launch: never`), has no profile
signed in (`launch: signin`), or only
stops when forced (`stop: forced`). The self-test goes through the whole path on it (never searching the real network).

Sources for the protocol: Microsoft's Device Portal core API reference and WindowsDevicePortalWrapper, and open-source
tools that drive retail Dev Mode consoles (XB Homebrew Vault, Tiramisu's `devportal.py`, Moonfin's `console.cjs`).
