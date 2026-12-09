# Building and testing

## What you need

- Windows 10 or 11.
- Visual Studio 2022 or later, or its Build Tools, with MSBuild and the .NET Framework 4.7.2 targeting pack.
- For the installer: [Inno Setup 7](https://jrsoftware.org).
- For the tests: Python 3 with `aiohttp` and `Pillow` (the test backend).

## Building

```powershell
.\build.ps1                    # builds bin\ParasiteGamesLauncher.exe with the version in src\Properties\AssemblyInfo.cs
.\build.ps1 -Version 1.6.0     # sets the version first
```

The program is one exe plus its `Audio` folder.

## The installer

```powershell
.\installer\make_installer.ps1 -Api https://launcher.parasitegames.studio -Version 1.6.0
```

It builds the launcher, writes `launcher.json` (which server it talks to) and packs `dist\ParasiteGamesLauncher_Setup_<version>.exe`.
The installer is per user, with no admin prompt. With code signing set up (Azure Artifact Signing, a `signing.json`
with the account and profile), it signs the launcher, its uninstaller and the installer, and checks the signatures;
`-Unsigned` skips that.

## Testing

```powershell
python tests\test_backend.py                       # a stand-in backend on http://localhost:8799, and a pretend Xbox on 8798
python tests\smoke_backend.py                      # checks of the backend's API
$env:PG_SELFTEST_RELEASES = "$PWD\tests\work\releases.json"
bin\ParasiteGamesLauncher.exe --selftest <out folder> --api http://localhost:8799 --data <scratch folder>
```

The self-test drives the real window, off screen. It signs in (with a pretend Discord), opens every page and takes a
picture of each, installs, updates and repairs a build (including a smaller update and Verify files), plays it,
checks launch passes, links Roblox, checks the profile page and alerts, installs on the pretend Xbox, and more. It
writes `report.json` with every step. `PG_SELFTEST=noinstall,nolaunch` skips the slow parts (installing and
starting the game).

`tests\test_backend.py` uses the studio bot's own launcher code with pretend Discord and Roblox and a folder of
releases, so it needs the bot's source next to this repository; it isn't published here.

## Publishing (the studio)

`tools\publish.ps1` publishes to the private builds repository with the GitHub CLI: `-What launcher` (the newest
launcher installer), `-What blackthorn-pc` (a Blackthorn installer, plus the file list and pack for
[smaller updates](UPDATES.md)), `-What blackthorn-xbox` (the Xbox package), `-What catalog` (the game list).
Running launchers find a new launcher version within a minute and offer the update.
