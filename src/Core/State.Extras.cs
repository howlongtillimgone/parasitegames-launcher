using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

// State.Extras.cs: the second half of LauncherState (see State.cs): play sessions and what happens when a game exits,
// crash and feedback reports, playtime, background pre-downloads, the RNG Quest hub calls and the Discord status.

namespace ParasiteGames.Launcher.Core
{
    /// <summary>Launcher 1.2: play sessions (playtime, the crash catcher, the feedback prompt), background downloads, every
    /// build and the nightly channel, the RNG Quest hub, and the Discord status.</summary>
    public partial class LauncherState
    {
        /// <summary>The play session in progress (start time, build), or null when no game is running.</summary>
        public PlaySession Session;
        /// <summary>A game ended abnormally and a crash report is ready; the UI asks the player whether to send it.</summary>
        public event Action<Game, CrashReport> CrashCaught;      // the UI asks whether to send it
        /// <summary>A long enough session ended cleanly and no answer was sent yet; the UI shows the feedback form.</summary>
        public event Action<Game, string> FeedbackWanted;        // the UI shows the form (game, build version)
        /// <summary>How many minutes of play before the feedback form is offered.</summary>
        public int FeedbackAfterMinutes = 10;
        /// <summary>The Discord Rich Presence client, set by the window (null in the self-test).</summary>
        public Presence Discord;                                 // set by the window (not in the self-test)
        /// <summary>The line of status text shown while browsing the launcher.</summary>
        string presencePage = "Browsing the library";

        // ===================================================================================== builds: channel, version
        /// <summary>True if the bot says this member may use the nightly (pre-release) channel.</summary>
        public bool NightlyAllowed => Me.Bool("nightly_allowed");

        /// <summary>The bot URL for a game's build. link=0 asks for the details only (no signed link, cheaper and nothing to leak);
        /// the nightly channel is only requested when the setting is on and the member is allowed it.</summary>
        string BuildQuery(Game g, bool link, string version = null) =>
            $"/launcher/build?game={Uri.EscapeDataString(g.Key)}" + (link ? "" : "&link=0") + (Settings.Nightly && NightlyAllowed ? "&channel=nightly" : "")
            + (version != null ? "&version=" + Uri.EscapeDataString(version) : "");

        /// <summary>Every build of a game the tester can install (newest first), for going back or trying a nightly.</summary>
        public async Task<List<BuildInfo>> ListBuilds(Game g)
        {
            var r = await Api.Get($"/launcher/builds?game={Uri.EscapeDataString(g.Key)}");
            if (!r.Ok) return null;
            return r.Data.Arr("builds").Select(d =>
            {
                var b = BuildInfo.From(d);
                b.Nightly = d.Bool("nightly");
                return b;
            }).ToList();
        }

        // ===================================================================================== a play session ends
        /// <summary>Runs on the UI thread when the game process ends: queues the playtime, checks for a crash, and may offer feedback.</summary>
        void OnGameExited(Game g, Process p)
        {
            var s = Session;
            Session = null;
            Running = null;
            RunningGame = null;
            int code;
            try { code = p.ExitCode; } catch (Exception) { code = 0; }   // can't read it: treat as a clean exit rather than invent a crash
            if (s != null)
            {
                Log.Write($"session ended: {g.Key} {s.Version}, {s.Minutes} min, exit {code}");
                var (hitches, worst) = s.Stutters();
                _ = SendPlaytime(s.Version, s.Minutes, hitches, worst);
                var crash = s.Check(code);
                if (crash != null) CrashCaught?.Invoke(g, crash);
                else if (Settings.AskFeedback && s.Minutes >= FeedbackAfterMinutes) _ = OfferFeedback(g, s.Version);
                _ = SyncAchievements();   // (anything earned this session goes to Discord)
            }
            Fire();
            UpdatePresence();
            MaybePredownload();
            _ = PlayingBeat();   // (1.8: off the "playing now" list)
        }

        /// <summary>Shows the feedback form unless they have already answered for this build.</summary>
        async Task OfferFeedback(Game g, string version)
        {
            var r = await Api.Get($"/launcher/feedback?version={Uri.EscapeDataString(version)}");
            if (r.Ok && r.Data.Obj("answer") == null) FeedbackWanted?.Invoke(g, version);
        }

        /// <summary>Sends a crash report (the game's error text and log tail, exit code, minutes played) to the bot, which files it.</summary>
        /// <param name="what">What the player says they were doing (may be empty).</param>
        public async Task<bool> SendCrash(CrashReport c, string what)
        {
            var r = await Api.Post("/launcher/crash", new Dictionary<string, object>
            {
                ["version"] = c.Version, ["what"] = what ?? "", ["error"] = c.Error ?? "", ["log"] = c.Log ?? "", ["exit_code"] = c.ExitCode,
                ["minutes"] = c.Minutes, ["pc"] = c.Pc,
            });
            Toast(r.Ok ? "Crash report sent: thank you! It's tracked, and you'll hear when it's fixed." : r.Message);
            return r.Ok;
        }

        /// <summary>The player's earlier answer for this build (or an empty answer), so the form can be pre-filled.</summary>
        public async Task<Dictionary<string, object>> GetFeedback(string version)
        {
            var r = await Api.Get($"/launcher/feedback?version={Uri.EscapeDataString(version)}");
            return r.Ok ? r.Data : null;
        }

        /// <summary>Sends the form's answers (fun and scary ratings, whether it ran, any crash, a note). Sending again replaces the old answer.</summary>
        public async Task<bool> SendFeedback(string version, int fun, int scary, string ran, string crash, string note)
        {
            var r = await Api.Post("/launcher/feedback", new Dictionary<string, object>
            {
                ["version"] = version, ["fun"] = fun, ["scary"] = scary, ["ran"] = ran, ["crash"] = crash, ["note"] = note ?? "",
            });
            Toast(r.Ok ? (r.Data.Bool("replaced") ? "Feedback updated. Thanks!" : "Thanks! Every answer gets read.") : r.Message);
            return r.Ok;
        }

        // ===================================================================================== playtime
        /// <summary>The bot's playtime totals for this player, once loaded.</summary>
        public Dictionary<string, object> MyPlaytime;

        /// <summary>Queues a finished session and tries to send the queue. The queue is saved in settings first, so
        /// minutes played offline (or when the launcher closes mid-send) aren't lost.</summary>
        public async Task SendPlaytime(string version, int minutes, int hitches = 0, int worstMs = 0)
        {
            if (minutes <= 0 || string.IsNullOrEmpty(version)) return;
            var item = new Dictionary<string, object> { ["version"] = version, ["minutes"] = minutes };
            if (hitches > 0) { item["hitches"] = hitches; item["worst_ms"] = worstMs; }   // (1.8: for build health's stutters an hour)
            Settings.PendingPlaytime.Add(item);
            Settings.Save();
            await FlushPlaytime();
        }

        /// <summary>Guards <see cref="FlushPlaytime"/> against running twice at once.</summary>
        bool flushing;

        /// <summary>Sends queued sessions in order. Stops at the first "can't reach the bot" (try again later); a session
        /// the bot rejects is dropped so one bad entry can't block the rest.</summary>
        public async Task FlushPlaytime()
        {
            if (flushing || Api.Token == null || Settings.PendingPlaytime.Count == 0) return;
            flushing = true;
            try
            {
                foreach (var item in Settings.PendingPlaytime.ToList())
                {
                    var r = await Api.Post("/launcher/playtime", item);
                    if (r.Offline) break;   // (later: it stays in the saved queue)
                    Settings.PendingPlaytime.Remove(item);
                    if (r.Ok) MyPlaytime = r.Data;
                }
                Settings.Save();
                Fire();
            }
            finally { flushing = false; }
        }

        /// <summary>Reloads the playtime totals.</summary>
        public async Task RefreshPlaytime()
        {
            if (Api.Token == null) return;
            var r = await Api.Get("/launcher/playtime");
            if (r.Ok) { MyPlaytime = r.Data; Fire(); }
        }

        /// <summary>Minutes as "45 min" or "2 h 05 min".</summary>
        public static string Duration(long minutes) => minutes < 60 ? $"{minutes} min" : $"{minutes / 60} h {minutes % 60:00} min";

        // ===================================================================================== background downloads
        /// <summary>The background download's cancel source (null when none is running), its game key and its progress.</summary>
        public CancellationTokenSource BgJob;
        public string BgGame;
        public Progress BgProgress;
        /// <summary>The running background task, so <see cref="StopBackgroundDownload"/> can wait for it.</summary>
        Task bgTask;

        /// <summary>The installer of the newest build, already downloaded and checked (Update then just installs it).</summary>
        public string Downloaded(Game g) => Builds.TryGetValue(g.Key, out var b) ? PcGames.Downloaded(b) ?? Delta.Prepared(g.Key, b.Version) : null;

        /// <summary>Starts a background download of the newest build for the first installed game that has an update waiting.
        /// Skipped while a job or the game is running (it would compete for bandwidth and disk), or when the setting is off.
        /// The next call (after a game exits or a refresh) picks up whatever is left.</summary>
        public void MaybePredownload()
        {
            if (!Settings.BackgroundDownloads || Job != null || BgJob != null || Running != null || SelfTest && !PredownloadInTest) return;
            foreach (var g in Games.Where(x => x.Entry.IsPc && HasAccess(x)))
            {
                var inst = PcGames.Detect(g.Entry.Install);
                if (inst == null || !Builds.TryGetValue(g.Key, out var b) || PcGames.CompareVersions(b.Version, inst.Version) <= 0 || Downloaded(g) != null) continue;
                BgJob = new CancellationTokenSource();
                BgGame = g.Key;
                BgProgress = null;
                var token = BgJob.Token;
                bgTask = Predownload(g, token);
                return;
            }
        }

        /// <summary>The self-test sets this to allow background downloads (they're off in tests otherwise).</summary>
        public bool PredownloadInTest;

        /// <summary>Downloads an update ahead of time: a smaller update's chunks if the release has a file list (prepareOnly:
        /// nothing in the game folder is touched), else the full installer. Errors are logged, never shown; cancelling just pauses
        /// (the downloaded part is kept).</summary>
        async Task Predownload(Game g, CancellationToken token)
        {
            Log.Write($"background download: {g.Key}");
            Fire();
            try
            {
                var r = await Api.Get(BuildQuery(g, link: true));
                if (!r.Ok) return;
                var b = BuildInfo.From(r.Data);
                var bgProgress = new Progress<Progress>(p => { BgProgress = p; ProgressChanged?.Invoke(); });
                var inst = PcGames.Detect(g.Entry.Install);
                DeltaResult delta = null;
                if (Settings.SmallerUpdates && inst != null)
                    try { delta = await Delta.Update(this, g, b, inst, g.Entry.Install, bgProgress, token, prepareOnly: true); }
                    catch (Exception x) when (!(x is OperationCanceledException)) { Log.Error("background download (smaller update)", x); }
                if (delta != null)
                {
                    Log.Write($"background download done: {g.Key} {b.Version} (smaller update, {delta.Downloaded:N0} bytes)");
                    Toast($"{g.Name} {b.Version} is downloaded ({PcGames.Size(delta.Downloaded)}): Update puts it in place in seconds.");
                    Notify($"{g.Name} {b.Version} is ready", "It's downloaded: press Update in ParasiteGames.", "game:" + g.Key);
                    return;
                }
                await PcGames.Download(b, async () =>
                {
                    var rr = await Api.Get(BuildQuery(g, link: true, version: b.Version));
                    return rr.Ok ? BuildInfo.From(rr.Data) : null;
                }, new Progress<Progress>(p => { BgProgress = p; ProgressChanged?.Invoke(); }), token);
                Log.Write($"background download done: {g.Key} {b.Version}");
                Toast($"{g.Name} {b.Version} is downloaded: Update installs it in seconds.");
                Notify($"{g.Name} {b.Version} is ready", "It's downloaded: press Update in ParasiteGames.", "game:" + g.Key);
            }
            catch (OperationCanceledException) { Log.Write("background download paused"); }
            catch (Exception e) { Log.Error("background download", e); }
            finally
            {
                BgJob = null;
                BgGame = null;
                BgProgress = null;
                Fire();
            }
        }

        /// <summary>Cancels the background download and waits for it to wind down (used before an install takes over).</summary>
        public async Task StopBackgroundDownload()
        {
            if (BgJob == null) return;
            BgJob.Cancel();
            try { await bgTask; } catch (Exception) { }
        }

        // ===================================================================================== the RNG Quest hub
        /// <summary>The player's RNG Quest card, a picture the bot draws. Fetched by hand (not through Api.Get) because the answer is
        /// an image, not JSON. Returns null and sets <see cref="CardProblem"/> on failure.</summary>
        /// <param name="fresh">True to make the bot redraw it instead of using its cached copy.</param>
        public async Task<BitmapImage> RngQuestCard(bool fresh = false)
        {
            if (Api.Token == null) return null;
            try
            {
                var req = new HttpRequestMessage(HttpMethod.Get, Api.Base + "/launcher/rngquest/card" + (fresh ? "?fresh=1" : ""));
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Api.Token);
                using (var r = await Api.Http.SendAsync(req))
                {
                    if (!r.IsSuccessStatusCode) { CardProblem = Json.Parse(await r.Content.ReadAsStringAsync()).Str("message") ?? "Couldn't load your card."; return null; }
                    var bytes = await r.Content.ReadAsByteArrayAsync();
                    var b = new BitmapImage();
                    // OnLoad copies the bytes into the image so the stream can be closed; Freeze makes it usable from any thread.
                    using (var s = new MemoryStream(bytes))
                    {
                        b.BeginInit();
                        b.CacheOption = BitmapCacheOption.OnLoad;
                        b.StreamSource = s;
                        b.EndInit();
                    }
                    b.Freeze();
                    CardProblem = null;
                    return b;
                }
            }
            catch (Exception e) { Log.Error("RNG Quest card", e); CardProblem = "Can't reach ParasiteGames right now."; return null; }
        }

        /// <summary>Why the card couldn't be loaded (null when it could).</summary>
        public string CardProblem;

        /// <summary>The current RNG Quest codes, or null on failure.</summary>
        public async Task<Dictionary<string, object>> RngQuestCodes() { var r = await Api.Get("/launcher/rngquest/codes"); return r.Ok ? r.Data : null; }
        /// <summary>RNG Quest's live drops and weekly challenge boards, or null on failure.</summary>
        public async Task<Dictionary<string, object>> RngQuestBoards() { var r = await Api.Get("/launcher/rngquest/boards"); return r.Ok ? r.Data : null; }

        // ===================================================================================== the studio roadmap and showcase (1.8)
        /// <summary>The studio roadmap, the same one the website shows (/launcher/site/roadmap): "studio" has the projects and their
        /// phases. Null until <see cref="LoadSiteExtras"/> has fetched it once.</summary>
        public Dictionary<string, object> Roadmap;
        /// <summary>The community showcase (/launcher/site/showcase): "items" (id, name, caption) and "channel". Null until fetched.</summary>
        public Dictionary<string, object> Showcase;
        /// <summary>When the roadmap and showcase were last fetched (they change rarely: at most every 5 minutes).</summary>
        DateTime siteExtrasAt = DateTime.MinValue;

        /// <summary>Fetches the roadmap and the showcase for the Community page, unless they were fetched in the last 5 minutes.
        /// A failure keeps what was there.</summary>
        public async Task LoadSiteExtras()
        {
            if (DateTime.UtcNow - siteExtrasAt < TimeSpan.FromMinutes(5) && Roadmap != null) return;
            siteExtrasAt = DateTime.UtcNow;
            var r = await Api.Get("/launcher/site/roadmap");
            if (r.Ok) Roadmap = r.Data;
            var s = await Api.Get("/launcher/site/showcase");
            if (s.Ok) Showcase = s.Data;
        }

        // ===================================================================================== who's playing now (1.8)
        /// <summary>Testers in a test build right now (/launcher/playing): "count" (everyone), "players" (name, game, platform,
        /// version, since, me) for testers, only those who share it. Null until fetched or when it can't be.</summary>
        public Dictionary<string, object> Playing;
        /// <summary>How many testers are playing a test build now (0 when unknown).</summary>
        public long PlayingCount => Playing?.Long("count") ?? 0;
        bool beating;   // the last heartbeat said "playing" (so the next quiet one says "stop")

        /// <summary>Tells the bot what this tester is playing (a PC build running, or the Xbox build), or that they've stopped.
        /// Runs every 90 seconds and when a game starts or ends; then refreshes the list.</summary>
        public async Task PlayingBeat()
        {
            if (Api.Token == null) return;
            Dictionary<string, object> body = null;
            if (Running != null && RunningGame != null && Find(RunningGame) is Game g && g.Entry.TestersOnly)
                body = new Dictionary<string, object> { ["game"] = g.Key, ["version"] = Session?.Version ?? "", ["platform"] = "pc" };
            else if (XboxRunning && XboxInstalled != null && Games.FirstOrDefault(x => x.Entry.IsXbox) is Game xg)
                body = new Dictionary<string, object> { ["game"] = xg.Key, ["version"] = XboxInstalled.Version ?? "", ["platform"] = "xbox" };
            if (body != null) { body["share"] = Settings.SharePlaying; await Api.Post("/launcher/playing", body); beating = true; }
            else if (beating) { await Api.Post("/launcher/playing", new Dictionary<string, object> { ["stop"] = true }); beating = false; }
            await LoadPlaying();
        }

        /// <summary>Fetches who's playing now; redraws the pages when it changed.</summary>
        public async Task LoadPlaying()
        {
            var r = await Api.Get("/launcher/playing");
            if (!r.Ok) return;
            var before = Playing == null ? null : Json.Write(Playing.Arr("players").Select(p => p.Str("name") + p.Str("platform")).ToList()) + Playing.Long("count");
            Playing = r.Data;
            var after = Json.Write(Playing.Arr("players").Select(p => p.Str("name") + p.Str("platform")).ToList()) + Playing.Long("count");
            if (before != after) Fire();
        }

        // ===================================================================================== build health (1.8, staff)
        /// <summary>Each build's numbers for staff (/launcher/admin/health): "rows" (version, downloads, players, hours, crashes,
        /// bugs, bugs_open, stutters_per_hour, worst_ms, feedback, fun, scary, ran), "newest", "have" and "behind" (names), "testers".
        /// Null for anyone who isn't staff, or when it can't be fetched.</summary>
        public async Task<Dictionary<string, object>> BuildHealth() { var r = await Api.Get("/launcher/admin/health"); return r.Ok ? r.Data : null; }

        // ===================================================================================== the testers' hub (1.8)
        /// <summary>The known issues: every bug report still open or confirmed ("issues": title, status, label, url, mine), testers
        /// only. Null when it can't be fetched (signed out, not a tester, offline).</summary>
        public async Task<Dictionary<string, object>> KnownIssues() { var r = await Api.Get("/launcher/bugs/known"); return r.Ok ? r.Data : null; }

        /// <summary>The tester board the website shows: testers with a public profile, by points this month (name, tester_points).</summary>
        public async Task<List<Dictionary<string, object>>> TesterBoard()
        {
            var r = await Api.Get("/launcher/site/profiles");
            return r.Ok ? r.Data.Arr("testers") : null;
        }

        /// <summary>RNG Quest is paused (1.8: being rebuilt; the catalog says "paused"): no world boss alerts, no codes.</summary>
        public bool RngQuestPaused => Find("rngquest")?.Entry.Paused ?? false;

        /// <summary>A showcase picture's address on the bot.</summary>
        public string ShowcasePicture(string id) => $"{Api.Base}/launcher/site/showcase/img/{Uri.EscapeDataString(id ?? "")}.jpg";

        // ===================================================================================== the Discord status
        /// <summary>Sets the Discord status line shown while browsing (for example the page name).</summary>
        public void SetPresencePage(string page)
        {
            presencePage = page;
            UpdatePresence();
        }

        /// <summary>Works out what Discord should show: playing a game, downloading one, or browsing. Clears it when the setting is off.</summary>
        public void UpdatePresence()
        {
            if (Discord == null) return;
            if (!Settings.DiscordStatus) { Discord.Set(null, null); return; }
            // Discord fetches the picture itself, so it needs a public https address (nothing for a local test bot).
            var emblem = Api.Base.StartsWith("https://") ? Api.Base + "/launcher/static/emblem.png" : null;
            var invite = Invite;
            if (Running != null && RunningGame != null)
            {
                var g = Find(RunningGame);
                Discord.Set($"Playing {g?.Name}" + (g?.Entry.Subtitle != null ? $" ({g.Entry.Subtitle})" : ""), Session != null ? $"Build {Session.Version}" : null,
                            Session?.Started ?? DateTime.Now, emblem, "ParasiteGames", "Join the server", invite);
            }
            else if (JobGame != null)
            {
                var g = Find(JobGame);
                var p = JobProgress;
                var pct = p != null && p.Total > 0 ? $"{100.0 * p.Done / p.Total:0}%" : "starting";
                Discord.Set($"Downloading {g?.Name} {(Builds.TryGetValue(JobGame, out var b) ? b.Version : "")}".Trim(), p?.Stage == "install" ? "Installing" : pct,
                            null, emblem, "ParasiteGames", "Join the server", invite);
            }
            else Discord.Set("In the ParasiteGames launcher", presencePage, startedAt, emblem, "ParasiteGames", "Join the server", invite);
        }

        /// <summary>When the launcher started (the "elapsed" clock on Discord while browsing).</summary>
        readonly DateTime startedAt = DateTime.Now;
    }
}
