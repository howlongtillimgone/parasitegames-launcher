# Security

## What's secret, and where it lives

| Secret | Where | Why it never goes in the launcher |
| --- | --- | --- |
| Discord app's client secret | the bot's server (`.env`) | anyone could pose as the app |
| read-only token for the builds repository | the bot's server | anyone could download the confidential test builds |
| the private key that signs launch passes | the bot's server | anyone could make passes for any PC |
| a player's session token | the player's PC, encrypted for their Windows account (DPAPI); the bot keeps only its SHA-256 | |
| an Xbox tester's Device Portal password (only if they choose to remember it) | the player's PC, encrypted the same way; never sent to the studio | |

The launcher's own code holds no secrets at all, which is why it can be published.

## Signing in

Discord sign-in runs through the bot with OAuth 2.0 and PKCE. The launcher opens the browser, Discord sends it back to
the bot, and the bot hands the launcher a one-time code on a loopback address (`127.0.0.1` on a random port), which
the launcher trades for a session token with its PKCE verifier. The launcher never sees the player's Discord password
or Discord's own token (the bot revokes that straight after reading who signed in).

## Test builds

- Builds are downloaded through links GitHub signs for a few minutes, handed out only after the bot checks the tester
  role live.
- Every download's SHA-256 is checked before it's installed; smaller updates check every rebuilt file's SHA-256 too.
- A test build only starts with a launch pass ([BACKEND.md](BACKEND.md#launch-passes)) for that tester and that PC,
  and puts the tester's name on screen. This is a deterrent: the game is a Mono build, so someone determined could
  patch the check out.

## On the player's PC

- The launcher installs per user with no admin rights, and runs no services or drivers.
- `launcher.log` blanks out tokens and signed links before writing.
- Crash reports take the Windows user name, PC name and profile folder out of the log before it's sent, and are only
  sent when the tester presses Send.
- The Xbox's self-signed certificate is pinned the first time it's seen; a different one later is refused.

## Reporting a problem

Found a security problem? Please tell the studio privately, through the contact form at
https://home.parasitegames.studio/contact/ or a ticket in the ParasiteGames Discord, rather than in public. Thank you.
