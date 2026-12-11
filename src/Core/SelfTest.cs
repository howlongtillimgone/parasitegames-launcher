// The launcher's end-to-end test. Started by "--selftest" (see App.xaml.cs), it opens the real window off-screen, drives
// it like a person (navigate, press buttons, sign in, install) against the stand-in bot in tests/test_backend.py, checks
// what the state and the pages say, and takes a picture of each screen. This is not a unit-test framework: the checks
// run in order and each one builds on the state the one before left behind, so the order matters.
// It is compiled into the shipped exe (a small cost) so the very same build that players get is the one that was tested.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ParasiteGames.Launcher.UI;

namespace ParasiteGames.Launcher.Core
{
    /// <summary>
    /// ParasiteGamesLauncher.exe --selftest &lt;folder&gt; --api http://localhost:8799 --data &lt;scratch folder&gt;
    /// Drives the real window against tests/test_backend.py (pretend Discord, Roblox, server and builds), the way a person
    /// would, and writes report.json plus a picture of each screen to the folder. Exit code 0 when everything passed.
    /// PG_SELFTEST: "noinstall" skips the download/install, "nolaunch" skips starting the game.
    /// PG_SELFTEST_RELEASES: the test backend's releases.json.
    /// </summary>
    public static class SelfTest
    {
        static readonly List<Dictionary<string, object>> Steps = new List<Dictionary<string, object>>();   // the results, written to report.json
        static MainWindow w;       // the window under test
        static LauncherState s;    // its state (short names: they appear in every check)
        static string dir;         // where report.json and the pictures go
        // Stands in for the player's web browser during sign-in: the launcher opens a URL, this follows it.
        static readonly HttpClient Browser = new HttpClient(new HttpClientHandler { AllowAutoRedirect = true }) { Timeout = TimeSpan.FromSeconds(30) };

        // Records one check (and logs it, so a failed run can be read from launcher.log too). "detail" is shown in the report.
        static void Step(string name, bool ok, object detail = null)
        {
            Steps.Add(new Dictionary<string, object> { ["step"] = name, ["ok"] = ok, ["detail"] = detail?.ToString() });
            Log.Write($"SELFTEST {(ok ? "PASS" : "FAIL")} {name}{(detail != null ? " :: " + detail : "")}");
        }

        // Tells the stand-in bot how to behave next (who the pretend Discord user is, what releases exist, whether it is "restarting"...).
        // This endpoint exists only in the test bot, never in the real one.
        static async Task Admin(object body)
        {
            var r = await Api.Http.PostAsync(s.Api.Base + "/launcher/test/set", new StringContent(Json.Write(body), Encoding.UTF8, "application/json"));
            r.EnsureSuccessStatusCode();
        }

        // Builds a JSON object from key, value, key, value... (shorthand for Admin's bodies).
        static Dictionary<string, object> Set(params object[] kv)
        {
            var d = new Dictionary<string, object>();
            for (var i = 0; i < kv.Length; i += 2) d[(string)kv[i]] = kv[i + 1];
            return d;
        }

        // What the test bot has recorded (posted crash reports, stored feedback, links...), as text to search.
        static async Task<string> BackendState() => await Api.Http.GetStringAsync(s.Api.Base + "/launcher/test/state");

        /// <summary>What a browser does with a sign-in page here: follows every redirect (pretend Discord -> the bot -> the launcher).</summary>
        static void Follow(string url) => Task.Run(async () =>
        {
            try { using (var r = await Browser.GetAsync(url)) Log.Write($"SELFTEST browser ended at {r.RequestMessage.RequestUri.Host}:{r.RequestMessage.RequestUri.Port} {(int)r.StatusCode}"); }
            catch (Exception e) { Log.Error("SELFTEST browser", e); }
        });

        // Gives animations and background loads time to finish before a check or a picture (the UI has no "done" signal for these).
        static async Task Settle(int ms = 900)
        {
            await Task.Delay(ms);
            w.UpdateLayout();
        }

        // Saves a picture of the window's content. Drawn from the visual tree (not a screen grab), so it works even though the
        // window is off-screen, and nothing else on the player's desktop can end up in it.
        static void Shot(string name)
        {
            try
            {
                w.UpdateLayout();
                var el = (FrameworkElement)w.Content;
                var dpi = VisualTreeHelper.GetDpi(w);
                var rtb = new RenderTargetBitmap((int)(el.ActualWidth * dpi.DpiScaleX), (int)(el.ActualHeight * dpi.DpiScaleY),
                                                 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
                rtb.Render(el);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                using (var f = File.Create(Path.Combine(dir, name + ".png"))) enc.Save(f);
            }
            catch (Exception e) { Step("picture " + name, false, e.Message); }
        }

        // The label on a game's main button ("PLAY", "UPDATE", "HOW TO APPLY"...), which is what the player sees.
        static string Primary(string key) => s.ActionFor(s.Find(key)).Label;

        /// <summary>What a launch ticket says (its first half), or an empty object.</summary>
        // A launch ticket is "<base64url JSON>.<signature>". The test only reads the JSON half (it can't check the signature: the
        // public key is the game's business) to see who and which PC it names.
        static Dictionary<string, object> TicketBody(string ticket)
        {
            try
            {
                var b = ticket.Split('.')[0].Replace('-', '+').Replace('_', '/');
                return Json.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(b + new string('=', (4 - b.Length % 4) % 4))));
            }
            catch (Exception) { return new Dictionary<string, object>(); }
        }

        // The first scroll area under a visual (to scroll a long page to its end for a picture).
        static System.Windows.Controls.ScrollViewer FindScroll(DependencyObject o)
        {
            if (o is System.Windows.Controls.ScrollViewer sv) return sv;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) if (FindScroll(VisualTreeHelper.GetChild(o, i)) is System.Windows.Controls.ScrollViewer r) return r;
            return null;
        }

        // SHA-256 of a file, as hex: to compare installed files with the ones the pretend build was made from.
        static string Sha(string path)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
            using (var f = File.OpenRead(path)) return BitConverter.ToString(sha.ComputeHash(f)).Replace("-", "");
        }

        // Copies an install folder (not its uninstaller, which the pretend build doesn't have).
        static void CopyDir(string from, string to)
        {
            foreach (var f in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            {
                var rel = f.Substring(from.TrimEnd('\\').Length + 1);
                if (!rel.Contains("\\") && rel.StartsWith("unins", StringComparison.OrdinalIgnoreCase)) continue;
                var dest = Path.Combine(to, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                File.Copy(f, dest, true);
            }
        }

        /// <summary>Every text on screen, joined (to check what a page shows).</summary>
        static string Texts(DependencyObject root)
        {
            var sb = new StringBuilder();
            void Walk(DependencyObject o)
            {
                // (formatted text, like the news and the story, is made of several pieces: read them all)
                if (o is System.Windows.Controls.TextBlock tb)
                    sb.Append(tb.Inlines.Count > 1 || string.IsNullOrEmpty(tb.Text) ? new System.Windows.Documents.TextRange(tb.ContentStart, tb.ContentEnd).Text : tb.Text).Append('\n');
                for (var i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) Walk(VisualTreeHelper.GetChild(o, i));
            }
            Walk(root);
            return sb.ToString();
        }
        /// <summary>The edition the game page shows.</summary>
        static string PageKey() => (w.Current as GamePage)?.GameKey;

        /// <summary>Clicks a button on screen, found by its accessible name (as a person would, through its Click).
        /// Returns false if no such button is on the page, so a missing button fails the check that depends on it.</summary>
        static bool Press(string name)
        {
            if (!(FindButton(w, name) is System.Windows.Controls.Button b)) return false;
            b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            return true;
        }

        // Depth-first search of the visual tree for any element whose AutomationProperties.Name matches (1.8: cards).
        static DependencyObject FindByName(DependencyObject root, string name)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var c = VisualTreeHelper.GetChild(root, i);
                if (System.Windows.Automation.AutomationProperties.GetName(c) == name) return c;
                var r = FindByName(c, name);
                if (r != null) return r;
            }
            return null;
        }

        // Depth-first search of the visual tree for a Button whose AutomationProperties.Name matches.
        static DependencyObject FindButton(DependencyObject root, string name)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var c = VisualTreeHelper.GetChild(root, i);
                if (c is System.Windows.Controls.Button && System.Windows.Automation.AutomationProperties.GetName(c) == name) return c;
                var r = FindButton(c, name);
                if (r != null) return r;
            }
            return null;
        }

        /// <summary>Runs every check in order and writes report.json plus the pictures into outDir.</summary>
        /// <returns>0 when everything passed, 1 otherwise (it becomes the process exit code, for scripts).</returns>
        public static async Task<int> Run(MainWindow window, string outDir)
        {
            w = window;
            s = w.State;
            dir = outDir;
            Directory.CreateDirectory(dir);
            var opts = (Environment.GetEnvironmentVariable("PG_SELFTEST") ?? "").ToLowerInvariant();
            var releases = Environment.GetEnvironmentVariable("PG_SELFTEST_RELEASES") ?? "";
            // "Open this address in the browser" becomes "fetch it ourselves", so sign-in needs no human and no real browser.
            s.OpenUrl = Follow;
            // The game is started with no window and no graphics, writing its log where the test can read it.
            s.LaunchArgs = "-batchmode -nographics -logFile \"" + Path.Combine(Paths.Data, "game_selftest.log") + "\"";
            // Any exception ends the run as one failed step (so the report still gets written).
            try
            {
                // Start from a known pretend world: a tester with a Roblox connection, Discord answering, nothing linked.
                await Admin(Set("identity", "tester", "conn", true, "discord", "ok", "reset_links", true, "ready", true, "reset_feedback", true));
                if (s.Api.Token != null) await s.SignOut();
                await s.RefreshAll();
                // Proves: the game list comes from the bot, editions are grouped into families, and the music files are readable.
                Step("catalog: 3 games from the bot, plus the Xbox edition made from the PC build's", s.Games.Count == 4 && s.Games.Count(g => !g.Entry.IsXbox) == 3
                     && s.Find("blackthorn-xbox")?.Entry.ParentKey == "blackthorn-pc", string.Join(", ", s.Games.Select(g => g.Key)));
                var pc = s.Find("blackthorn-pc");
                Step("catalog: the PC build's gallery", pc.Entry.Gallery.Count >= 3, pc.Entry.Gallery.Count);
                s.Settings.Editions.Clear();
                var bt = s.FindFamily("blackthorn");
                Step("one card per game: Blackthorn's Roblox preview, PC and Xbox test builds together", s.Families.Count == 2 && bt?.Editions.Count == 3,
                     string.Join(", ", s.Families.Select(f => $"{f.Key} ({string.Join(" + ", f.Editions.Select(x => x.Entry.Edition))})")));
                Step("1.8 catalog: Blackthorn first, RNG Quest paused (being rebuilt)", s.Families[0].Key == "blackthorn" && s.FindFamily("rngquest")?.Paused == true && s.RngQuestPaused,
                     string.Join(", ", s.Families.Select(f => f.Key + (f.Paused ? " (paused)" : ""))));
                Sound.Enabled = true; Sound.Volume = 0; Sound.UiSounds = false;   // (the music plays at volume 0: nothing is heard)
                Step("sounds: the UI sounds and both themes are there and load", Sound.CheckFiles() == null, Sound.CheckFiles());

                // ---- the pages, signed out ----
                // Proves: each page opens with no account, Roblox's public data arrives, and Play would open Roblox the right way.
                w.Navigate("home");
                await Settle(1400);
                Shot("01_home");
                Step("home shows a featured game with its button", w.Current.Key == "home", w.Current.Key);
                var homeGame = (w.Current as HomePage)?.FeaturedGame;
                Step("1.8 home: the \"what's coming\" strip, with a link to the roadmap", FindButton(w, "Roadmap") != null, null);
                Step("1.8 home: opens on Blackthorn, in its look (smoke and veins) and with its music", homeGame?.Key.StartsWith("blackthorn") == true
                     && w.Current.Theme == "horror" && w.Current.Veins > 0 && Sound.Track == "blackthorn", $"{homeGame?.Key}; {w.Current.Theme}, veins {w.Current.Veins}; {Sound.Track}");
                var rq = s.Find("rngquest");
                Step("Roblox API: RNG Quest's details", rq.Roblox != null && rq.Roblox.Visits > 0 && rq.Roblox.Thumbnails.Count > 0,
                     rq.Roblox == null ? "none" : $"{rq.Roblox.Name}: {rq.Roblox.Playing} playing, {rq.Roblox.Visits} visits, {rq.Roblox.Thumbnails.Count} pictures, video {rq.HasVideo}");
                Step("Roblox API: the Blackthorn preview's details", s.Find("blackthorn-roblox").Roblox?.Name != null, s.Find("blackthorn-roblox").Roblox?.Name);
                Step("RNG Quest: gallery from Roblox (pictures + its preview video)", rq.Gallery.Count >= 2 && rq.Gallery.Any(x => x.IsVideo) == rq.HasVideo, rq.Gallery.Count);
                var player = RobloxInfo.PlayerInstalled();
                var url = RobloxInfo.PlayUrl(rq.Entry.Place, player);
                Step("Play opens Roblox the right way", player ? url == "roblox://experiences/start?placeId=106640367369716" : url.StartsWith("https://www.roblox.com/games/"),
                     $"Roblox player installed: {player} -> {url}");
                w.Navigate("library");
                await Settle();
                Shot("02_library");
                Step("1.8 library: the coming-soon cards (Chapter Four, RNG Quest's rebuild, PATHOGEN)", FindByName(w, "The Last Patient") != null && FindByName(w, "PATHOGEN") != null
                     && Studio.Soon.Length == 3, null);
                w.OpenGame("rngquest");
                await Settle(1300);
                Shot("03_game_rngquest");
                Step("RNG Quest's page: PLAY", Primary("rngquest") == "PLAY", Primary("rngquest"));
                Step("RNG Quest's page: the bright gold look and its own music", w.Current.Theme == "gold" && Sound.Track == "rngquest" && Sound.TrackLoaded,
                     $"{w.Current.Theme}; {Sound.Track}, loaded {Sound.TrackLoaded} {Sound.Problem}");
                Step("1.8 RNG Quest's page: says it's being rebuilt, no CODES tab, leaderboards still there", Texts(w).Contains("BEING REBUILT")
                     && FindButton(w, "CODES") == null && FindButton(w, "LEADERBOARDS") != null && FindButton(w, "YOU") != null, null);
                w.OpenGame("rngquest", "gallery");
                await Settle(1500);
                Shot("04_game_rngquest_gallery");
                w.Navigate("news");
                await Settle(1200);
                Shot("05_news");
                Step("news: updates, announcements and sneak peeks", s.News.Count >= 5 && s.News.Any(n => n.Kind == "update") && s.News.Any(n => n.Kind == "announcement"),
                     string.Join(", ", s.News.GroupBy(n => n.Kind).Select(g => $"{g.Count()} {g.Key}")));
                Step("news: no test-build notes while signed out", s.News.All(n => n.Kind != "build"), null);
                Step("1.8 news: pills for every source, Blackthorn first and Studio last", FindButton(w, "Blackthorn") != null && FindButton(w, "Studio") != null
                     && FindButton(w, "Launcher") != null, null);
                w.Navigate("community");
                await Settle(1200);
                Shot("06_community");
                Step("community: counts and events", s.Community != null && s.Community.Members > 0 && s.Community.Events.Count > 0,
                     s.Community == null ? "none" : $"{s.Community.Members} members, {s.Community.Online} online, {s.Community.Events.Count} events");
                var projects = s.Roadmap?.Obj("studio")?.Arr("projects");
                Step("1.8 community: the studio roadmap and the showcase, in the studio's look (no world boss)", projects?.Count > 0 && s.Showcase?.Arr("items").Count > 0
                     && w.Current.Theme == "horror" && Texts(w).Contains("WHAT'S COMING, AND WHEN") && !Texts(w).Contains("world boss"),
                     $"{projects?.Count} projects, {s.Showcase?.Arr("items").Count} pictures, {w.Current.Theme}");
                w.Navigate("settings");
                await Settle();
                Shot("07_settings");
                // Settings > About > Credits (1.7.2): the card opens and lists the packs (from the bot, or the copy built in)
                var credited = Press("CREDITS");
                await Settle(1500);
                var creditsText = w.CardOpen ? Credits.Text(Credits.Offline()) : "";
                Shot("07b_credits");
                Step("settings: CREDITS opens the credits, with RabiMaster9's packs", credited && w.CardOpen && creditsText.Contains("RabiMaster9"),
                     !credited ? "no CREDITS button" : !w.CardOpen ? "no card" : $"{creditsText.Length} characters");
                Step("credits: the copy built into the exe has them too", Credits.Text(Credits.BuiltIn()).Contains("create.roblox.com/store/asset/"));
                if (w.CardOpen) w.CloseCard();

                // ---- Blackthorn: one page, the Roblox preview and the PC test build ----
                // Proves: both editions share one page, the starting edition is the right one for a signed-out visitor, the gallery is locked,
                // and the edition pills switch editions.
                w.OpenGame("blackthorn");
                await Settle(1400);
                Shot("08a_blackthorn_roblox");
                Step("1.8 Blackthorn's page: the website's showcase tabs (features, chapters, music, FAQ)", FindButton(w, "FEATURES") != null && FindButton(w, "CHAPTERS") != null
                     && FindButton(w, "MUSIC") != null && FindButton(w, "FAQ") != null, null);
                w.OpenGame("blackthorn-roblox", "features");
                await Settle(900);
                Shot("08c_blackthorn_features");
                var featuresOk = Texts(w).Contains("THE CASE BOARD");
                w.OpenGame("blackthorn-roblox", "chapters");
                await Settle(900);
                Shot("08d_blackthorn_chapters");
                var chaptersOk = FindByName(w, "Chapter Four: The Last Patient") != null && Texts(w).Contains("THE LAST PATIENT");
                w.OpenGame("blackthorn-roblox", "music");
                await Settle(700);
                Shot("08e_blackthorn_music");
                var musicOk = FindButton(w, "Play Ward C") != null && Studio.Tracks.Length == 6;
                w.OpenGame("blackthorn-roblox", "faq");
                await Settle(600);
                Step("1.8 Blackthorn's tabs show the features, the four chapters, the soundtrack and the questions",
                     featuresOk && chaptersOk && musicOk && Texts(w).Contains("How scary is it?"), $"features {featuresOk}, chapters {chaptersOk}, music {musicOk}");
                w.OpenGame("blackthorn-roblox");
                await Settle(500);
                Step("Blackthorn's page opens on the Roblox preview for someone signed out", PageKey() == "blackthorn-roblox" && Primary("blackthorn-roblox") == "PLAY", PageKey());
                Step("Blackthorn's page: the horror look and its own music", w.Current.Theme == "horror" && Sound.Track == "blackthorn" && Sound.TrackLoaded,
                     $"{w.Current.Theme}; {Sound.Track}, loaded {Sound.TrackLoaded} {Sound.Problem}");
                w.OpenGame("blackthorn-roblox", "gallery");
                await Settle(1500);
                Shot("08b_blackthorn_gallery_locked");
                w.OpenGame("blackthorn-roblox");
                await Settle(600);
                var pressed = Press("PC test build");
                await Settle(1300);
                Step("edition pills: PC TEST BUILD switches the same page over", pressed && PageKey() == "blackthorn-pc", PageKey());

                // ---- the PC test build ----
                // Proves the tester gate step by step: signed out -> member without the role -> not in the server -> tester,
                // and that each state shows the right button and refuses to start the game. Also the launch ticket and the gallery pictures that only testers get.
                w.OpenGame("blackthorn-pc");
                await Settle(1300);
                Shot("08_pc_signed_out");
                Step("PC build locked when signed out", s.Access() == AccessLevel.SignedOut && Primary("blackthorn-pc") == "SIGN IN WITH DISCORD", Primary("blackthorn-pc"));
                await Admin(Set("discord", "cancel"));
                var signed = await s.DoSignIn();
                Step("cancelled Discord sign-in leaves you signed out", !signed && s.Api.Token == null, s.LastToast);
                await Admin(Set("discord", "ok", "identity", "member"));
                signed = await s.DoSignIn();
                Step("Discord sign-in (loopback + PKCE)", signed && s.Api.Token != null, s.LastToast);
                await Settle();
                Shot("09_pc_member_not_tester");
                Step("member without the role: locked, shows how to apply", s.Access() == AccessLevel.NotTester && Primary("blackthorn-pc") == "HOW TO APPLY", Primary("blackthorn-pc"));
                Step("non-tester can't start the installed build", !await s.PlayPc(pc), s.LastToast);
                await Admin(Set("identity", "outsider"));
                await s.CheckMe();
                await Settle();
                Shot("10_pc_not_in_server");
                Step("not in the server: JOIN THE SERVER", s.Access() == AccessLevel.NotMember && Primary("blackthorn-pc") == "JOIN THE SERVER", Primary("blackthorn-pc"));
                await Admin(Set("identity", "tester"));
                await s.CheckMe();
                await s.RefreshNews();
                await Settle(1000);
                Shot("11_pc_tester");
                var inst = PcGames.Detect(pc.Entry.Install);
                Step("tester: unlocked", s.Access() == AccessLevel.Tester && s.Builds.ContainsKey("blackthorn-pc"),
                     $"{Primary("blackthorn-pc")}; installed {inst?.Version ?? "no"}; latest {(s.Builds.TryGetValue("blackthorn-pc", out var bb) ? bb.Version : "?")}");
                Step("news: testers see the test-build notes", s.News.Any(n => n.Kind == "build"), string.Join(", ", s.News.Where(n => n.Kind == "build").Select(n => n.Title)));
                var tk = await s.TicketFor(pc);
                var tkBody = TicketBody(tk);
                Step("launch ticket from the bot: this tester, this PC, 12 hours", tkBody.Str("name") == "Test Tester" && tkBody.Str("pc") == LauncherState.MachineId
                     && tkBody.Long("exp") - tkBody.Long("iat") == 12 * 3600 && tkBody.Str("game") == "blackthorn-pc", tk == null ? s.LastToast : Json.Write(tkBody));
                s.Settings.Editions.Clear();
                Step("tester: Blackthorn's card starts on the PC test build", s.EditionFor(bt)?.Key == "blackthorn-pc", s.EditionFor(bt)?.Key);
                w.Navigate("library");
                await Settle(1000);
                Shot("11b_library_tester");
                w.OpenGame("blackthorn");
                await Settle(800);
                pressed = Press("Roblox preview");
                await Settle(1000);
                var onRoblox = PageKey();
                w.OpenGame("blackthorn", "gallery");
                await Settle(2000);
                Shot("11c_blackthorn_tester_gallery");
                var toBuild = Press("BUILD");
                await Settle(800);
                Step("tester: Roblox preview pill, then BUILD goes back to the PC build", pressed && onRoblox == "blackthorn-roblox" && toBuild && PageKey() == "blackthorn-pc"
                     && ((GamePage)w.Current).Tab == "build", $"{onRoblox} -> {PageKey()} / {(w.Current as GamePage)?.Tab}");
                w.OpenGame("blackthorn-pc", "gallery");
                await Settle(2200);
                Shot("12_pc_gallery");
                var shotFile = await Images.Get(pc.Gallery.First(x => !x.IsVideo).Full, 0, s.Api.Token);
                Step("the PC gallery's pictures come from the repo through the bot (testers only)", shotFile != null, shotFile == null ? "none" : $"{shotFile.PixelWidth}x{shotFile.PixelHeight}");
                w.ShowLightbox(pc.Gallery.Where(x => !x.IsVideo).ToList(), 2);
                await Settle(1600);
                Shot("13_lightbox");
                Step("picture viewer opens", w.LightboxOpen, null);
                w.CloseLightbox();
                w.OpenGame("blackthorn-pc", "build");
                await Settle();
                Shot("14_pc_build_tab");

                // ---- the bot restarts: a tester stays a tester ----
                // Proves: when the bot is briefly unreachable the tester keeps access (the offline grace period) and sees no false "your role ended".
                s.LastToast = null;
                await Admin(Set("ready", false));
                await s.CheckMe();
                Step("bot restarting -> tester keeps access, no false 'role ended'",
                     s.Access() == AccessLevel.TesterOffline && (s.LastToast == null || !s.LastToast.Contains("ended")), $"{s.Access()}; toast: {s.LastToast}");
                await Admin(Set("ready", true));
                await s.CheckMe();
                Step("bot back -> tester again", s.Access() == AccessLevel.Tester, s.Access().ToString());

                // ---- start the installed build (no window) and stop it: then the feedback form ----
                // Proves: a shortcut's --play hand-over starts the game, the game accepts the launch ticket, a normal exit leads to the feedback form,
                // and a crash (a fake Unity crash folder) is noticed, scrubbed of the user and PC names, and posted to the bot. Skipped by PG_SELFTEST=nolaunch.
                CrashReport caught = null;
                s.CrashCaught += (g, c) => caught = c;
                s.FeedbackAfterMinutes = 0;
                if (!opts.Contains("nolaunch") && inst != null)
                {
                    var gameLog = Path.Combine(Paths.Data, "game_selftest.log");
                    try { File.Delete(gameLog); } catch (Exception) { }
                    // (the way its desktop shortcut does it from 1.0.12.0: "--play blackthorn-pc" hands over to the launcher)
                    PlayRequest.Put("blackthorn-pc");
                    w.TakePlayRequest();
                    for (var i = 0; i < 150 && s.Running == null; i++) await Task.Delay(100);
                    var started = s.Running != null;
                    await Task.Delay(1500);
                    var p = s.Running;
                    var alive = p != null && !p.HasExited;
                    Step("a shortcut's hand-over (--play) starts Blackthorn.exe from the install folder", started && p != null && PageKey() == "blackthorn-pc",
                         alive ? $"running, pid {p.Id}" : $"exited {(p != null && p.HasExited ? p.ExitCode.ToString() : "?")}");
                    if (PcGames.CompareVersions(inst.Version, "1.0.12.0") >= 0)
                    {   // (1.0.12.0 on: test builds check the launch ticket and put the tester's name on the watermark)
                        string seen = "";
                        for (var i = 0; i < 300 && !seen.Contains("[LaunchTicket]"); i++)
                        {
                            await Task.Delay(100);
                            try { using (var f = new FileStream(gameLog, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) using (var r = new StreamReader(f)) seen = r.ReadToEnd(); } catch (Exception) { }
                        }
                        var line = seen.Split('\n').FirstOrDefault(x => x.Contains("[LaunchTicket]") || x.Contains("Licensed to"))?.Trim();
                        Step("the game accepts the launcher's ticket and names the tester on its watermark", seen.Contains("[LaunchTicket] started from the launcher for Test Tester") && seen.Contains("Licensed to Test Tester"), line ?? "nothing in the game's log");
                    }
                    if (s.Session != null) s.Session.StoppedByLauncher = true;   // (the test stops it: not a crash)
                    try { if (p != null && !p.HasExited) { p.Kill(); p.WaitForExit(5000); } } catch (Exception) { }
                    foreach (var q in Process.GetProcessesByName("UnityCrashHandler64")) { try { if (q.StartTime > DateTime.Now.AddMinutes(-1)) q.Kill(); } catch (Exception) { } }
                    for (var i = 0; i < 40 && !w.CardOpen; i++) await Task.Delay(100);
                    await Settle(700);
                    Shot("15_feedback_form");
                    Step("after a session: the feedback form, not a crash", w.CardOpen && caught == null, $"card {w.CardOpen}, crash {caught != null}");
                    w.CloseCard();

                    // a crash this time: Unity's crash folder appears while it runs
                    started = await s.PlayPc(pc);
                    await Task.Delay(1200);
                    var crashDir = Path.Combine(Path.GetTempPath(), "Blackthorn", "Blackthorn", "Crashes", "Crash_selftest_" + DateTime.Now.ToString("HHmmss"));
                    Directory.CreateDirectory(crashDir);
                    File.WriteAllText(Path.Combine(crashDir, "error.log"), "Blackthorn.exe caused an Access Violation (0xc0000005) in module UnityPlayer.dll (self-test)");
                    p = s.Running;
                    try { if (p != null && !p.HasExited) { p.Kill(); p.WaitForExit(5000); } } catch (Exception) { }
                    foreach (var q in Process.GetProcessesByName("UnityCrashHandler64")) { try { if (q.StartTime > DateTime.Now.AddMinutes(-1)) q.Kill(); } catch (Exception) { } }
                    for (var i = 0; i < 40 && caught == null; i++) await Task.Delay(100);
                    await Settle(700);
                    Shot("16_crash_dialog");
                    Step("crash catcher: Unity's crash report is noticed", caught != null && w.CardOpen && (caught.Error ?? "").Contains("Access Violation"),
                         caught == null ? "none" : $"exit {caught.ExitCode}, {caught.Pc.Str("cpu")} / {caught.Pc.Str("gpu")} / {caught.Pc.Str("ram")}, log {(caught.Log ?? "").Length} chars");
                    Step("crash catcher: no user or PC names in the log", caught != null && (caught.Log ?? "").IndexOf(Environment.UserName, StringComparison.OrdinalIgnoreCase) < 0
                                                                          && (caught.Log ?? "").IndexOf(Environment.MachineName, StringComparison.OrdinalIgnoreCase) < 0, null);
                    w.CloseCard();
                    var sent = caught != null && await s.SendCrash(caught, "Opening the ward door (self-test)");
                    var st = await BackendState();
                    Step("crash report posted in tester-bugs, tracked, with the log attached", sent && st.Contains("Crash in Blackthorn") && st.Contains("Player_"), s.LastToast);
                    try { Directory.Delete(crashDir, true); } catch (Exception) { }
                }

                // ---- the feedback form's answer lands with the build's other answers ----
                // Proves: the form's answers reach the bot and are tagged as coming from the launcher.
                var fb = await s.SendFeedback(inst?.Version ?? "1.0.11.0", 4, 5, "smooth", "no", "Loved the ward (self-test)");
                var fbState = await BackendState();
                Step("feedback from the launcher stored with the build's answers", fb && fbState.Contains("Loved the ward") && fbState.Contains("\"via\": \"launcher\""), s.LastToast);

                // ---- playtime ----
                // Proves: minutes played are reported to the bot and the queue of unsent playtime empties.
                await s.SendPlaytime(inst?.Version ?? "1.0.11.0", 42, 25, 180);   // (1.8: with 25 logged stutters, the worst 180 ms)
                Step("playtime counted", s.MyPlaytime.Long("total") >= 42 && s.Settings.PendingPlaytime.Count == 0, Json.Write(s.MyPlaytime));

                // ---- 1.8: who's playing now (the heartbeat a running test build sends, and the list) ----
                var pv = inst?.Version ?? "1.0.11.0";
                await s.Api.Post("/launcher/playing", new Dictionary<string, object> { ["game"] = "blackthorn-pc", ["version"] = pv, ["platform"] = "pc", ["share"] = true });
                await s.LoadPlaying();
                Step("1.8 playing now: a tester in a test build is on the list, with their name", s.PlayingCount >= 1 && s.Playing.Arr("players").Any(p => p.Bool("me")),
                     s.Playing == null ? "none" : $"{s.PlayingCount} playing");
                w.OpenGame("blackthorn-pc");
                await Settle(900);
                Shot("20b_playing_now");
                var playingShown = Texts(w).Contains("Playing now: You");
                await s.Api.Post("/launcher/playing", new Dictionary<string, object> { ["stop"] = true });
                await s.LoadPlaying();
                Step("1.8 playing now: shown on Blackthorn's page, and off the list when they stop", playingShown && s.PlayingCount == 0, $"shown {playingShown}, then {s.PlayingCount}");

                // ---- every build, and the nightly channel ----
                // Proves: testers see only releases, the nightly group also sees pre-releases, and the nightly switch makes the newest nightly the "latest".
                var relNow = Json.ParseAny(File.ReadAllText(releases)) as object[];
                var nightlyRel = new Dictionary<string, object>((Dictionary<string, object>)relNow[0]) { ["tag"] = "blackthorn-pc-v1.0.12.0", ["name"] = "Blackthorn 1.0.12.0 nightly", ["prerelease"] = true };
                await Admin(Set("releases", new object[] { nightlyRel, relNow[0] }));
                var asTester = await s.ListBuilds(pc);
                await Admin(Set("identity", "staff"));
                await s.CheckMe();
                // 1.8: build health, for staff
                var hl = await s.BuildHealth();
                Step("1.8 build health: staff get each build's numbers (testers, hours, crashes, bugs, stutters, feedback)", hl?.Arr("rows").Count > 0 && hl.Str("newest") != null,
                     hl == null ? "none" : Json.Write(hl.Arr("rows").FirstOrDefault()));
                w.OpenGame("blackthorn-pc", "health");
                await Settle(1800);
                Shot("14b_build_health");
                Step("1.8 HEALTH tab: on Blackthorn's test build, for staff", (w.Current as GamePage)?.Tab == "health" && Texts(w).Contains("frames over 48 ms"), (w.Current as GamePage)?.Tab);
                var asStaff = await s.ListBuilds(pc);
                Step("build list: testers see releases, the nightly group sees nightlies too",
                     asTester?.Count == 1 && asStaff?.Count == 2 && asStaff[0].Nightly && s.NightlyAllowed, $"tester {asTester?.Count}, staff {asStaff?.Count}");
                s.Settings.Nightly = true;
                await s.CheckMe();
                Step("nightly channel on: the newest nightly is the latest", s.Builds.TryGetValue("blackthorn-pc", out var nb) && nb.Version == "1.0.12.0", nb?.Version);
                s.Settings.Nightly = false;
                await Admin(Set("identity", "tester", "releases", relNow));
                await s.CheckMe();
                await Settle(500);
                Step("1.8 build health: not for testers", await s.BuildHealth() == null && FindButton(w, "HEALTH") == null, null);

                // ---- a new build downloads by itself in the background ----
                // Proves: when a newer build appears, the launcher fetches it ahead of time so pressing Update only has to install. Skipped by noinstall.
                if (!opts.Contains("noinstall") && inst != null)
                {
                    var bgRel = new Dictionary<string, object>((Dictionary<string, object>)relNow[0]) { ["tag"] = "blackthorn-pc-v1.0.98.0", ["name"] = "Blackthorn 1.0.98.0" };
                    await Admin(Set("releases", new object[] { bgRel, relNow[0] }));
                    s.PredownloadInTest = true;
                    await s.CheckMe();
                    for (var i = 0; i < 600 && s.BgJob != null; i++) await Task.Delay(100);
                    w.Navigate("home");
                    await Settle(1300);
                    Shot("17_home_update_downloaded");
                    Step("background download: the update is ready before Update is pressed", s.Downloaded(pc) != null && s.StatusOf(pc, out _).Contains("ready"), s.StatusOf(pc, out _));
                    s.PredownloadInTest = false;
                    try { File.Delete(s.Downloaded(pc)); } catch (Exception) { }
                    await Admin(Set("releases", relNow));
                    await s.CheckMe();
                }

                // ---- a newer build in the repo: UPDATE, featured on the home page ----
                // Proves: a newer release turns PLAY into UPDATE and the home page features that game.
                var original = File.ReadAllText(releases);
                var rel = Json.ParseAny(original) as object[];
                var r0 = (Dictionary<string, object>)rel[0];
                var newer = new Dictionary<string, object>(r0) { ["tag"] = "blackthorn-pc-v1.0.99.0", ["name"] = "Blackthorn 1.0.99.0", ["notes"] = "- A pretend newer build for the self-test\n- **Chapter 3** is in" };
                await Admin(Set("releases", new object[] { newer, r0 }));
                await s.CheckMe();
                w.Navigate("home");
                await Settle(1500);
                Shot("15_home_update");
                Step("newer build in the repo -> UPDATE", inst == null || Primary("blackthorn-pc") == "UPDATE", Primary("blackthorn-pc"));
                var featured = (w.Current as HomePage)?.FeaturedGame;
                var featuredLabel = featured != null ? s.ActionFor(featured).Label : null;
                Step("home features the game that needs updating", inst == null || (featured?.Key == "blackthorn-pc" && featuredLabel == "UPDATE"), $"{featured?.Key}: {featuredLabel}");
                await Admin(Set("releases", rel));
                await s.CheckMe();

                // ---- download (stopped halfway, then resumed), checksum, quiet install ----
                // Proves: a cancelled download keeps its partial file, the next try resumes it, the SHA-256 is checked, the speed limit works,
                // the quiet install works and leaves the desktop shortcut as it was. Skipped by noinstall.
                if (!opts.Contains("noinstall"))
                {
                    w.OpenGame("blackthorn-pc");
                    var lnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Blackthorn (Test Build).lnk");
                    var hadShortcut = File.Exists(lnk);
                    PcGames.SpeedLimitBytes = 40L << 20;   // (40 MB/s: slow enough to stop it halfway, and the speed limit gets tested)
                    var t1 = s.InstallPc(pc, repair: true);
                    string part = null;
                    var shotTaken = false;
                    for (var i = 0; i < 600 && !t1.IsCompleted; i++)
                    {
                        await Task.Delay(25);
                        part = Directory.Exists(Paths.Downloads) ? Directory.GetFiles(Paths.Downloads, "*.part").FirstOrDefault() : null;
                        if (part != null && new FileInfo(part).Length > 60_000_000)
                        {
                            if (!shotTaken) { await Settle(50); Shot("16_pc_downloading"); shotTaken = true; }
                            s.Job?.Cancel();
                            break;
                        }
                    }
                    var first = await t1;
                    var partSize = part != null && File.Exists(part) ? new FileInfo(part).Length : 0;
                    PcGames.SpeedLimitBytes = 0;
                    Step("download stops halfway when cancelled, keeping what it has (speed limit on)", !first && partSize > 0 && partSize < 200_000_000, $"{partSize:N0} bytes kept");
                    var sw = Stopwatch.StartNew();
                    var ok = await s.InstallPc(pc, repair: true);
                    var log = File.Exists(Paths.LogFile) ? File.ReadAllText(Paths.LogFile) : "";
                    Step("download resumes, checksum matches, quiet install succeeds", ok && log.Contains("checksum ok") && log.Contains("download resumes at"), $"{sw.Elapsed.TotalSeconds:0} s; {s.LastToast}");
                    var after = PcGames.Detect(pc.Entry.Install);
                    Step("installed build detected afterwards", after != null && s.Builds.TryGetValue("blackthorn-pc", out var lb) && after.Version == lb.Version, after?.DisplayVersion);
                    Step("the install kept the desktop shortcut as it was", File.Exists(lnk) == hadShortcut, $"{(hadShortcut ? "had one" : "had none")}: {lnk}");
                }

                // ---- smaller updates (1.5): only the parts of the files that changed, and Verify files ----
                // Proves the chunked update path: a pretend newer build (one file changed in the middle, one added, one removed) is fetched as small pieces
                // and swapped in; Verify files finds a damaged file and repairs it from a small download; and a build with no file list still uses its installer.
                if (!opts.Contains("noinstall") && PcGames.Detect(pc.Entry.Install) is Installed cur)
                {
                    // a pretend 1.0.99.0: the installed files, one of them grown in the middle, one new, one gone
                    var fake = Path.Combine(dir, "build_1.0.99.0");
                    var outDelta = Path.Combine(dir, "delta_out");
                    CopyDir(cur.Dir, fake);
                    var changed = new DirectoryInfo(Path.Combine(fake, "Blackthorn_Data")).GetFiles().Where(f => f.Length > 2_000_000 && f.Length < 60_000_000).OrderBy(f => f.Length).First();
                    var bytes = File.ReadAllBytes(changed.FullName);
                    var grown = new byte[bytes.Length + 4096];
                    Buffer.BlockCopy(bytes, 0, grown, 0, bytes.Length / 2);
                    for (var i = 0; i < 4096; i++) grown[bytes.Length / 2 + i] = (byte)(i * 31 + 7);
                    Buffer.BlockCopy(bytes, bytes.Length / 2, grown, bytes.Length / 2 + 4096, bytes.Length - bytes.Length / 2);
                    File.WriteAllBytes(changed.FullName, grown);
                    File.WriteAllText(Path.Combine(fake, "Blackthorn_Data", "selftest_new.txt"), "Added by the self-test's pretend build.");
                    File.Delete(Path.Combine(fake, "TEST BUILD - READ ME.txt"));
                    var made = Delta.Make(fake, outDelta, "blackthorn-pc", "1.0.99.0", "blackthorn-pc-v1.0.99.0", null, null, "1.0.99.0 test selftest", "Blackthorn Test Build 1.0.99.0 (self-test)");
                    // the installed build's own file list (only its file names matter here: an update removes only files a previous build put there)
                    var oldList = Path.Combine(outDelta, $"blackthorn-pc-{cur.Version}.files.gz");
                    var oldFiles = new DeltaManifest { Game = "blackthorn-pc", Version = cur.Version, Tag = (string)r0["tag"] };
                    oldFiles.Packs.Add((string)r0["tag"]);
                    foreach (var f in Directory.GetFiles(cur.Dir, "*", SearchOption.AllDirectories))
                        oldFiles.Files.Add(new DeltaFile { Path = f.Substring(cur.Dir.TrimEnd('\\').Length + 1).Replace('\\', '/'), Size = new FileInfo(f).Length, Sha = "", Chunks = new int[0] });
                    File.WriteAllBytes(oldList, oldFiles.Write());
                    var r0Listed = new Dictionary<string, object>(r0)
                    {
                        ["assets"] = ((object[])r0["assets"]).Concat(new object[] { new Dictionary<string, object> { ["name"] = Path.GetFileName(oldList), ["path"] = oldList } }).ToArray(),
                    };
                    // and a file of the player's own in the game's folder: no update or Verify files may remove it
                    var mine = Path.Combine(cur.Dir, "selftest_my_notes.txt");
                    File.WriteAllText(mine, "A file the player keeps in the game's folder (self-test).");
                    var a0 = (Dictionary<string, object>)((object[])r0["assets"])[0];
                    var rel99 = new Dictionary<string, object>(r0)
                    {
                        ["tag"] = "blackthorn-pc-v1.0.99.0", ["name"] = "Blackthorn 1.0.99.0 (smaller update)",
                        ["assets"] = new object[]
                        {
                            new Dictionary<string, object>(a0) { ["name"] = "Blackthorn_TestBuild_1.0.99.0_selftest_Setup.exe" },
                            new Dictionary<string, object> { ["name"] = "blackthorn-pc-1.0.99.0.files.gz", ["path"] = made["list"] },
                            new Dictionary<string, object> { ["name"] = "blackthorn-pc-1.0.99.0.pack", ["path"] = made["pack"] },
                        },
                    };
                    await Admin(Set("releases", new object[] { rel99, r0Listed }));
                    s.PredownloadInTest = true;
                    await s.CheckMe();
                    for (var i = 0; i < 1200 && s.BgJob != null; i++) await Task.Delay(100);
                    s.PredownloadInTest = false;
                    var store = Delta.Prepared("blackthorn-pc", "1.0.99.0");
                    var fetched = store != null ? new FileInfo(Path.Combine(store, "got.bin")).Length : -1;
                    Step("smaller update: the background download fetches only the changed parts", store != null && fetched > 0 && fetched < 2_000_000 && s.Downloaded(pc) != null,
                         $"{fetched:N0} bytes of a {(long)made["pack_size"]:N0}-byte pack");
                    var swd = Stopwatch.StartNew();
                    var updated = await s.InstallPc(pc);
                    var now99 = PcGames.Detect(pc.Entry.Install);
                    var dr = s.LastDelta;
                    var changedRel = changed.FullName.Substring(fake.Length + 1);
                    Step("smaller update: 1.0.99.0 put together, checked and swapped in (old files kept unless changed)",
                         updated && now99?.Version == "1.0.99.0" && dr != null && dr.Rebuilt == 2 && dr.Removed == 1 && Sha(Path.Combine(now99.Dir, changedRel)) == Sha(changed.FullName)
                         && File.Exists(Path.Combine(now99.Dir, "Blackthorn_Data", "selftest_new.txt")) && !File.Exists(Path.Combine(now99.Dir, "TEST BUILD - READ ME.txt"))
                         && !Directory.Exists(now99.Dir.TrimEnd('\\') + ".pg-update") && !Directory.Exists(now99.Dir.TrimEnd('\\') + ".pg-old"),
                         $"{swd.Elapsed.TotalSeconds:0} s; {s.LastToast}; rebuilt {dr?.Rebuilt}, removed {dr?.Removed}, unchanged {dr?.Unchanged}");
                    // Verify files: a damaged file is found and fixed, from a small download
                    var victim = new DirectoryInfo(Path.Combine(now99.Dir, "Blackthorn_Data")).GetFiles().Where(f => f.Length > 1_000_000).OrderBy(f => f.Length).First();
                    var goodSha = Sha(victim.FullName);
                    using (var fs = new FileStream(victim.FullName, FileMode.Open, FileAccess.Write)) { fs.Position = victim.Length / 3; fs.Write(new byte[70_000], 0, 70_000); }
                    var rep = await s.InstallPc(pc, repair: true);
                    Step("verify files: the damaged file is found and fixed from a small download", rep && Sha(victim.FullName) == goodSha && s.LastDelta?.Rebuilt == 1
                         && s.LastDelta.Downloaded > 0 && s.LastDelta.Downloaded < 2_000_000, $"{victim.Name}: {s.LastToast}");
                    var fine = await s.InstallPc(pc, repair: true);
                    Step("verify files: all fine, nothing downloaded", fine && s.LastDelta?.Rebuilt == 0 && s.LastDelta.Downloaded == 0 && s.LastToast.Contains("all fine"), s.LastToast);
                    Step("the update and Verify files left the player's own file alone", File.Exists(mine), mine);
                    // back to the real 1.0.12.0: it has no file list, so its installer does it (as every build did before 1.5)
                    await Admin(Set("releases", relNow));
                    await s.CheckMe();
                    var back = await s.InstallPc(pc, repair: true);
                    var now12 = PcGames.Detect(pc.Entry.Install);
                    Step("a build without a file list: its installer, as before (back to 1.0.12.0)", back && now12?.Version == "1.0.12.0" && File.Exists(Path.Combine(now12.Dir, "TEST BUILD - READ ME.txt"))
                         && !File.Exists(Path.Combine(now12.Dir, "Blackthorn_Data", "selftest_new.txt")), s.LastToast);
                    try { Directory.Delete(fake, true); Directory.Delete(outDelta, true); } catch (Exception) { }
                    try { File.Delete(mine); } catch (Exception) { }
                }

                // ---- the role is taken away: locked at the next check ----
                // Proves: removing the Tester role locks the build at the next check and refuses launch, download and tickets (and drops the saved ticket).
                await Admin(Set("identity", "member"));
                await s.CheckMe();
                w.OpenGame("blackthorn-pc");
                await Settle();
                Shot("17_pc_role_removed");
                Step("role removed -> locked again", s.Access() == AccessLevel.NotTester && Primary("blackthorn-pc") == "HOW TO APPLY", Primary("blackthorn-pc"));
                Step("role removed -> launch refused", !await s.PlayPc(pc), s.LastToast);
                Step("role removed -> download refused", !await s.InstallPc(pc), s.LastToast);
                Step("role removed -> no launch ticket, and the saved one is dropped", await s.TicketFor(pc) == null && s.Settings.Tickets.Obj("blackthorn-pc") == null, null);
                await Admin(Set("identity", "tester"));
                await s.CheckMe();

                // ---- Roblox: link the account connected to Discord, unlink, then Roblox's own sign-in ----
                // Proves both ways of linking a Roblox account, unlinking, and that the link lands in the bot's link store (the same one /link uses).
                var viaDiscord = await s.LinkViaDiscord();
                Step("link Roblox via the Discord connection", viaDiscord && s.Me.Obj("roblox").Str("name") == "DiscordConnectedRbx", s.LastToast);
                Step("unlink Roblox", await s.Unlink(ask: false) && s.Me.Obj("roblox") == null, s.LastToast);
                var viaRoblox = await s.LinkViaRoblox();
                Step("link Roblox with Roblox's own sign-in (OAuth + PKCE)", viaRoblox && s.Me.Obj("roblox").Str("id") == "5550001", s.LastToast);
                Step("the link landed in the bot's link store", (await BackendState()).Contains("\"5550001\""), null);

                // ---- the RNG Quest hub: your card, codes, leaderboards ----
                // Proves: the game's page can show the player's card picture, the live codes and the leaderboards from the bot.
                var card = await s.RngQuestCard();
                Step("RNG Quest hub: your card from the bot", card != null && card.PixelWidth == 1200, card == null ? s.CardProblem : $"{card.PixelWidth}x{card.PixelHeight}");
                w.OpenGame("rngquest", "you");
                await Settle(1500);
                Shot("20_rngquest_you");
                var codes = await s.RngQuestCodes();
                Step("RNG Quest hub: live codes", codes.Arr("codes").Count == 2, codes.Arr("codes").Count);

                // ---- live alerts: a world boss soon, an event starting, a new code ----
                // Proves: alerts fire at the right moment (using a fake clock, s.Clock), codes already seen don't alert, and nothing alerts twice.
                s.Settings.SeenCodes.Clear();
                s.Settings.CodesPrimed = false;
                s.AlertLog.Clear();
                await s.CheckAlerts(codesNow: true);
                Step("1.8 alerts: RNG Quest is paused, so no codes are fetched or alerted", s.Settings.SeenCodes.Count == 0 && !s.AlertLog.Any(a => a.Contains("code")),
                     string.Join(" | ", s.AlertLog));
                var nextBoss = s.Community.Boss.FirstOrDefault(b => b.At > DateTime.Now)?.At ?? CommunityInfo.BossFrom(DateTime.UtcNow, 1)[0].At;
                s.Clock = () => nextBoss.AddMinutes(-3);
                await s.CheckAlerts();
                Step("1.8 alerts: no world boss alert while RNG Quest is paused", !s.AlertLog.Any(a => a.Contains("world boss") || a.Contains("World boss")),
                     string.Join(" | ", s.AlertLog));
                var ev = s.Community.Events.FirstOrDefault();
                if (ev != null)
                {
                    s.Clock = () => ev.Start.AddMinutes(-4);
                    await s.CheckAlerts();
                    s.Clock = () => ev.Start.AddMinutes(1);
                    await s.CheckAlerts();
                    Step("alerts: a Discord event soon, then started", s.AlertLog.Any(a => a.StartsWith(ev.Name + " starts in")) && s.AlertLog.Any(a => a == ev.Name + " has started"), string.Join(" | ", s.AlertLog));
                }
                var before = s.AlertLog.Count;
                await s.CheckAlerts();
                Step("alerts: each alert only once", s.AlertLog.Count == before, s.AlertLog.Count);
                s.Clock = () => DateTime.Now;
                w.OpenGame("rngquest", "codes");
                await Settle(1200);
                Step("1.8 RNG Quest's page: asked for CODES while paused, it opens the overview", PageKey() == "rngquest" && (w.Current as GamePage)?.Tab == "overview",
                     (w.Current as GamePage)?.Tab);
                var boards = await s.RngQuestBoards();
                Step("RNG Quest hub: this week's and the season's boards", boards.Arr("week").Count > 0 && boards.Arr("season").Count > 0, boards.Arr("week").Count);
                w.OpenGame("rngquest", "boards");
                await Settle(1200);
                Shot("22_rngquest_boards");
                // ---- your profile: chat level, tester stats, the linked Roblox account, Blackthorn's save on this PC ----
                // Proves: the profile numbers from the bot are right, and the game's save file (a scratch copy written here, never the
                // player's real one: SavePath is swapped and put back) is read into chapters, records and achievements.
                await Admin(Set("profile_seed", Set("xp", 1000, "messages", 77)));
                var prof = await s.LoadProfile();
                var lvl = prof?.Obj("level");
                Step("profile: chat level and rank from the bot", lvl != null && lvl.Long("level") == 4 && lvl.Long("into") == 230 && lvl.Long("need") == 380
                     && lvl.Long("rank") == 2 && lvl.Long("messages") == 77, prof == null ? s.ProfileProblem : Json.Write(lvl));
                var tst = prof?.Obj("tester");
                Step("profile: tester stats (a report that got fixed is 3 points)", tst != null && tst.Bool("is_tester") && tst.Obj("month").Long("reports") >= 1
                     && tst.Obj("month").Long("fixed") == 1 && tst.Obj("month").Long("points") == tst.Obj("month").Long("reports") + 2 + tst.Obj("month").Long("feedback") && tst.Obj("month").Long("rank") == 1, tst == null ? null : Json.Write(tst));
                Step("profile: the linked Roblox account and launcher playtime", prof?.Obj("roblox")?.Str("id") == "5550001" && prof.Obj("playtime").Long("total") >= 42,
                     prof == null ? null : Json.Write(prof.Obj("playtime")));
                var realSave = BlackthornProgress.SavePath;
                BlackthornProgress.SavePath = Path.Combine(dir, "blackthorn_profile.json");
                File.WriteAllText(BlackthornProgress.SavePath, Json.Write(new Dictionary<string, object>
                {
                    ["reached"] = new[] { "chapter1", "chapter2" }, ["completed"] = new[] { "chapter1" }, ["achievements"] = new[] { "ch1_done", "side_a", "bed_twelve" },
                    ["achievedOn"] = new[] { "ch1_done=2026-12-07T21:04:11" }, ["playSeconds"] = 3725.5, ["catches"] = 2, ["finishes"] = 1, ["found"] = new[] { "a", "b", "c" },
                    ["best"] = new object[] { new Dictionary<string, object> { ["chapter"] = "chapter1", ["seconds"] = 243.3, ["catches"] = 0, ["completed"] = true } },
                }));
                var bp = BlackthornProgress.Read();
                Step("profile: Blackthorn's save and the 17 achievements (3 earned, 150 of 1000 G)", bp != null && BlackthornProgress.Achievements().Count == 17
                     && BlackthornProgress.MaxScore == 1000 && bp.Achieved.Count == 3 && bp.Score == 150 && bp.AchievedOn.ContainsKey("ch1_done") && bp.Found == 3
                     && bp.Best.ContainsKey("chapter1") && bp.Completed.Count == 1, bp == null ? "no save read" : $"{bp.Score} G, {bp.Achieved.Count} earned, found {bp.Found}");
                w.Navigate("settings");
                await Settle(900);
                var toProfile = Press("MY PROFILE");
                await Settle(2000);
                var shown = Texts(w);
                Step("profile page: opened from MY PROFILE, with the level, chapters and achievements", toProfile && w.Current?.Key == "profile" && shown.Contains("LEVEL 4")
                     && shown.Contains("The Arrival") && shown.Contains("Secret achievement") && shown.Contains("150 G") && shown.Contains("1h 02m") && shown.Contains("Best 4m 03s"),
                     $"{toProfile} {w.Current?.Key}");
                Shot("23_profile");
                if (FindScroll(w.Current) is System.Windows.Controls.ScrollViewer sv) { sv.ScrollToEnd(); await Settle(400); Shot("23b_profile_achievements"); sv.ScrollToHome(); }

                // 1.8: the STORY tab follows the same save: Chapter One (finished) can be read, Chapter Two (only reached) stays hidden
                w.OpenGame("blackthorn-roblox", "story");
                await Settle(800);
                Shot("23c_story");
                var storyText = Texts(w);
                Step("1.8 STORY tab: follows the save (Chapter One readable, Chapter Two hidden until finished)", storyText.Contains("The fire was a lie")
                     && storyText.Contains("Finish Chapter Two to read it here.") && !storyText.Contains("Nobody left."), null);

                // ---- 1.6: achievements on Discord, the bug reporter, the inbox, taskbar requests, controller mode ----
                // Proves: the save's achievements reach the bot; a bug report with a picture is filed and tracked; every
                // notification lands in the inbox (and quiet hours only hold back the pop-up); a taskbar task opens the right
                // page, also when handed over by a second start; the controller moves, presses, goes back and switches tabs.
                s.Settings.AchievementsSig = null;
                await s.SyncAchievements(force: true);
                var achBot = (await s.Api.Get("/launcher/profile")).Data?.Obj("achievements");
                Step("1.6 achievements: the save's 3 go to the bot (150 G)", achBot != null && achBot.Long("earned") == 3 && achBot.Long("gamerscore") == 150,
                     achBot == null ? "none" : $"{achBot.Long("earned")} earned, {achBot.Long("gamerscore")} G");
                Step("1.6 achievements: the sync says so in the inbox", s.InboxItems.Any(i => i.Kind == "achievement"), string.Join(" | ", s.InboxItems.Select(i => i.Title).Take(4)));
                await s.LoadAchievementRarity();
                Step("1.6 achievements: how rare each one is, from the bot", s.AchievementRarity != null && s.AchievementRarity.TryGetValue("ch1_done", out var chPct) && chPct > 0,
                     s.AchievementPlayers);

                BitmapSource Solid(int pw, int ph, byte shade)
                {
                    var px = new byte[pw * ph * 4];
                    for (var i = 0; i < px.Length; i += 4) { px[i] = shade; px[i + 1] = (byte)(i / 4 % 255); px[i + 2] = 40; px[i + 3] = 255; }
                    return BitmapSource.Create(pw, ph, 96, 96, PixelFormats.Bgra32, null, px, pw * 4);
                }
                var smallPic = BugPictures.From(Solid(800, 450, 90));
                var bigPic = BugPictures.From(Solid(3200, 1800, 160));
                Step("1.6 bug pictures: made into fresh JPEGs, big ones scaled to 2560 px", smallPic?.Jpeg?.Length > 0 && smallPic.Jpeg[0] == 0xFF && smallPic.Jpeg[1] == 0xD8
                     && smallPic.Width == 800 && bigPic?.Width == 2560 && bigPic.Height == 1440 && smallPic.Thumb != null,
                     $"{smallPic?.Width}x{smallPic?.Height}, {bigPic?.Width}x{bigPic?.Height}");
                var bugGame = s.Find("blackthorn-pc");
                Dialogs.BugReport(w, bugGame);
                await Settle(700);
                var formText = Texts(w);
                Step("1.6 bug report form: the game, the questions and the picture buttons", w.CardOpen && formText.IndexOf("Report a bug", StringComparison.OrdinalIgnoreCase) >= 0 && formText.Contains("PICTURE OF THE SCREEN")
                     && formText.Contains("the testers' bug channel"), w.CardOpen);
                Shot("25_bug_report");
                w.CloseCard();
                var draft = new BugDraft { Game = bugGame, Title = "Self-test: the Ward C door", What = "The door opens into the wall (the self-test's report).",
                                           Steps = "Walk into it.", Where = "Ward C", Version = "1.0.12.0", Platform = "PC" };
                draft.Pictures.Add(smallPic);
                var bugSent = await s.SendBug(draft);
                var bugState = await BackendState();
                Step("1.6 bug report: sent with its picture to the testers' channel", bugSent && bugState.Contains("Self-test: the Ward C door") && bugState.Contains("bug_1.jpg"), s.LastToast);
                await s.LoadMyBugs();
                Step("1.6 bug report: tracked, under your bug reports", s.MyBugs?.Any(b => b.Str("title") == "Self-test: the Ward C door" && b.Str("status") == "open") == true,
                     s.MyBugs?.Count);
                // 1.8: the testers' hub: the report is a known issue for every tester, marked as the player's own
                var knownIssues = await s.KnownIssues();
                Step("1.8 known issues: open reports for testers (the bot's /launcher/bugs/known)", knownIssues?.Arr("issues").Any(i => i.Str("title") == "Self-test: the Ward C door" && i.Bool("mine")) == true,
                     knownIssues == null ? "none" : $"{knownIssues.Long("count")} open");
                w.OpenGame("blackthorn-pc", "testing");
                await Settle(2200);
                Shot("25b_testing_hub");
                var hubText = Texts(w);
                Step("1.8 TESTING tab: what's new, the known issues (yours marked) and the tester board", PageKey() == "blackthorn-pc" && (w.Current as GamePage)?.Tab == "testing"
                     && hubText.Contains("Self-test: the Ward C door") && hubText.Contains("Yours") && hubText.Contains("points this month") && FindButton(w, "REPORT A BUG") != null,
                     (w.Current as GamePage)?.Tab);

                var notes = 0;
                Action<string, string> countNotes = (t, x) => notes++;
                s.Noted += countNotes;
                var wasNotes = s.Settings.Notifications;
                s.Settings.Notifications = true;
                s.Notify("Self-test note", "From the self-test.", "game:rngquest");
                Step("1.6 inbox: a note goes in the inbox and pops up", s.InboxItems.FirstOrDefault()?.Title == "Self-test note" && s.UnreadInbox > 0 && notes == 1, $"{s.UnreadInbox} unread, {notes} pop-ups");
                var hour = DateTime.Now.Hour;
                s.Settings.QuietHours = true; s.Settings.QuietFrom = hour; s.Settings.QuietTo = (hour + 1) % 24;
                s.Notify("Self-test quiet note", "Quiet hours.", "inbox");
                Step("1.6 inbox: quiet hours hold back the pop-up, not the inbox", s.QuietNow && notes == 1 && s.InboxItems.Any(i => i.Title == "Self-test quiet note"), $"{notes} pop-ups");
                s.Settings.QuietHours = false;
                s.Settings.Notifications = wasNotes;
                s.Noted -= countNotes;
                w.Navigate("inbox");
                await Settle(900);
                Step("1.6 inbox page: the notes, newest first, behind the bell", w.Current?.Key == "inbox" && Texts(w).Contains("Self-test quiet note") && Texts(w).Contains("unread"), w.Current?.Key);
                Shot("26_inbox");

                // the controller: A on a note opens what it's about (a clickable card, not a button)
                DependencyObject FindNamed(DependencyObject root, string name)
                {
                    for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
                    {
                        var c = VisualTreeHelper.GetChild(root, i);
                        if (System.Windows.Automation.AutomationProperties.GetName(c) == name) return c;
                        var r = FindNamed(c, name);
                        if (r != null) return r;
                    }
                    return null;
                }
                w.Pad.Press(Controller.Down);
                await Settle(300);
                Step("1.6 controller: the first press picks something on the page", w.Pad.Selected != null && w.Pad.Active, w.Pad.Selected?.GetType().Name);
                var firstPick = w.Pad.Selected;
                w.Pad.Press(Controller.Down);
                await Settle(300);
                Step("1.6 controller: down moves on", w.Pad.Selected != null && w.Pad.Selected != firstPick, w.Pad.Selected?.GetType().Name);
                Shot("27_controller_ring");
                if (FindNamed(w.Current, "Self-test note") is FrameworkElement noteRow) w.Pad.Select(noteRow);
                w.Pad.Press(Controller.A);
                await Settle(900);
                Step("1.6 controller: A on a note opens what it's about (RNG Quest's page)", PageKey() == "rngquest" && s.InboxItems.First(i => i.Title == "Self-test note").Read, PageKey());
                w.Pad.Press(Controller.B);
                await Settle(700);
                Step("1.6 controller: B goes back from a game to the library", w.Current?.Key == "library", w.Current?.Key);
                w.Pad.Press(Controller.RB);
                await Settle(700);
                var afterRb = w.Current?.Key;
                w.Pad.Press(Controller.LB);
                await Settle(700);
                Step("1.6 controller: RB and LB switch tabs", afterRb == "news" && w.Current?.Key == "library", $"{afterRb}, then {w.Current?.Key}");
                Dialogs.BugReport(w, bugGame);
                await Settle(500);
                w.Pad.Press(Controller.B);
                await Settle(300);
                Step("1.6 controller: B closes a card", !w.CardOpen, w.CardOpen);
                w.SetBigScreen(true);
                await Settle(900);
                var scaled = (w.Root.LayoutTransform as ScaleTransform)?.ScaleX ?? 1;
                Step("1.6 big screen: fills the screen, everything bigger", w.BigScreen && scaled >= 1, $"{scaled:0.00}x, {w.ActualWidth:0}x{w.ActualHeight:0}");
                Shot("28_big_screen");
                w.SetBigScreen(false);
                await Settle(600);
                Step("1.6 big screen: off again, back as it was", !w.BigScreen && w.Root.LayoutTransform == Transform.Identity, w.ActualWidth);
                {   // 1.8: the start-up screen, for its picture (with motion off it shows its finished look at once; it clears itself after about 2.7 s)
                    w.Splash();
                    await Settle(2000);
                    Shot("29_startup");
                    await Settle(1300);
                }

                // taskbar tasks and desktop shortcuts: "--open what", directly and handed over by a second start
                await w.OpenRequest("codes");
                await Settle(900);
                Step("1.8 taskbar: an old \"codes\" shortcut opens RNG Quest's page (no codes while it's paused)", PageKey() == "rngquest" && (w.Current as GamePage)?.Tab == "overview",
                     (w.Current as GamePage)?.Tab);
                PlayRequest.Put("open:inbox");
                w.TakePlayRequest();
                await Settle(900);
                Step("1.6 taskbar: a second start hands over \"open:inbox\"", w.Current?.Key == "inbox", w.Current?.Key);
                var ico = Shortcuts.IconFor(s.Find("rngquest"));
                var icoBytes = ico != null && File.Exists(ico) ? File.ReadAllBytes(ico) : new byte[0];
                Step("1.6 shortcuts: a game's icon made for its shortcut", icoBytes.Length > 22 && icoBytes[0] == 0 && icoBytes[2] == 1, ico);
                BlackthornProgress.SavePath = realSave;

                // ---- the Xbox test build (1.5, reworked in 1.7), on a pretend Dev Mode Xbox (the test bot's Device Portal) ----
                // Proves: the Xbox edition with its own button and Build tab; the setup guide, finding the Xbox and the step-by-step
                // check; install, play, stop and playtime (with the feedback form); a screenshot and the game's log for bug reports;
                // a new build downloaded ahead, then put on by itself; an older build put back; removing it; several Xboxes.
                var xboxAt = $"http://127.0.0.1:{new Uri(s.Api.Base).Port - 1}";
                await Api.Http.PostAsync(xboxAt + "/xbox/test/reset", new StringContent(""));
                var asked = new List<string>();
                var realAsk = s.AskYesNo;
                s.AskYesNo = q => { asked.Add(q); return true; };
                XboxFinder.SearchNetwork = false;   // (never the real network: only the pretend Xbox's address)
                XboxFinder.TestAddresses = new List<string> { xboxAt };
                string XboxPackage(string version, string tag, int seed)
                {
                    var xdir = Path.Combine(dir, "xbox_build", version);
                    Directory.CreateDirectory(xdir);
                    var rnd = new Random(seed);
                    var main = Path.Combine(xdir, $"Blackthorn_{version}_x64_Master.msix");
                    var dep = Path.Combine(xdir, "Microsoft.VCLibs.x64.14.00.appx");
                    var mb = new byte[2_000_000 + seed]; rnd.NextBytes(mb); File.WriteAllBytes(main, mb);
                    var db = new byte[200_000]; rnd.NextBytes(db); File.WriteAllBytes(dep, db);
                    return main;
                }
                Dictionary<string, object> XboxRelease(string version, string published, int seed)
                {
                    var main = XboxPackage(version, "blackthorn-xbox-v" + version, seed);
                    var dep = Path.Combine(Path.GetDirectoryName(main), "Microsoft.VCLibs.x64.14.00.appx");
                    return new Dictionary<string, object>
                    {
                        ["tag"] = "blackthorn-xbox-v" + version, ["name"] = $"Blackthorn {version} (Xbox test build)", ["notes"] = $"- Xbox build {version}", ["published"] = published,
                        ["assets"] = new object[]   // (the dependency listed first: the launcher still sends the main package first)
                        {
                            new Dictionary<string, object> { ["name"] = Path.GetFileName(dep), ["path"] = dep },
                            new Dictionary<string, object> { ["name"] = Path.GetFileName(main), ["path"] = main },
                        },
                    };
                }
                var x11 = XboxRelease("1.0.11.0", "2026-12-08T07:20:00Z", 3);
                await Admin(Set("releases", new List<object>(relNow) { x11 }.ToArray()));
                await s.RefreshAll();
                var xg = s.XboxGame;
                var btx = s.FindFamily("blackthorn");
                Step("Xbox: its own edition of Blackthorn (a third pill), with SET UP YOUR XBOX", xg?.Key == "blackthorn-xbox" && btx?.Editions.Count == 3 && btx.HasXbox
                     && s.ActionFor(xg).Kind == ActionKind.XboxSetUp, string.Join(", ", btx?.Editions.Select(e => e.Key) ?? new string[0]));
                w.OpenGame("blackthorn-xbox");
                await s.RefreshXbox(xg);
                await Settle(1500);
                Shot("25_xbox_edition");
                Step("Xbox: its page has the button, the latest build and its notes", Texts(w).Contains("SET UP YOUR XBOX") && Texts(w).Contains("XBOX TEST BUILD") && s.XboxLatest?.Version == "1.0.11.0"
                     && s.XboxLatest.Files.Count == 2 && s.XboxLatest.Files[0].Main, s.XboxLatest?.Version);
                Dialogs.XboxSetup(w, xg);
                await Settle(700);
                Shot("26_xbox_setup_guide");
                Step("Xbox setup guide: the four steps", w.CardOpen && Texts(w).Contains("Developer Mode") && Texts(w).Contains("Device Portal") && Texts(w).Contains("FIND MY XBOX"), null);
                w.CloseCard();
                var xFound = await XboxFinder.Look(XboxFinder.TestAddresses);
                var mdnsQ = XboxFinder.Query("_wdp._tcp.local");
                Step("Xbox: finding it (Device Portal answers at the address), and the network question is well formed", xFound.Any(f => f.Address == xboxAt)
                     && mdnsQ.Length == 33 && mdnsQ[5] == 1 && mdnsQ[12] == 4 && mdnsQ[mdnsQ.Length - 3] == 12, string.Join(", ", xFound.Select(f => f.Address)));
                var nowhere = await XboxFinder.Check("http://127.0.0.1:1", "selftest", "x", null);
                var wrongPw = await XboxFinder.Check(xboxAt, "selftest", "wrong-password", null);
                Step("Xbox check: says plainly when nothing answers, and when the password is wrong", nowhere.Count == 1 && !nowhere[0].Ok && nowhere[0].Text.Contains("Nothing answers")
                     && wrongPw.Any(x => x.Name == "Device Portal" && x.Ok) && wrongPw.Last().Name == "Sign in" && !wrongPw.Last().Ok && wrongPw.Last().Text.Contains("user name or password is wrong"),
                     string.Join(" | ", wrongPw.Select(x => x.Name + (x.Ok ? " ok" : " FAIL"))));
                var xGood = await s.ConnectXbox(xboxAt, "selftest", "xbox-pass", true, xg, "Living room");
                Step("Xbox: connects and remembers it by name (the password encrypted)", xGood == null && s.XboxSetUp && s.XboxLabel == "Living room" && s.XboxConsoles.Count == 1
                     && s.Settings.XboxPass != null && !s.Settings.XboxPass.Contains("xbox-pass") && s.XboxInstalled == null && s.ActionFor(xg).Kind == ActionKind.Install, xGood);
                await s.Do(xg);   // INSTALL ON XBOX
                var xState = Json.Parse(await Api.Http.GetStringAsync(xboxAt + "/xbox/test/state"));
                var xParts = xState.Arr("uploads").LastOrDefault()?.Arr("parts");
                Step("Xbox: INSTALL ON XBOX downloads it and sends the package and its dependency, main first", s.XboxInstalled?.Version == "1.0.11.0" && xParts?.Count == 2
                     && xParts[0].Str("filename") == "Blackthorn_1.0.11.0_x64_Master.msix" && xParts[1].Str("filename") == "Microsoft.VCLibs.x64.14.00.appx"
                     && s.ActionFor(xg).Kind == ActionKind.Play && s.InboxItems.Any(i => i.Title.Contains("is on your Xbox")), s.LastToast);
                w.OpenGame("blackthorn-xbox", "build");
                await Settle(1500);
                Shot("27_xbox_build_tab");
                var xShown = Texts(w);
                Step("Xbox: its Build tab shows the Xbox, PLAY ON XBOX and every Xbox build", xShown.Contains("Living room") && xShown.Contains("PLAY ON XBOX") && xShown.Contains("on your Xbox")
                     && s.XboxBuilds?.Count == 1, s.XboxBuilds?.Count);
                await s.Do(xg);   // PLAY ON XBOX
                xState = Json.Parse(await Api.Http.GetStringAsync(xboxAt + "/xbox/test/state"));
                Step("Xbox: PLAY ON XBOX starts it, and the launcher sees it running", xState.Arr("launched").Any(l => l.Str("appid") == "Blackthorn_selftest01!App") && xState.Bool("running")
                     && s.XboxRunning && s.ActionFor(xg).Kind == ActionKind.Running, s.LastToast);
                s.PretendXboxSession(15);
                var feedbackShown = false;
                Action<Game, string> onFeedback = (fg, fv) => feedbackShown = fv == "1.0.11.0-Xbox";
                s.FeedbackWanted += onFeedback;
                await Admin(Set("reset_feedback", true));
                await s.StopOnXbox(xg);
                await Settle(1500);
                s.FeedbackWanted -= onFeedback;
                if (w.CardOpen) { Shot("28_xbox_feedback"); w.CloseCard(); }
                xState = Json.Parse(await Api.Http.GetStringAsync(xboxAt + "/xbox/test/state"));
                var playState = await BackendState();
                Step("Xbox: stopping it ends the session: playtime as 1.0.11.0-Xbox, then the Xbox feedback form", xState.Long("stopped") == 1 && !s.XboxRunning
                     && playState.Contains("1.0.11.0-Xbox") && feedbackShown, $"stopped {xState.Long("stopped")}, feedback {feedbackShown}");
                // 1.7.1: a real console turned starting and stopping down (403). Its CSRF token comes URL-encoded in the cookie
                // and has to go back decoded; the upload waits for a token with nothing encoded in it.
                Step("Xbox: the token goes back decoded (nothing turned down), and the upload's token reads the same either way",
                     xState.Long("csrf_rejects") == 0 && xState.Arr("uploads").LastOrDefault()?.Bool("plain_token") == true,
                     $"{xState.Long("csrf_rejects")} turned down");
                var xShot = await s.XboxScreenshot();
                var xLog = await s.XboxLog(xg);
                Step("Xbox: a picture of its screen, and the game's log with the user name taken out", xShot?.Width == 1920 && xShot.Jpeg[0] == 0xFF
                     && xLog != null && xLog.Contains("Ward C door opened") && !xLog.Contains(Environment.UserName + "\\x"), $"{xShot?.Width}, {xLog?.Length}");
                var xDraft = new BugDraft { Game = xg, Title = "Self-test: on the Xbox", What = "Something odd on the Xbox (the self-test's report).", Version = "1.0.11.0", Platform = "Xbox", WithLog = true };
                xDraft.Pictures.Add(xShot);
                var xBugSent = await s.SendBug(xDraft);
                var xBugState = await BackendState();
                Step("Xbox: a bug report with the Xbox's picture and log", xBugSent && xBugState.Contains("Self-test: on the Xbox") && xBugState.Contains("Player_1.0.11.0.log"), s.LastToast);
                Dialogs.BugReport(w, xg);
                await Settle(600);
                Step("Xbox: the bug form offers PICTURE FROM MY XBOX and the Xbox's log", Texts(w).Contains("PICTURE FROM MY XBOX") && Texts(w).Contains("log from your Xbox"), null);
                w.CloseCard();
                // a new build: downloaded ahead, then on by itself
                var x12 = XboxRelease("1.0.12.0", "2026-12-09T09:00:00Z", 7);
                await Admin(Set("releases", new List<object>(relNow) { x11, x12 }.ToArray()));
                s.XboxAheadInTest = true;
                s.Settings.XboxAutoUpdate = false;
                await s.RefreshXbox(xg);
                for (var i = 0; i < 300 && s.XboxJob != null; i++) await Task.Delay(100);
                Step("Xbox: a new build downloads ahead, ready to send", s.XboxLatest?.Version == "1.0.12.0" && s.XboxBuilds?.Count == 2 && s.XboxReady == "1.0.12.0"
                     && s.ActionFor(xg).Kind == ActionKind.Update && s.StatusOf(xg, out _).Contains("ready"), $"{s.XboxReady}, {s.StatusOf(xg, out _)}");
                var uploadsBefore = Json.Parse(await Api.Http.GetStringAsync(xboxAt + "/xbox/test/state")).Arr("uploads").Count;
                s.Settings.XboxAutoUpdate = true;
                await s.XboxAutoUpdateNow();
                xState = Json.Parse(await Api.Http.GetStringAsync(xboxAt + "/xbox/test/state"));
                Step("Xbox: Update my Xbox by itself puts it on (no download needed: it was ahead)", s.XboxInstalled?.Version == "1.0.12.0" && xState.Arr("uploads").Count == uploadsBefore + 1
                     && s.InboxItems.Any(i => i.Text != null && i.Text.StartsWith("Updated by itself")), s.XboxInstalled?.Version);
                s.Settings.XboxAutoUpdate = false;
                s.XboxAheadInTest = false;
                // the build it replaced stays listed for a while (listed first): the new one is shown and started
                var staleListed = xState.Str("stale");
                var staleStart = await s.StartOnXbox(xg);
                xState = Json.Parse(await Api.Http.GetStringAsync(xboxAt + "/xbox/test/state"));
                Step("Xbox: the replaced build is still listed for a while: the new one is shown and started", staleListed?.Contains("1.0.11.0") == true && staleStart
                     && s.XboxInstalled?.Version == "1.0.12.0" && xState.Arr("launched").LastOrDefault()?.Str("package")?.Contains("_1.0.12.0_") == true && xState.Bool("running"),
                     $"{staleListed}, {s.LastToast}");
                await s.StopOnXbox(xg);
                asked.Clear();
                var putBack = await s.InstallOnXbox(xg, "1.0.11.0");
                xState = Json.Parse(await Api.Http.GetStringAsync(xboxAt + "/xbox/test/state"));
                Step("Xbox: putting an older build back asks first (saves), removes the newer one, installs the older", putBack && asked.Any(q => q.Contains("deletes")) && s.XboxInstalled?.Version == "1.0.11.0"
                     && (xState.Get("removed") as System.Collections.IEnumerable)?.Cast<object>().Count() == 1, string.Join(" | ", asked));
                // consoles differ: one that wants the token exactly as its cookie has it, the app id alone, and only a forced stop
                async Task XboxMode(string json) => await Api.Http.PostAsync(xboxAt + "/xbox/test/mode", new StringContent(json, Encoding.UTF8, "application/json"));
                await XboxMode("{\"token\":\"raw\",\"launch\":\"appid_only\",\"stop\":\"forced\"}");
                var oddStart = await s.StartOnXbox(xg);
                var oddStop = await s.StopOnXbox(xg);
                xState = Json.Parse(await Api.Http.GetStringAsync(xboxAt + "/xbox/test/state"));
                Step("Xbox: a console that wants the token as-is, the app id alone and a forced stop: it still starts and stops", oddStart && oddStop
                     && xState.Arr("launched").LastOrDefault()?.Str("package") == "" && xState.Long("forced") == 1 && !xState.Bool("running") && !s.XboxRunning,
                     $"start {oddStart}, stop {oddStop}: {s.LastToast}");
                await XboxMode("{\"launch\":\"never\"}");
                var noStart = await s.StartOnXbox(xg);
                Step("Xbox: when it won't start from the PC at all, it says so and how to start it on the TV", !noStart && s.LastToast?.Contains("Dev Home") == true && !s.XboxRunning, s.LastToast);
                await XboxMode("{\"launch\":\"signin\"}");
                var noProfile = await s.StartOnXbox(xg);
                Step("Xbox: with no profile signed in on the Xbox (0x8004090A), it says to sign in there", !noProfile && s.LastToast?.Contains("profile signed in") == true
                     && !s.LastToast.Contains("ErrorCode"), s.LastToast);
                await XboxMode("{}");
                var removed = await s.UninstallFromXbox(xg);
                Step("Xbox: REMOVE FROM XBOX takes it off (after asking)", removed && s.XboxInstalled == null && s.ActionFor(xg).Kind == ActionKind.Install && asked.Count == 2, s.LastToast);
                // a second Xbox (the same pretend one at another address), switching, forgetting
                var xAt2 = xboxAt.Replace("127.0.0.1", "localhost");
                var second = await s.ConnectXbox(xAt2, "selftest", "xbox-pass", true, xg, "Bedroom");
                Step("Xbox: a second Xbox is added and becomes the one in use", second == null && s.XboxConsoles.Count == 2 && s.XboxLabel == "Bedroom", second);
                s.SwitchXbox(xboxAt);
                await Settle(800);
                Step("Xbox: switching back to the first one", s.XboxLabel == "Living room" && s.Settings.XboxHost == xboxAt && s.XboxPassword == "xbox-pass", s.XboxLabel);
                w.Navigate("settings");
                await Settle(1200);
                Step("Settings: the Xbox section (download ahead, update by itself, your Xboxes)", Texts(w).Contains("Update my Xbox by itself") && Texts(w).Contains("YOUR XBOXES") && Texts(w).Contains("2 Xboxes"), null);
                s.ForgetXbox(xAt2);
                s.ForgetXbox();
                Step("Xbox: forgetting both clears everything", !s.XboxSetUp && s.XboxConsoles.Count == 0 && s.Settings.XboxHost == null && s.Settings.XboxPass == null, null);
                s.AskYesNo = realAsk;
                XboxFinder.SearchNetwork = true;
                XboxFinder.TestAddresses = new List<string>();
                await Admin(Set("releases", relNow));
                await s.RefreshAll();
                w.Navigate("settings");
                await Settle(1500);
                Shot("18_settings_signed_in");

                // ---- news from a card, the launcher's own update ----
                // Proves: opening news from a card clears the badge, and a launcher release in the repo is noticed as an update.
                w.Navigate("news", s.News.FirstOrDefault(n => n.Kind == "build")?.Id);
                await Settle(1200);
                Shot("19_news_tester");
                Step("news badge cleared once read", s.UnreadNews == 0, s.UnreadNews);
                var withLauncher = new List<object>(rel) { new Dictionary<string, object>(r0) { ["tag"] = "launcher-v9.9.9", ["name"] = "Launcher 9.9.9" } };
                await Admin(Set("releases", withLauncher.ToArray()));
                var upd = await SelfUpdate.Check(s.Api);
                Step("launcher update found in the repo", upd?.Version == "9.9.9", upd?.Version);
                await Admin(Set("releases", rel));

                // ---- the session runs out on the bot: signed out ----
                // Proves: an expired session signs the player out cleanly and the profile page then asks them to sign in.
                await Admin(Set("expire_sessions", true));
                await s.CheckMe();
                Step("expired session -> signed out", s.Api.Token == null && s.Access() == AccessLevel.SignedOut, s.LastToast);
                w.Navigate("profile");
                await Settle(900);
                Step("profile page signed out: asks them to sign in", Texts(w).Contains("Sign in with Discord"), null);
                Shot("24_profile_signed_out");
            }
            catch (Exception e)
            {
                Step("self-test crashed", false, e.ToString());
            }
            // Finish: count failures, write the report, and return the exit code.
            var failed = Steps.Count(x => !(bool)x["ok"]);
            File.WriteAllText(Path.Combine(dir, "report.json"), Json.Write(new Dictionary<string, object>
            {
                ["passed"] = Steps.Count - failed, ["failed"] = failed, ["steps"] = Steps, ["when"] = DateTime.Now.ToString("s"),
            }));
            return failed == 0 ? 0 : 1;
        }
    }
}
