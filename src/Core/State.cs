using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

// State.cs: the heart of the launcher. LauncherState holds everything the launcher knows (games, who's signed in, builds,
// downloads, news) and every action the pages can take. The UI never talks to the bot or the disk itself: it reads this
// object, calls its methods, and redraws when the Changed event fires. The class is split over several files by topic:
// State.cs (loading, access, button, sign-in, install/play), State.Extras.cs (downloads in the background, playtime,
// feedback), Tickets.cs, Alerts.cs, Profile.cs and Xbox.cs. Everything here runs on the UI thread unless noted: the
// awaits come back to it, so fields need no locks.

namespace ParasiteGames.Launcher.Core
{
    /// <summary>What the signed-in state allows. Offline, a tester who was checked recently is TesterOffline (see <see cref="LauncherState.Access"/>).</summary>
    public enum AccessLevel { SignedOut, Unknown, NotMember, NotTester, Tester, TesterOffline }

    /// <summary>What a game's big button does.</summary>
    public enum ActionKind { Play, Install, Update, SignIn, Join, Apply, Offline, Busy, Running, None, XboxSetUp, XboxCheck }

    /// <summary>A game as the pages show it: its entry, Roblox's details, its pictures.</summary>
    public class Game
    {
        /// <summary>The game's entry in the catalog (name, ids, install details, gallery list).</summary>
        public GameEntry Entry;
        /// <summary>Live details from Roblox (players, likes, pictures); null for a PC game or before the first fetch.</summary>
        public RobloxGame Roblox;
        /// <summary>The small icon and the big banner picture (bundled fallbacks until Roblox's arrive).</summary>
        public ImageSource Icon, Hero;
        /// <summary>More pictures for the home page's slow slideshow.</summary>
        public List<ImageSource> Shots = new List<ImageSource>();   // more pictures for the home page's slow slideshow
        /// <summary>Everything on the game's Gallery tab, in order.</summary>
        public List<GalleryItem> Gallery = new List<GalleryItem>();
        /// <summary>True when Roblox has a preview video for the game.</summary>
        public bool HasVideo;
        /// <summary>The catalog key, e.g. "rngquest" or "blackthorn-pc".</summary>
        public string Key => Entry.Key;
        /// <summary>The display name.</summary>
        public string Name => Entry.Name;
    }

    /// <summary>What a game's big button says and does right now.</summary>
    public class GameAction
    {
        /// <summary>What pressing it does.</summary>
        public ActionKind Kind;
        /// <summary>The button text, its icon glyph and an optional colour (a hex string).</summary>
        public string Label, Icon, Colour;
        /// <summary>False greys the button out.</summary>
        public bool Enabled = true;
    }

    /// <summary>
    /// Everything the launcher knows and does, apart from drawing it: the games, who's signed in and whether they're a
    /// tester, builds, downloads, Roblox linking, news and the community feed. Every page draws from this and redraws on Changed.
    /// </summary>
    public partial class LauncherState
    {
        /// <summary>The saved settings (and the encrypted session).</summary>
        public readonly Settings Settings;
        /// <summary>The client for the bot's API; carries the session token.</summary>
        public readonly Api Api;
        /// <summary>True when the self-test drives the launcher: shorter waits, no dialogs.</summary>
        public readonly bool SelfTest;
        /// <summary>Every game in the catalog, in display order.</summary>
        public List<Game> Games = new List<Game>();
        /// <summary>Roblox details by universe id (starts from a disk cache so pages aren't empty while offline).</summary>
        Dictionary<long, RobloxGame> roblox;
        /// <summary>The bot's answer to "who am I" (member? tester? linked Roblox?), or null when signed out.</summary>
        public Dictionary<string, object> Me;
        /// <summary>False when the last call to the bot couldn't reach it.</summary>
        public bool Online = true;
        /// <summary>The newest release per PC game key (testers only, as the bot only tells testers).</summary>
        public readonly Dictionary<string, BuildInfo> Builds = new Dictionary<string, BuildInfo>();
        /// <summary>Why a game's build couldn't be fetched, per game key.</summary>
        public readonly Dictionary<string, string> BuildProblems = new Dictionary<string, string>();
        /// <summary>A newer launcher release, or null when up to date.</summary>
        public BuildInfo LauncherUpdate;
        /// <summary>The running install/update job: cancel it to stop the download. Only one job runs at a time; null when idle.</summary>
        public CancellationTokenSource Job;
        /// <summary>The key of the game the job is for.</summary>
        public string JobGame;
        /// <summary>The job's latest progress report.</summary>
        public Progress JobProgress;
        /// <summary>The game process the launcher started.</summary>
        public Process Running;
        /// <summary>The key of the game that is running.</summary>
        public string RunningGame;
        /// <summary>True while the Discord sign-in / the Roblox link is waiting on the browser.</summary>
        public bool SigningIn, RobloxWaiting;
        /// <summary>News items, newest first.</summary>
        public List<NewsItem> News = new List<NewsItem>();
        /// <summary>The community page's data (members, events, world boss clock), or null before the first load.</summary>
        public CommunityInfo Community;
        /// <summary>The last toast text (the self-test reads it).</summary>
        public string LastToast;
        /// <summary>True while a CheckMe is in flight (so two don't run at once).</summary>
        bool checking;
        /// <summary>Cancels a sign-in that is waiting for the browser.</summary>
        CancellationTokenSource signInCts;
        /// <summary>Repeating timers: the access check, the Roblox stats refresh, and the news/community/launcher-update refresh.</summary>
        DispatcherTimer checkTimer, statsTimer, feedTimer, playingTimer;

        /// <summary>Something changed: the pages redraw.</summary>
        public event Action Changed;                  // redraw
        /// <summary>The download bar needs updating (fired often, so it is separate from Changed).</summary>
        public event Action ProgressChanged;          // the download bar
        /// <summary>A short message to show in the window.</summary>
        public event Action<string> Toasted;          // a short message in the window
        /// <summary>A tray note (title, text) for when the window is hidden.</summary>
        public event Action<string, string> Noted;    // a tray note (title, text) for when the window is hidden

        /// <summary>How web pages are opened (the self-test follows them itself).</summary>
        public Action<string> OpenUrl = SignIn.OpenBrowser;
        /// <summary>The test-build terms (the UI shows them; true = agreed).</summary>
        public Func<GameEntry, bool> AskTerms = g => true;
        /// <summary>A yes/no question (the UI asks it).</summary>
        public Func<string, bool> AskYesNo = q => true;
        /// <summary>Extra arguments for a PC game (the self-test starts it without a window).</summary>
        public string LaunchArgs;

        /// <summary>The current time as unix seconds (UTC), the unit the settings and tickets use.</summary>
        static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        /// <param name="apiBase">The bot's address.</param>
        /// <param name="selfTest">True when the self-test is driving.</param>
        public LauncherState(Settings settings, string apiBase, bool selfTest)
        {
            Settings = settings;
            SelfTest = selfTest;
            Api = new Api(apiBase, settings.Token);
            roblox = RobloxInfo.Cached();
            // Show the last known answer straight away (offline start-up), but only if they're still signed in.
            Me = settings.Token != null ? settings.LastMe : null;
            PcGames.SpeedLimitBytes = settings.SpeedLimitKB * 1024L;
            BuildGames(Catalog.Offline());
        }

        /// <summary>Raises Changed so the pages redraw.</summary>
        void Fire() => Changed?.Invoke();

        /// <summary>Shows a short message in the window (and logs it).</summary>
        public void Toast(string text)
        {
            LastToast = text;
            Log.Write("toast: " + text);
            Toasted?.Invoke(text);
        }

        /// <summary>The game with this catalog key, or null.</summary>
        public Game Find(string key) => Games.FirstOrDefault(g => g.Key == key);

        // ===================================================================================== loading
        /// <summary>Starts the repeating refreshes (call once, on the UI thread, after the window is up). The access check's
        /// gap comes from the bot (check_every, never under 30 seconds).</summary>
        public void StartTimers()
        {
            checkTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Max(30, Me.Long("check_every", 300))) };
            checkTimer.Tick += async (s, e) => await CheckMe();
            checkTimer.Start();
            statsTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(2) };
            statsTimer.Tick += async (s, e) => await RefreshRoblox();
            statsTimer.Start();
            feedTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(5) };
            feedTimer.Tick += async (s, e) => { await RefreshNews(); await RefreshCommunity(); await CheckLauncherUpdate(); };
            feedTimer.Start();
            // 1.8: who's playing now: a heartbeat while a test build runs (and the list for everyone), every 90 seconds
            playingTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(90) };
            playingTimer.Tick += async (s, e) => await PlayingBeat();
            playingTimer.Start();
            StartAlerts();
        }

        /// <summary>The start-up load. Catalog, Roblox, update check and community run side by side; the access check waits
        /// for them, and the news comes last.</summary>
        public async Task RefreshAll()
        {
            await Task.WhenAll(LoadCatalog(), RefreshRoblox(), CheckLauncherUpdate(), RefreshCommunity(), LoadPlaying());
            await CheckMe();
            await RefreshNews();
            _ = SyncAchievements();   // (only sends when the save's achievements changed, or once a day)
        }

        /// <summary>(Re)builds the Game list from catalog entries. Existing Game objects are reused by key so their
        /// pictures aren't thrown away on every catalog refresh.</summary>
        void BuildGames(List<GameEntry> entries)
        {
            // An Xbox edition right after each PC game that has Xbox test builds (1.7)
            entries = entries.SelectMany(e => e.IsPc && e.Xbox != null ? new[] { e, GameEntry.XboxEdition(e) } : new[] { e }).ToList();
            var old = Games.ToDictionary(g => g.Key);
            Games = entries.Select(e =>
            {
                var g = old.TryGetValue(e.Key, out var o) ? o : new Game();
                g.Entry = e;
                if (e.IsRoblox && roblox.TryGetValue(e.Universe, out var rg)) g.Roblox = rg;
                if (g.Icon == null && g.Roblox?.IconUrl != null) g.Icon = Images.CachedOnly(g.Roblox.IconUrl, 160);
                if (g.Hero == null && g.Roblox?.Thumbnails.Count > 0) g.Hero = Images.CachedOnly(g.Roblox.Thumbnails[0]);
                g.Icon = g.Icon ?? Bundled("icon_" + e.BotKey + ".png", "icon_default.png");
                g.Hero = g.Hero ?? Bundled("hero_" + e.BotKey + ".jpg", "hero_default.jpg");
                BuildGallery(g);
                return g;
            }).ToList();
            BuildFamilies();
        }

        /// <summary>A picture compiled into the exe (Assets\name), or the fallback one when there isn't one for this game.</summary>
        static ImageSource Bundled(string name, string fallback)
        {
            try
            {
                if (Application.GetResourceStream(new Uri($"pack://application:,,,/Assets/{name}")) != null) return Images.Bundled(name);
            }
            catch (Exception) { }
            return Images.Bundled(fallback);
        }

        /// <summary>Works out the Gallery tab: Roblox's pictures, a "watch the video" tile first, the repo's own pictures
        /// (served by the bot, with the session, for testers-only games) and the trailers up front.</summary>
        void BuildGallery(Game g)
        {
            var list = new List<GalleryItem>();
            if (g.Entry.IsRoblox)
            {
                foreach (var t in g.Roblox?.Thumbnails ?? new List<string>()) list.Add(new GalleryItem { Thumb = t, Full = t });
                if (g.HasVideo)
                    list.Insert(0, new GalleryItem { Thumb = g.Roblox?.Thumbnails.FirstOrDefault(), Caption = "Watch the preview video on Roblox",
                                                     Link = $"https://www.roblox.com/games/{g.Entry.Place}" });
            }
            for (var i = 0; i < g.Entry.Gallery.Count; i++)
            {
                var m = g.Entry.Gallery[i];
                // A full https address is used as it is; otherwise the picture lives in the private repo and the bot serves it.
                var url = m.Url != null && m.Url.StartsWith("https://") ? m.Url : $"{Api.Base}/launcher/media?game={Uri.EscapeDataString(g.Entry.BotKey)}&i={i}";
                list.Add(new GalleryItem { Thumb = url, Full = url, Caption = m.Caption, NeedsSession = g.Entry.TestersOnly });
            }
            foreach (var t in g.Entry.Trailers) list.Insert(0, new GalleryItem { Caption = t.Title, Link = t.Url, Thumb = t.Caption });
            g.Gallery = list;
        }

        /// <summary>Fetches the game list from the bot. On any failure the built-in/last-known list stays.</summary>
        async Task LoadCatalog()
        {
            var r = await Api.Get("/launcher/catalog");
            if (!r.Ok) return;
            var list = Catalog.Parse(r.Data);
            if (list.Count == 0) return;
            Catalog.Remember(r.Data);
            BuildGames(list);
            Fire();
        }

        /// <summary>Re-reads each Roblox game's numbers, icon and pictures from Roblox's public APIs.</summary>
        public async Task RefreshRoblox()
        {
            var ids = Games.Where(g => g.Entry.IsRoblox && g.Entry.Universe > 0).Select(g => g.Entry.Universe).Distinct().ToList();
            roblox = await RobloxInfo.Fetch(ids);
            foreach (var g in Games.Where(x => x.Entry.IsRoblox))
            {
                if (!roblox.TryGetValue(g.Entry.Universe, out var rg)) continue;
                g.Roblox = rg;
                if (rg.IconUrl != null) { var icon = await Images.Get(rg.IconUrl, 160); if (icon != null) g.Icon = icon; }
                if (rg.Thumbnails.Count > 0) { var hero = await Images.Get(rg.Thumbnails[0]); if (hero != null) g.Hero = hero; }
                var shots = new List<ImageSource>();
                foreach (var t in rg.Thumbnails.Take(4)) { var s = await Images.Get(t); if (s != null) shots.Add(s); }
                g.Shots = shots;
                try { g.HasVideo = await RobloxMedia.HasVideo(g.Entry.Universe); } catch (Exception) { }   // the video is a bonus: ignore failures
                BuildGallery(g);
            }
            Fire();
        }

        /// <summary>Asks the bot who they are now: in the server, a tester, linked to Roblox. False when it couldn't be reached.</summary>
        /// <remarks>Called every few minutes and again right before every download, install and launch, so a removed role bites quickly.
        /// Only one check runs at a time; a second caller waits for it.</remarks>
        public async Task<bool> CheckMe()
        {
            if (Api.Token == null) { Me = null; Online = true; Fire(); return true; }
            if (checking) { while (checking) await Task.Delay(100); return Online; }
            checking = true;
            try
            {
                var wasTester = Access() == AccessLevel.Tester;
                var r = await Api.Get("/launcher/me");
                if (wasTester && r.Ok && !r.Data.Bool("tester"))
                {   // a tester who suddenly isn't one: make sure (a hiccup mustn't lock anyone out or stop their download)
                    Log.Write("access check said not a tester: checking again before locking");
                    await Task.Delay(SelfTest ? 1500 : 8000);
                    r = await Api.Get("/launcher/me");
                }
                if (r.Status == 401)
                {   // the session itself is no longer valid (expired, or revoked on the bot's side)
                    SignedOut("Your sign-in ran out. Sign in with Discord again.");
                    return true;
                }
                Online = !r.Offline;
                if (r.Ok)
                {   // remember the answer so the next start (or an outage) still knows they were a tester
                    Me = r.Data;
                    Settings.LastMe = Me;
                    Settings.LastCheck = Now;
                    Settings.LastTester = Me.Bool("tester");
                    Settings.OfflineHours = Me.Num("offline_hours", 12);
                    Settings.Save();
                    if (checkTimer != null) checkTimer.Interval = TimeSpan.FromSeconds(Math.Max(30, Me.Long("check_every", 300)));
                    if (Me.Bool("tester")) await RefreshBuilds();
                    if (wasTester && !Me.Bool("tester"))
                    {
                        if (Job != null && Games.Any(g => g.Key == JobGame && g.Entry.TestersOnly)) Job.Cancel();
                        Toast($"Your {Me.Str("tester_role", "Blackthorn Tester")} role has ended, so the test build is locked.");
                    }
                }
                Fire();
                return Online;
            }
            finally { checking = false; }
        }

        /// <summary>Asks the bot for the newest build of each PC game and raises a note when a newer one appears. Then
        /// starts the background download, uploads queued playtime and tops up launch tickets (all fire-and-forget).</summary>
        async Task RefreshBuilds()
        {
            foreach (var g in Games.Where(x => x.Entry.IsPc))
            {
                var r = await Api.Get(BuildQuery(g, link: false));
                if (r.Ok)
                {
                    var b = BuildInfo.From(r.Data);
                    var had = Builds.TryGetValue(g.Key, out var old) ? old : null;
                    Builds[g.Key] = b;
                    BuildProblems.Remove(g.Key);
                    var inst = PcGames.Detect(g.Entry.Install);
                    if (had != null && PcGames.CompareVersions(b.Version, had.Version) > 0 && inst != null)
                        Notify($"{g.Name} {b.Version} is out", "Open ParasiteGames to update. Your saves are kept.", "game:" + g.Key);
                }
                else if (!r.Offline) { Builds.Remove(g.Key); BuildProblems[g.Key] = r.Message; }   // offline keeps the last known build
            }
            MaybePredownload();
            _ = FlushPlaytime();
            _ = KeepTicketsFresh();
        }

        /// <summary>Looks for a newer launcher release (sets <see cref="LauncherUpdate"/>).</summary>
        public async Task CheckLauncherUpdate()
        {
            LauncherUpdate = await SelfUpdate.Check(Api);
            if (LauncherUpdate != null)
                AddInbox("launcher", $"Launcher {LauncherUpdate.Version} is out", "Update it from the bar at the top of the window.", "launcher-update", "launcher:" + LauncherUpdate.Version);
            Fire();
        }

        /// <summary>Reloads the news list (up to 60 items).</summary>
        public async Task RefreshNews()
        {
            var r = await Api.Get("/launcher/news?limit=60");
            if (!r.Ok) return;
            News = r.Data.Arr("items").Select(NewsItem.From).Where(x => x != null).ToList();
            NewsToInbox();
            Fire();
        }

        /// <summary>How many news items are newer than the last one seen (the NEWS badge). With nothing seen yet it
        /// shows at most 3, and at most 9 when the last seen item has dropped off the list, so it never shouts a huge number.</summary>
        public int UnreadNews
        {
            get
            {
                if (News.Count == 0) return 0;
                var i = News.FindIndex(n => n.Id == Settings.LastNewsSeen);
                return i < 0 ? Math.Min(News.Count, Settings.LastNewsSeen == null ? 3 : 9) : i;
            }
        }

        /// <summary>Marks everything up to the newest item as read.</summary>
        public void MarkNewsSeen()
        {
            if (News.Count == 0 || Settings.LastNewsSeen == News[0].Id) return;
            Settings.LastNewsSeen = News[0].Id;
            Settings.Save();
            Fire();
        }

        /// <summary>Reloads the community page's data.</summary>
        public async Task RefreshCommunity()
        {
            var r = await Api.Get("/launcher/community");
            if (r.Ok) { Community = CommunityInfo.From(r.Data); Fire(); }
        }

        /// <summary>What the player may do, from the last answer of the bot. A fresh answer (under an hour old, bot reachable) is trusted;
        /// when the bot can't be reached, a tester checked within <see cref="Settings.OfflineHours"/> can still play (TesterOffline);
        /// otherwise the state is Unknown.</summary>
        public AccessLevel Access()
        {
            if (Api.Token == null) return AccessLevel.SignedOut;
            if (Me != null && Online && Now - Settings.LastCheck < 3600)
                return !Me.Bool("member") ? AccessLevel.NotMember : Me.Bool("tester") ? AccessLevel.Tester : AccessLevel.NotTester;
            // Can't reach the bot: a tester can still play an installed build for a while after the last check
            if (Settings.LastTester && Now - Settings.LastCheck < Settings.OfflineHours * 3600) return AccessLevel.TesterOffline;
            if (Me != null && !Me.Bool("tester") && Online) return Me.Bool("member") ? AccessLevel.NotTester : AccessLevel.NotMember;
            return AccessLevel.Unknown;
        }

        /// <summary>True if they can use the game: any free game, or a testers-only one when they're a tester (even offline).</summary>
        public bool HasAccess(Game g)
        {
            if (!g.Entry.TestersOnly) return true;
            var a = Access();
            return a == AccessLevel.Tester || a == AccessLevel.TesterOffline;
        }

        /// <summary>The server's invite link, how-to-apply link and apply channel name (from the bot, with fallbacks).</summary>
        public string Invite => Me.Obj("apply").Str("invite") ?? Community?.Invite ?? "https://discord.gg/7FPT94V4gB";
        public string ApplyUrl => Me.Obj("apply").Str("url") ?? Invite;
        public string ApplyChannel => Me.Obj("apply").Str("channel", "apply");

        // ===================================================================================== a game's button
        /// <summary>Works out the big button for a game from access, installs, builds and the running job. The order matters:
        /// no access first, then busy (cancel), running, not installed, update waiting, else play.</summary>
        public GameAction ActionFor(Game g)
        {
            var e = g.Entry;
            if (e.IsRoblox) return new GameAction { Kind = ActionKind.Play, Label = "PLAY", Icon = "" };
            if (!HasAccess(g))
            {
                switch (Access())
                {
                    case AccessLevel.SignedOut: return new GameAction { Kind = ActionKind.SignIn, Label = "SIGN IN WITH DISCORD", Colour = "#5865F2", Enabled = !SigningIn };
                    case AccessLevel.NotMember: return new GameAction { Kind = ActionKind.Join, Label = "JOIN THE SERVER", Icon = "" };
                    case AccessLevel.NotTester: return new GameAction { Kind = ActionKind.Apply, Label = "HOW TO APPLY", Icon = "" };
                    default: return new GameAction { Kind = ActionKind.Offline, Label = "CAN'T CHECK ACCESS", Enabled = false };
                }
            }
            if (e.IsXbox) return XboxActionFor(g);
            var inst = PcGames.Detect(e.Install);
            Builds.TryGetValue(g.Key, out var b);
            if (JobGame == g.Key) return new GameAction { Kind = ActionKind.Busy, Label = "CANCEL", Icon = "", Enabled = JobProgress?.Stage != "install" };
            if (Running != null && RunningGame == g.Key && !Running.HasExited) return new GameAction { Kind = ActionKind.Running, Label = "PLAYING", Icon = "", Enabled = false };
            if (inst == null) return new GameAction { Kind = ActionKind.Install, Label = "INSTALL", Icon = "", Enabled = b != null && Online && JobGame == null };
            if (b != null && PcGames.CompareVersions(b.Version, inst.Version) > 0)
                return new GameAction { Kind = ActionKind.Update, Label = "UPDATE", Icon = "", Enabled = Online && JobGame == null };
            return new GameAction { Kind = ActionKind.Play, Label = "PLAY", Icon = "", Enabled = JobGame == null };
        }

        /// <summary>Does what the game's big button says right now (see <see cref="ActionFor"/>).</summary>
        public async Task Do(Game g)
        {
            var a = ActionFor(g);
            switch (a.Kind)
            {
                case ActionKind.Play when g.Entry.IsXbox: await StartOnXbox(g); break;
                case ActionKind.Install when g.Entry.IsXbox:
                case ActionKind.Update when g.Entry.IsXbox: await InstallOnXbox(g); break;
                case ActionKind.Busy when g.Entry.IsXbox: StopXbox(); break;
                case ActionKind.XboxSetUp: XboxSetUpWanted?.Invoke(g); break;
                case ActionKind.XboxCheck: await RefreshXbox(g); if (XboxProblem != null) Toast(XboxProblem); break;
                case ActionKind.Play:
                    if (g.Entry.IsRoblox)
                    {
                        RobloxInfo.Play(g.Entry.Place);
                        Toast(RobloxInfo.PlayerInstalled() ? $"Opening {g.Name} in Roblox…" : $"Opening {g.Name} on roblox.com…");
                    }
                    else await PlayPc(g);
                    break;
                case ActionKind.Install:
                case ActionKind.Update: await InstallPc(g); break;
                case ActionKind.SignIn: await DoSignIn(); break;
                case ActionKind.Join: OpenUrl(Invite); break;
                case ActionKind.Apply: OpenUrl(ApplyUrl); break;
                case ActionKind.Busy: Job?.Cancel(); break;
            }
        }

        /// <summary>One line under a game in the library and on cards.</summary>
        public string StatusOf(Game g, out bool alert)
        {
            alert = false;
            var e = g.Entry;
            if (e.IsRoblox)
            {
                var p = g.Roblox?.Playing ?? 0;
                return p > 0 ? $"{p:N0} playing now" : "On Roblox";
            }
            if (e.IsXbox) return XboxStatus(g, out alert);
            if (JobGame == g.Key) { alert = true; return JobProgress?.Stage == "install" ? "Installing…" : "Downloading…"; }
            if (Running != null && RunningGame == g.Key) return "Playing now";
            if (!HasAccess(g)) return "Testers only";
            var inst = PcGames.Detect(e.Install);
            Builds.TryGetValue(g.Key, out var b);
            if (inst != null && b != null && PcGames.CompareVersions(b.Version, inst.Version) > 0)
            {
                alert = true;
                return Downloaded(g) != null ? $"Update {b.Version} ready" : BgGame == g.Key ? $"Downloading {b.Version}…" : $"Update {b.Version}";
            }
            return inst != null ? $"Installed · {inst.Version}" : b != null ? $"Ready to install · {PcGames.Size(b.Size)}" : "Not installed";
        }

        // ===================================================================================== signing in and out
        /// <summary>Signs in with Discord, or cancels the wait when pressed again. Returns true when they're signed in.</summary>
        public async Task<bool> DoSignIn()
        {
            if (SigningIn) { signInCts?.Cancel(); return false; }   // pressed again: stop waiting
            SigningIn = true;
            signInCts = new CancellationTokenSource();
            Fire();
            try
            {
                var r = await SignIn.Discord(Api, OpenUrl, signInCts.Token, SelfTest ? TimeSpan.FromSeconds(30) : (TimeSpan?)null);
                if (r.Token == null)
                {
                    if (r.Error != "cancelled" || !signInCts.IsCancellationRequested) Toast(r.Message ?? "Not signed in.");
                    return false;
                }
                Api.Token = r.Token;
                Settings.Token = r.Token;   // saved encrypted (DPAPI)
                Settings.Save();
                SigningIn = false;
                await CheckMe();
                Toast($"Signed in as {Me.Obj("user").Str("name", "you")}." +
                      (Access() == AccessLevel.Tester ? " Tester access: the Blackthorn test build is unlocked." : ""));
                await RefreshNews();
                return true;
            }
            finally
            {
                SigningIn = false;
                signInCts = null;
                Fire();
            }
        }

        /// <summary>Forgets the session and everything tied to it, and stops a testers-only download. Pass null to stay silent.</summary>
        void SignedOut(string why)
        {
            Api.Token = null;
            Settings.Token = null;
            Settings.LastMe = null;
            Settings.LastTester = false;
            Settings.LastCheck = 0;
            Settings.Save();
            Me = null;
            Builds.Clear();
            if (Job != null && Games.Any(g => g.Key == JobGame && g.Entry.TestersOnly)) Job.Cancel();
            Fire();
            if (why != null) Toast(why);
        }

        /// <summary>Signs out: tells the bot to end the session (so the token is dead server-side too), then forgets it here.</summary>
        public async Task SignOut()
        {
            await Api.Post("/launcher/logout");
            SignedOut("Signed out.");
        }

        // ===================================================================================== Roblox linking
        /// <summary>Links the Roblox account that's connected to their Discord (same as /link in the server).</summary>
        public async Task<bool> LinkViaDiscord()
        {
            var r = await Api.Post("/launcher/roblox/discord");
            Toast(r.Ok ? (r.Data.Str("message", "Linked.") ?? "").Replace("**", "") : r.Message);
            await CheckMe();
            return r.Ok;
        }

        /// <summary>Links Roblox through Roblox's own sign-in: opens the browser and then polls the bot every few seconds
        /// until it reports the link (the bot receives Roblox's reply itself, so no secret is needed here). Gives up when the
        /// bot's time limit runs out or <see cref="StopWaitingForRoblox"/> is called.</summary>
        public async Task<bool> LinkViaRoblox()
        {
            var r = await Api.Post("/launcher/roblox/start");
            if (!r.Ok) { Toast(r.Message); return false; }
            OpenUrl(r.Data.Str("url"));
            RobloxWaiting = true;
            Fire();
            try
            {   // Roblox sends them back to the bot, which links them: watch for it
                var until = DateTime.UtcNow.AddSeconds(r.Data.Long("expires", 600));
                while (RobloxWaiting && DateTime.UtcNow < until)
                {
                    await Task.Delay(SelfTest ? 700 : 3000);
                    var m = await Api.Get("/launcher/me");
                    if (m.Ok && m.Data.Obj("roblox") != null)
                    {
                        Me = m.Data;
                        RobloxWaiting = false;
                        Toast($"Linked to Roblox @{Me.Obj("roblox").Str("name")}. It counts just like /link in the server.");
                        return true;
                    }
                }
                return false;
            }
            finally
            {
                RobloxWaiting = false;
                await CheckMe();
            }
        }

        /// <summary>Ends the wait started by <see cref="LinkViaRoblox"/> (the player pressed Cancel).</summary>
        public void StopWaitingForRoblox()
        {
            RobloxWaiting = false;
            Fire();
        }

        /// <summary>Unlinks the Roblox account (which also removes the roles it earned). Asks first unless told not to.</summary>
        public async Task<bool> Unlink(bool ask = true)
        {
            var linked = Me.Obj("roblox");
            if (linked == null) return false;
            if (ask && !SelfTest && !AskYesNo($"Unlink Roblox @{linked.Str("name")}? Your Verified Player role and game roles in the server go with it."))
                return false;
            var r = await Api.Post("/launcher/roblox/unlink");
            Toast(r.Ok ? $"Unlinked from @{linked.Str("name")}." : r.Message);
            await CheckMe();
            return r.Ok;
        }

        // ===================================================================================== PC games
        /// <summary>Installs, updates or repairs a PC game. Tries a smaller update first (only changed pieces) and falls back to the
        /// full installer. Checks the tester role before, and again after the download, so a removed role stops it. Never throws:
        /// problems become toasts.</summary>
        /// <param name="repair">True for VERIFY FILES (fix damaged files) instead of a normal update.</param>
        /// <param name="version">A specific release to fetch, or null for the newest.</param>
        /// <returns>True if the game is now installed at that build.</returns>
        public async Task<bool> InstallPc(Game g, bool repair = false, string version = null)
        {
            var e = g.Entry;
            if (Job != null) return false;   // one job at a time
            await StopBackgroundDownload();   // (what it has downloaded is kept: the install carries on from there)
            await CheckMe();
            if (e.TestersOnly && Access() != AccessLevel.Tester)
            {
                Toast(Online ? $"{g.Name}'s test build is for testers only." : "Can't reach ParasiteGames: downloading needs it.");
                return false;
            }
            if (!string.IsNullOrWhiteSpace(e.Terms) && !TermsAccepted(e))
            {
                if (!SelfTest && !AskTerms(e)) return false;
                AcceptTerms(e);
            }
            // This time we ask for the signed download link as well.
            var r = await Api.Get(BuildQuery(g, link: true, version: version));
            if (!r.Ok) { Toast(r.Message); return false; }
            var b = BuildInfo.From(r.Data);
            if (version == null) Builds[g.Key] = b;
            Job = new CancellationTokenSource();
            JobGame = g.Key;
            JobProgress = null;
            Fire();
            var progress = new Progress<Progress>(p => { JobProgress = p; ProgressChanged?.Invoke(); });
            var ok = false;
            try
            {
                // an installed game: only the parts that changed, when the release has a file list (else the installer)
                var delta = await TryDelta(g, b, progress, Job.Token);
                if (delta != null)
                {
                    var same = delta.Rebuilt == 0 && delta.Removed == 0;
                    Toast(repair && same ? $"{g.Name}'s files are all fine." : repair ? $"{g.Name}'s files are checked: {delta.Rebuilt + delta.Removed} fixed, {PcGames.Size(delta.Downloaded)} downloaded."
                          : $"{g.Name} {b.Version} is installed: {PcGames.Size(delta.Downloaded)} downloaded instead of {PcGames.Size(b.Size)}.");
                    LastDelta = delta;
                    if (!repair) Notify($"{g.Name} {b.Version} is ready", "Press Play in ParasiteGames.", "game:" + g.Key);
                    Sound.Play("done");
                    ok = true;
                    return ok;   // (the finally block below still clears the job)
                }
                // The link expires after a few minutes: this callback gets a new one, and refuses if the role has gone.
                var file = await PcGames.Download(b, async () =>
                {
                    var rr = await Api.Get(BuildQuery(g, link: true, version: b.Version));
                    if (rr.Error == "not_tester" || rr.Error == "not_member") throw new LauncherException("Your tester access has ended, so the download stopped.");
                    return rr.Ok ? BuildInfo.From(rr.Data) : null;
                }, progress, Job.Token);
                // the role could have gone during a long download: check once more right before installing
                await CheckMe();
                if (e.TestersOnly && Access() != AccessLevel.Tester) throw new LauncherException("Your tester access has ended, so the build wasn't installed.");
                var inst = PcGames.Detect(e.Install);
                if (PcGames.Running(inst, e.Install).Length > 0) throw new LauncherException($"Close {g.Name} first, then press {(inst != null ? "Update" : "Install")} again.");
                JobProgress = new Progress { Stage = "install" };
                Fire();
                await PcGames.Install(file, e.Install, progress, CancellationToken.None, Settings.GamesFolder == null ? null
                                      : System.IO.Path.Combine(Settings.GamesFolder, $"{g.Name} {g.Entry.Subtitle}".Trim()));
                Delta.Forget(g.Key);   // (the installer's files now: the uninstaller knows them all)
                Toast($"{g.Name} {b.Version} is installed.{(repair ? " (Repaired.)" : "")}");
                Notify($"{g.Name} {b.Version} is ready", "Press Play in ParasiteGames.", "game:" + g.Key);
                Sound.Play("done");
                ok = true;
            }
            // Cancel (or a lost role) is not a failure: the .part file stays, so the next try resumes.
            catch (OperationCanceledException) { Toast("Download stopped. Press Install again to carry on where it stopped."); }
            catch (LauncherException x) { Toast(x.Message); }
            catch (Exception x) { Log.Error("install", x); Toast("Something went wrong: " + x.Message); }
            finally
            {
                Job?.Dispose();
                Job = null;
                JobGame = null;
                JobProgress = null;
                Fire();
            }
            return ok;
        }

        /// <summary>What the last smaller update did (the self-test reads it).</summary>
        public DeltaResult LastDelta;

        /// <summary>An update or repair from the release's file list, or null for the installer (no list, or it failed).
        /// A <see cref="LauncherException"/> (game running, access gone) and cancel are passed on; any other failure is logged and
        /// means "use the installer instead", because Delta.Update is built to leave the old files in place when it fails.</summary>
        async Task<DeltaResult> TryDelta(Game g, BuildInfo b, IProgress<Progress> progress, CancellationToken ct)
        {
            var e = g.Entry;
            var inst = PcGames.Detect(e.Install);
            if (!Settings.SmallerUpdates || inst == null) return null;
            if (PcGames.Running(inst, e.Install).Length > 0) throw new LauncherException($"Close {g.Name} first, then try again.");
            try
            {
                return await Delta.Update(this, g, b, inst, e.Install, progress, ct, beforeApply: async () =>
                {   // the role could have gone during the download, or the game been started
                    await CheckMe();
                    if (e.TestersOnly && Access() != AccessLevel.Tester) throw new LauncherException("Your tester access has ended, so the build wasn't installed.");
                    if (PcGames.Running(PcGames.Detect(e.Install), e.Install).Length > 0) throw new LauncherException($"Close {g.Name} first, then try again.");
                    JobProgress = new Progress { Stage = "install" };
                    Fire();
                });
            }
            catch (Exception x) when (!(x is OperationCanceledException) && !(x is LauncherException))
            {
                Log.Error("smaller update (the installer instead)", x);
                return null;
            }
        }

        /// <summary>A short hash of the terms text, so a changed text asks for agreement again.</summary>
        string TermsHash(GameEntry e)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(e.Terms))).Replace("-", "").Substring(0, 16);
        }

        /// <summary>True if they agreed to this exact version of the terms.</summary>
        bool TermsAccepted(GameEntry e) => Settings.Accepted.TryGetValue(e.Key, out var had) && had as string == TermsHash(e);

        /// <summary>Remembers that they agreed to the current terms.</summary>
        void AcceptTerms(GameEntry e)
        {
            Settings.Accepted[e.Key] = TermsHash(e);
            Settings.Save();
            Log.Write($"terms accepted for {e.Key}");
        }

        /// <summary>Starts an installed PC game (after a live access check and, for test builds, getting a launch ticket) and
        /// watches for it to exit. Returns true if the process started.</summary>
        public async Task<bool> PlayPc(Game g)
        {
            await CheckMe();   // the role is checked live before every launch
            var acc = g.Entry.TestersOnly ? Access() : AccessLevel.Tester;
            if (acc != AccessLevel.Tester && acc != AccessLevel.TesterOffline)
            {
                Toast(acc == AccessLevel.Unknown ? "Can't reach ParasiteGames to check your access." : $"{g.Name}'s test build is for testers only.");
                Fire();
                return false;
            }
            var inst = PcGames.Detect(g.Entry.Install);
            if (inst == null) { Fire(); return false; }
            // a test build starts only with a launch ticket from the bot (for this tester, on this PC)
            var ticket = g.Entry.TestersOnly ? await TicketFor(g) : null;
            if (g.Entry.TestersOnly && ticket == null) Toast("Couldn't get a launch pass from ParasiteGames, so the test build may not start. Try again in a minute.");
            try
            {
                Session = new PlaySession(g, inst.Version);   // times the play session (see State.Extras.cs)
                Running = PcGames.Launch(inst, g.Entry.Install, LaunchArgs, ticket);
                RunningGame = g.Key;
                _ = PlayingBeat();   // (1.8: on the "playing now" list straight away)
                Running.EnableRaisingEvents = true;
                var proc = Running;
                // Exited fires on a thread-pool thread: hop to the UI thread before touching any state.
                Running.Exited += (s, x) => Application.Current?.Dispatcher.BeginInvoke(new Action(() => OnGameExited(g, proc)));
                Fire();
                return true;
            }
            catch (Exception x)
            {
                Log.Error("launch", x);
                Toast(x is LauncherException ? x.Message : "The game didn't start: " + x.Message);
                Fire();
                return false;
            }
        }

        /// <summary>Uninstalls a PC game through its own uninstaller (saves live in AppData and are kept). Refuses while it runs.</summary>
        public async Task<bool> UninstallPc(Game g, bool ask = true)
        {
            var inst = PcGames.Detect(g.Entry.Install);
            if (inst == null) return false;
            if (PcGames.Running(inst, g.Entry.Install).Length > 0) { Toast($"Close {g.Name} first."); return false; }
            if (ask && !SelfTest && !AskYesNo($"Uninstall {g.Name} {inst.Version}? Your saves and settings are kept.")) return false;
            try
            {
                await PcGames.Uninstall(inst);
                Delta.CleanUp(g.Key, inst.Dir);   // (files a smaller update added: the uninstaller doesn't know them)
                Toast($"{g.Name} was uninstalled. Your saves are kept.");
                return true;
            }
            catch (Exception x) { Toast(x.Message); return false; }
            finally { Fire(); }
        }

        /// <summary>Downloads and starts the launcher's own update (see SelfUpdate). The installer then closes this launcher.</summary>
        public async Task<bool> UpdateLauncher(IProgress<Progress> progress)
        {
            if (LauncherUpdate == null || Job != null) return false;
            try
            {
                await SelfUpdate.Run(Api, LauncherUpdate, progress, CancellationToken.None);
                return true;
            }
            catch (Exception x)
            {
                Log.Error("launcher update", x);
                Toast(x is LauncherException ? x.Message : "The update didn't download: " + x.Message);
                return false;
            }
        }

        /// <summary>Sets the download speed limit in KB/s (0 = no limit) and saves it.</summary>
        public void SetSpeedLimit(int kb)
        {
            Settings.SpeedLimitKB = kb;
            PcGames.SpeedLimitBytes = kb * 1024L;
            Settings.Save();
        }

        /// <summary>Lets the UI ask for a redraw (the Changed event can only be raised from inside this class).</summary>
        public void Changed_() => Fire();
    }
}
