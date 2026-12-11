# ParasiteGames Launcher

The Windows launcher for [ParasiteGames](https://home.parasitegames.studio), a one-person game studio. It brings the
studio's games together: **Blackthorn**'s Roblox preview opens straight in Roblox, its testers get the PC test build
there, kept up to date, and can install the Xbox test build on an Xbox in Developer Mode; **RNG Quest** (being rebuilt
for spring 2027) is there too, with the news, events and the studio's roadmap in one place.

**Players:** get it at https://home.parasitegames.studio/launcher/ (and read
[what it does, and how to check the download](https://home.parasitegames.studio/launcher/#safe)).

This repository is the launcher's full source, published so anyone can see exactly what it does.

## What's in it

- **Sign in with Discord** through the studio's backend (OAuth 2.0 with PKCE). The launcher never sees a password and
  holds no secrets.
- **Installs and updates PC games** from signed, short-lived links, checking every download's SHA-256.
- **Smaller updates**: files are cut into chunks by content (FastCDC), so an update downloads only what changed.
  See [docs/UPDATES.md](docs/UPDATES.md).
- **Launch passes** for confidential test builds: RSA-signed, for one tester on one PC, for 12 hours.
- **Installing on an Xbox** through the console's Device Portal, as its own edition of the game: finding the Xbox on
  the home network, a step-by-step connection check, several Xboxes, updates downloaded ahead (or put on by
  themselves), older builds put back, and Xbox screenshots, logs and playtime for testers. See [docs/XBOX.md](docs/XBOX.md).
- **Your profile**, **live alerts** (Discord events; RNG Quest's world boss and codes while it's live), the **RNG Quest
  hub**, Discord Rich Presence, a crash catcher, background downloads, a self-updater and a self-test that drives the real
  window.
- **Notifications** in one inbox (with quiet hours), **bug reports with pictures** (each made into a fresh JPEG, with
  nothing hidden in it), Blackthorn **achievements synced to Discord**, **controller mode** (XInput, with a big screen
  mode for a TV) and **taskbar tasks and desktop shortcuts**.
- **1.8:** the studio website's look; Blackthorn's showcase (features, chapters, the soundtrack streamed from the website,
  a story that unlocks with your own save, questions); a **testers' hub** (what's new since your last build, known issues,
  the tester board); **who's playing** a test build right now (a heartbeat while it runs; names only for testers who
  share them); and **build health** for the studio's staff (each build's crashes, bug reports, logged stutters an hour and
  feedback side by side).

Written in C# with WPF on .NET Framework 4.7.2 (built into Windows 10 and 11), with no NuGet packages.

## Docs

- [How it's built](docs/ARCHITECTURE.md)
- [The backend's API](docs/BACKEND.md)
- [Smaller updates](docs/UPDATES.md)
- [Installing on an Xbox](docs/XBOX.md)
- [Security](docs/SECURITY.md)
- [Building and testing](docs/BUILDING.md)
- [winget](docs/WINGET.md) and [the Microsoft Store](docs/STORE.md)

## Building

```powershell
.\build.ps1          # bin\ParasiteGamesLauncher.exe (needs Visual Studio or its Build Tools)
```

More in [docs/BUILDING.md](docs/BUILDING.md). The backend (part of the studio's Discord bot) isn't in this repository;
[docs/BACKEND.md](docs/BACKEND.md) describes its API. A build talks to the studio's server
(`src/launcher.json`); to point one elsewhere, run it with `--api <address>`.

## License

- **The code** is licensed under the [GNU General Public License v3.0](LICENSE).
- **The art, music, sounds, logos and game names** (in `src/Assets` and `src/Audio`, and the games' names and
  pictures) are © ParasiteGames, all rights reserved, and aren't covered by the GPL. See [ASSETS.md](ASSETS.md).
- **Other creators' work** in our games is credited in Settings > About > Credits and on
  https://home.parasitegames.studio/credits/.
- **The fonts** keep their own licenses: Oswald (SIL Open Font License 1.1) and Special Elite (Apache License 2.0),
  in [licenses/](licenses/).

## Security

Found a security problem? Please report it privately, through https://home.parasitegames.studio/contact/ or a ticket
in the ParasiteGames Discord. See [docs/SECURITY.md](docs/SECURITY.md).
