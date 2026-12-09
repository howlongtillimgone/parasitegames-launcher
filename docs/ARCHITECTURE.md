# How the launcher is built

The ParasiteGames launcher is one Windows program (`ParasiteGamesLauncher.exe`) written in C# with WPF, on
.NET Framework 4.7.2. That framework comes with Windows 10 (1803 and later) and Windows 11, so players install nothing
else. There are no NuGet packages: everything it needs is in the framework or in `src/`.

## The pieces

```
src/
  App.xaml.cs            start-up: one launcher at a time, command-line modes (--selftest, --play, --make-delta, --tray)
  MainWindow.xaml.cs     the shell: top bar, page host, toasts, the account menu, tray, picture viewer, dialogs over the window
  Core/                  everything that isn't drawing: state, the bot's API, installs, updates, sign-in, Xbox
  UI/                    the pages, built in code (no XAML per page), and their shared building blocks (Ui.cs)
  Assets/ Fonts/ Audio/  pictures, fonts and music bundled into the program (Audio ships next to it)
  catalog.default.json   the game list used when the bot can't be reached
  achievements.blackthorn.json   Blackthorn's achievement list, for the profile page
```

### Core

`LauncherState` is the heart of it: one object, split over several files by subject, holding everything the pages
show and every action they can take.

| File | What it covers |
| --- | --- |
| `State.cs` | the game list, sign-in state, builds, installing, playing, uninstalling; the `Changed` event |
| `State.Extras.cs` | background downloads, playtime, the RNG Quest hub, Discord status |
| `Alerts.cs` | live alerts: world boss, Discord events, new codes |
| `Tickets.cs` | launch passes for test builds, and the hand-over from a game's shortcut |
| `Inbox.cs` | the notification inbox (the bell): every alert, build, download and news post, quiet hours |
| `Bugs.cs` | bug reports: the pictures (from a file, the clipboard or the screen, made into fresh JPEGs) and sending |
| `Achievements.cs` | Blackthorn's achievements to Discord: syncing from the save, rarity, turning it off |
| `Shortcuts.cs` | the taskbar's jump list (`--open` tasks) and desktop shortcuts with the game's icon |
| `Profile.cs` | the profile page's data, and Blackthorn's save on this PC |
| `Xbox.cs` | the Xbox's Device Portal client, and installing on an Xbox |
| `Delta.cs` | smaller updates: cutting files into chunks, the file list format, applying an update |
| `PcGames.cs` | finding, downloading, checking, installing and starting PC games (Inno Setup installers) |
| `Api.cs` | talking to the studio's bot (the launcher's backend) |
| `SignIn.cs` | Discord sign-in through the bot (OAuth 2.0 with PKCE and a loopback address) |
| `Settings.cs` | settings, file locations, the encrypted session |
| `Catalog.cs`, `Families.cs` | the game list, and grouping editions of one game (Blackthorn on Roblox and PC) |
| `RobloxInfo.cs` | public Roblox information: players, visits, thumbnails |
| `Feeds.cs` | news and the community page's data |
| `Crashes.cs` | catching a test build's crash and sending a report (with names taken out) |
| `Presence.cs` | Discord Rich Presence over the Discord app's local pipe |
| `SelfUpdate.cs` | the launcher updating itself |
| `SelfTest.cs` | the self-test that drives the real window (see [BUILDING.md](BUILDING.md)) |

### UI

Every page derives from `Page` (`UI/Page.cs`). A page has a `Signature()`: a short string summing up what it shows.
When the state changes, the window asks the current page to `Refresh()`, and the page only redraws if its signature
changed. That keeps redraws cheap and simple: a page's `Build()` always draws everything from the state, and never
patches what's on screen. A few things that change often (download progress, the Xbox card) update just their own part.

`Controller.cs` is controller mode: XInput polling while the launcher is the window in front, a ring that moves
between anything clickable (the nearest thing in the pressed direction), A to press, B to go back, LB/RB for tabs,
and big screen (the whole screen, everything bigger). `InboxPage.cs` is the bell's page; the bug report form is in
`Dialogs.cs`.

`Ui.cs` holds the shared pieces: text styles, buttons, cards, chips, game cards, animations. `Backdrop.cs` draws the
moving background (the slow zoom, smoke, veins, flicker and grain), themed per game.

## Talking to the backend

The launcher holds no secrets. Everything private (the Discord app's secret, the read-only token for the builds
repository, the key that signs launch passes) stays in the studio's Discord bot, which serves the launcher's API
over https. The launcher signs in through it and gets a session token, which it keeps encrypted for the Windows user
(DPAPI). See [BACKEND.md](BACKEND.md) for every endpoint.

## Games

- **Roblox games** (RNG Quest, the Blackthorn preview) open in Roblox (`roblox://` links, or the game's page).
- **PC games** (the Blackthorn test build) ship as Inno Setup installers in a private GitHub repository. The launcher
  finds what's installed from the registry entry Inno Setup writes, downloads through short-lived signed links the bot
  hands out, checks each download's SHA-256, and installs quietly. Updates use [smaller updates](UPDATES.md) when the
  release has a file list.
- **The Xbox test build** installs on a tester's Xbox in Developer Mode, through its Device Portal. See [XBOX.md](XBOX.md).

## Where things are kept

On the player's PC, in `%LOCALAPPDATA%\ParasiteGames\Launcher`:

- `settings.json`: settings, and the session token encrypted for the Windows user (DPAPI)
- `inbox.json`: the last 100 notifications, and which news posts were seen
- `icons\`: the games' icons for desktop shortcuts
- `cache\`: the game list and pictures
- `downloads\`: installers being downloaded, and chunks for smaller updates
- `launcher.log`: what happened, with tokens and signed links blanked out

The launcher itself installs per user, in `%LOCALAPPDATA%\Programs\ParasiteGames Launcher`, with no admin rights.

## Background work

All network calls are `async` and come back to the UI thread. Heavy work (hashing and cutting files into chunks,
building updated files) runs on the thread pool with `Task.Run`. A few timers run while the launcher is open: refreshing
the game list and builds, the live alerts (every 30 seconds), keeping a tester's launch pass fresh, and background
downloads of new builds.
