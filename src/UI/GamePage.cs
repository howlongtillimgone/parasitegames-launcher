using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using ParasiteGames.Launcher.Core;

// GamePage.cs: the page for one game (one page object, reused for every game: GameKey says which). Layout, top to bottom:
//   row 0  a "LIBRARY" back link
//   row 1  empty space (the game's art shows through from the backdrop)
//   row 2  the main block: edition pills, tags, big title, tagline, stats, the buttons and a download bar
//   row 3  the tabs (OVERVIEW, GALLERY, NEWS, BUILD; RNG Quest also has YOU, CODES, LEADERBOARDS)
//   row 4  a fixed-height card with the selected tab's content
// A game can have several editions (Blackthorn: Roblox preview and PC test build); the pills switch between them.
namespace ParasiteGames.Launcher.UI
{
    /// <summary>One game: big, over its own art, with its button, and tabs for the overview, pictures, news and (PC) the build.</summary>
    public class GamePage : Page
    {
        /// <summary>The key of the edition being shown (a catalog entry). Set through <see cref="Open"/>.</summary>
        public string GameKey;

        /// <summary>The selected tab: "overview", "gallery", "news", "build", or (RNG Quest) "you", "codes", "boards".</summary>
        public string Tab = "overview";

        // The download bar on the main block; null when this game has no download or install running.
        Border bar;
        TextBlock barLeft, barRight;

        /// <param name="shell">The window that shows the page.</param>
        public GamePage(MainWindow shell) : base(shell)
        {
            S.XboxChanged += () => { if (Shell.Current == this && G?.Entry.IsXbox == true) { Refresh(); Progress(); } };
            S.XboxSetUpWanted += g => Dialogs.XboxSetup(Shell, g);
        }

        /// <inheritdoc/>
        public override string Key => "game";
        Game G => S.Find(GameKey);                 // the edition showing (Blackthorn: the Roblox preview or the PC test build)
        GameFamily F => S.FamilyOf(G);              // the game, with all its editions

        /// <summary>The shown edition's own art.</summary>
        public override ImageSource BackdropImage => G?.Hero;

        /// <summary>Light, so the art is easy to see.</summary>
        public override double Darkness => 0.2;

        /// <summary>RNG Quest gets the gold look, every other game the horror look.</summary>
        public override string Theme => F?.Key == "rngquest" ? "gold" : "horror";

        /// <summary>Each game's own music.</summary>
        public override string Music => F?.Key == "rngquest" ? "rngquest" : "blackthorn";

        /// <summary>The catalog's gameplay loop for this game, if it has one (https only: the backdrop plays it muted).</summary>
        public override Uri Video => G?.Entry.Video != null && G.Entry.Video.StartsWith("https://") ? new Uri(G.Entry.Video) : null;

        // Common state, plus the game, the tab, how many news items are about it and how many pictures can be shown.
        // (The download bar and the Xbox card are not in here: they update themselves without a redraw.)
        protected override string Signature() => AccessSig + "|" + GameKey + "|" + Tab + "|" + S.News.Count(About) + "|" + Pictures().Count
            + (G?.Entry.IsXbox == true ? $"|{S.XboxSetUp}|{S.XboxLabel}|{S.XboxInstalled?.Version}|{S.XboxRunning}|{S.XboxJobKind}|{S.XboxJobVersion}|{S.XboxProblem}|{S.XboxLatest?.Version}|{S.XboxReady}|{S.XboxChecking}|{S.XboxBuilds?.Count}|{S.XboxConsoles.Count}" : "");

        /// <summary>Points the page at a game (and tab) before it is shown.</summary>
        /// <param name="key">The catalog key of the game or edition.</param>
        /// <param name="tab">The tab to open on.</param>
        public void Open(string key, string tab = "overview")
        {
            GameKey = key;
            Tab = tab;
            // The BUILD tab only exists on the PC edition: if asked for from another edition, jump to the PC one (when the player may use it).
            if (Tab == "build" && G != null && !G.Entry.IsPc && !G.Entry.IsXbox && PcEdition() is Game pc) GameKey = pc.Key;
            // Remember this edition as the one the game's cards and buttons start on next time.
            if (G != null) S.ChooseEdition(G);
        }

        /// <summary>Show another edition of the same game: its art, button and details (the tabs stay, if it has them).</summary>
        void ShowEdition(Game e)
        {
            GameKey = e.Key;
            S.ChooseEdition(e);
            // Keep the tab if the new edition has it, else fall back to the overview.
            if (!TabsFor(e).Any(t => t.Item1 == Tab)) Tab = "overview";
            Refresh(true);
            // The Discord "what I'm doing" status names the game being looked at.
            Shell.RefreshPresence();
        }

        /// <summary>The PC edition a tester can manage (its BUILD tab), if the game has one.</summary>
        Game PcEdition() => F?.Editions.FirstOrDefault(x => x.Entry.IsPc && S.HasAccess(x));

        /// <summary>News about any edition of the game.</summary>
        bool About(NewsItem n) => F != null && (n.Game == F.Key || F.Editions.Any(x => n.IsAbout(x.Entry)));

        /// <summary>Every edition's pictures the member may see, the one showing first.</summary>
        List<GalleryItem> Pictures() => F == null ? new List<GalleryItem>()
            : F.Editions.OrderBy(x => x == G ? 0 : 1).Where(x => S.HasAccess(x)).SelectMany(x => x.Gallery).ToList();

        /// <summary>Pictures kept for testers (shown as one locked tile).</summary>
        int LockedPictures() => F?.Editions.Where(x => !S.HasAccess(x)).Sum(x => x.Gallery.Count) ?? 0;

        protected override void Build(bool entering)
        {
            var g = G;
            if (g == null) return;
            Shell.ShowBackdrop(this);
            Margin = new Thickness(56, 10, 56, 24);
            // Rows: back link | flexible gap | main block | tabs | tab card. The gap (star row) pushes the rest to the bottom
            // so the art above stays clear. RowDefinitions survive a redraw, so reset them.
            RowDefinitions.Clear();
            foreach (var h in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto, GridLength.Auto })
                RowDefinitions.Add(new RowDefinition { Height = h });

            var back = Ui.Btn("LinkButton", Ui.IconText("", "LIBRARY", 13), () => Shell.Navigate("library"));
            back.HorizontalAlignment = HorizontalAlignment.Left;
            back.FontFamily = Ui.Oswald;
            back.FontSize = 14;
            Children.Add(back);

            var main = Main(g);
            SetRow(main, 2);
            Children.Add(main);
            if (entering) Ui.Enter(main);

            // The tab strip. A tab click redraws the page (forced: the signature knows the tab, but this is immediate).
            var tabs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-14, 18, 0, 0), Height = 44 };
            foreach (var (k, label) in TabsFor(g))
            {
                var b = Ui.Btn("NavButton", label, () =>
                {
                    Tab = k;
                    if (k == "build" && !G.Entry.IsPc && !G.Entry.IsXbox && PcEdition() is Game pc) ShowEdition(pc);   // the build tab is the PC edition's (or the Xbox one's own)
                    else Refresh(true);
                });
                b.Tag = Tab == k ? "on" : null;
                tabs.Children.Add(b);
            }
            SetRow(tabs, 3);
            Children.Add(tabs);
            // The tab's content in a fixed 200 px card, so the main block above doesn't move when the tab changes.
            // Long content scrolls inside. (Right padding is smaller to leave room for the scroll bar.)
            var content = TabContent(g);
            var card = Ui.Card(content, new Thickness(20, 16, 12, 16), "#C4110D0D");
            card.Height = 200;
            SetRow(card, 4);
            Children.Add(card);
            if (entering) Ui.Enter(card, 120);
        }

        // The tabs for an edition, as (key, label). RNG Quest adds its own three; BUILD shows only if the player can manage a PC edition.
        IEnumerable<(string, string)> TabsFor(Game g)
        {
            yield return ("overview", "OVERVIEW");
            if (g.Key == "rngquest")
            {
                yield return ("you", "YOU");
                yield return ("codes", "CODES");
                yield return ("boards", "LEADERBOARDS");
            }
            var pics = Pictures().Count;
            yield return ("gallery", pics > 0 ? $"GALLERY  {pics}" : "GALLERY");
            yield return ("news", "NEWS");
            if (g.Entry.IsXbox ? S.HasAccess(g) : PcEdition() != null) yield return ("build", "BUILD");
        }

        // The main block, bottom-aligned over the art: edition pills (if several), tags, the title, tagline, stats, then the
        // buttons (the big action, a second one, "more"), the download bar while a job runs, and a line of help text.
        FrameworkElement Main(Game g)
        {
            var e = g.Entry;
            var sp = new StackPanel { MaxWidth = 860, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom };
            // a: what the big button does now. inst: the installed PC build (if any). b: the newest build from the bot.
            var a = S.ActionFor(g);
            var inst = e.IsPc ? PcGames.Detect(e.Install) : null;
            S.Builds.TryGetValue(g.Key, out var b);
            var access = S.Access();
            var many = F?.Many == true;
            if (many) sp.Children.Add(Ui.EditionPills(S, F, g, ShowEdition).M(0, 0, 0, 18));
            // Tags: where it plays (left out when the pills already say), players now, and the player's access to a testers-only edition.
            sp.Children.Add(Ui.Row(8,
                many || e.IsXbox ? null : Ui.Chip(e.IsRoblox ? "" : "", e.IsRoblox ? "Roblox" + (e.Subtitle != null && e.Subtitle != "Roblox" ? " · " + e.Subtitle : "") : "Windows · " + (e.Subtitle ?? "PC"), "#CFC6BE"),
                e.IsRoblox && (g.Roblox?.Playing ?? 0) > 0 ? Ui.Chip("", $"{g.Roblox.Playing:N0} playing now", Ui.Green) : null,
                e.TestersOnly ? (S.HasAccess(g) ? Ui.Chip("", access == AccessLevel.TesterOffline ? "Tester · offline" : "Tester access", Ui.Gold)
                                                : Ui.Chip("", "Testers only", "#E05A50")) : null).M(0, 0, 0, 12));
            var title = Ui.Heading(g.Name, 78);
            title.Effect = Ui.Shadow(30, 0.85);
            title.Margin = new Thickness(-3, 0, 0, -2);
            sp.Children.Add(title);
            if (!string.IsNullOrEmpty(e.Tagline)) sp.Children.Add(Ui.T(e.Tagline, 18, "#DDD3CA", Ui.Elite, wrap: true));

            // Stats: Roblox's numbers, or for a PC build installed / latest / size / release date (the latest ones only for testers).
            var stats = new WrapPanel { Margin = new Thickness(0, 20, 0, 0) };
            if (e.IsRoblox && g.Roblox != null)
            {
                stats.Children.Add(Ui.Stat(Ui.Compact(g.Roblox.Visits), "Visits"));
                if (g.Roblox.LikePercent >= 0) stats.Children.Add(Ui.Stat($"{g.Roblox.LikePercent:0}%", "Likes"));
                stats.Children.Add(Ui.Stat(Ui.Compact(g.Roblox.Favorites), "Favourites"));
                if (g.Roblox.MaxPlayers > 0) stats.Children.Add(Ui.Stat(g.Roblox.MaxPlayers.ToString(), "Per server"));
                if (g.Roblox.Updated > DateTime.MinValue) stats.Children.Add(Ui.Stat(Ui.Ago(g.Roblox.Updated.ToLocalTime()), "Updated"));
            }
            else if (e.IsXbox && S.HasAccess(g))
            {
                if (S.XboxInstalled != null) stats.Children.Add(Ui.Stat(S.XboxInstalled.Version, "On your Xbox"));
                if (S.XboxLatest != null)
                {
                    stats.Children.Add(Ui.Stat(S.XboxLatest.Version, "Latest"));
                    stats.Children.Add(Ui.Stat(PcGames.Size(S.XboxLatest.Size), "Download"));
                    if (DateTime.TryParse(S.XboxLatest.Published, null, DateTimeStyles.RoundtripKind, out var xpub)) stats.Children.Add(Ui.Stat(Ui.Ago(xpub.ToLocalTime()), "Released"));
                }
            }
            else if (e.IsPc)
            {
                if (inst != null) stats.Children.Add(Ui.Stat(inst.Version, "Installed"));
                if (b != null && S.HasAccess(g))
                {
                    stats.Children.Add(Ui.Stat(b.Version, "Latest"));
                    stats.Children.Add(Ui.Stat(PcGames.Size(b.Size), "Download"));
                    if (DateTime.TryParse(b.Published, null, DateTimeStyles.RoundtripKind, out var pub)) stats.Children.Add(Ui.Stat(Ui.Ago(pub.ToLocalTime()), "Released"));
                }
            }
            if (stats.Children.Count > 0) sp.Children.Add(stats);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 24, 0, 0) };
            buttons.Children.Add(Ui.ActionButton(a, e.Accent, async () => await S.Do(g)));
            var second = Secondary(g, a, inst);
            if (second != null) buttons.Children.Add(second.M(12));
            var more = Ui.Btn("GhostButton", Ui.Glyph("", 16), () => { }, "More");
            // (The "..." button opens a menu under itself. It is wired with Click below because the menu needs the button as its anchor.)
            more.Width = 58;
            more.Padding = new Thickness(0);
            more.Click += (o, x) => More(g, more);
            System.Windows.Automation.AutomationProperties.SetName(more, "More");
            buttons.Children.Add(more.M(12));
            sp.Children.Add(buttons);

            // A download or install is running for this game: two labels (left: stage and percent, right: sizes, speed, time
            // left) over a 580 px bar. Progress() fills them in (called once now, then by the shell as the download moves).
            if (S.JobGame == g.Key || e.IsXbox && S.XboxJob != null)
            {
                bar = new Border { Height = 5, CornerRadius = new CornerRadius(2.5), Background = Ui.B(e.Accent), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
                barLeft = Ui.T("Starting…", 12.5);
                barRight = Ui.T("", 12, Ui.Soft);
                var labels = new DockPanel { Margin = new Thickness(0, 18, 0, 7), Width = 580, HorizontalAlignment = HorizontalAlignment.Left };
                DockPanel.SetDock(barRight, Dock.Right);
                labels.Children.Add(barRight);
                labels.Children.Add(barLeft);
                sp.Children.Add(labels);
                sp.Children.Add(new Grid { Width = 580, HorizontalAlignment = HorizontalAlignment.Left, Children = { new Border { Height = 5, CornerRadius = new CornerRadius(2.5), Background = Ui.B("#2A2020") }, bar } });
                Progress();
            }
            else bar = null;
            var status = StatusLine(g, a, inst, b);
            if (!string.IsNullOrEmpty(status)) sp.Children.Add(Ui.T(status, 13.5, Ui.Soft, wrap: true).M(0, 14, 0, 0));
            return sp;
        }

        // The ghost button beside the big one. What is useful depends on the state: the Roblox page; playing the installed
        // build while an update waits; "check again" / "how to apply" when the player isn't a tester yet. Null for none.
        Button Secondary(Game g, GameAction a, Installed inst)
        {
            if (g.Entry.IsXbox && S.HasAccess(g))
            {
                if (a.Kind == ActionKind.Update && S.XboxInstalled != null) return Ui.Btn("GhostButton", $"PLAY {S.XboxInstalled.Version}", async () => await S.StartOnXbox(g));
                if (a.Kind == ActionKind.Running) return Ui.Btn("GhostButton", "STOP", async () => await S.StopOnXbox(g));
                if (a.Kind == ActionKind.XboxSetUp) return Ui.Btn("GhostButton", "WHAT YOU NEED", () => S.OpenUrl("https://home.parasitegames.studio/help/#xbox-dev-mode"));
                if (a.Kind == ActionKind.XboxCheck) return Ui.Btn("GhostButton", "XBOX SETTINGS", () => Dialogs.XboxSetup(Shell, g));
            }
            if (g.Entry.IsRoblox) return Ui.Btn("GhostButton", "ROBLOX PAGE", () => S.OpenUrl($"https://www.roblox.com/games/{g.Entry.Place}"));
            if (a.Kind == ActionKind.Update && inst != null) return Ui.Btn("GhostButton", $"PLAY {inst.Version}", async () => await S.PlayPc(g));
            if (a.Kind == ActionKind.Apply || a.Kind == ActionKind.Join || a.Kind == ActionKind.Offline)
                return Ui.Btn("GhostButton", "CHECK AGAIN", async () =>
                {
                    await S.CheckMe();
                    S.Toast(S.Access() == AccessLevel.Tester ? "You're a tester now. Welcome!" : S.Online ? "No tester role yet." : "Can't reach ParasiteGames right now.");
                });
            if (a.Kind == ActionKind.SignIn) return Ui.Btn("GhostButton", "HOW TO APPLY", () => S.OpenUrl(S.Invite));
            return null;
        }

        // The grey sentence under the buttons: what Play will do, or why the button says what it says (sign in, apply, offline...).
        string StatusLine(Game g, GameAction a, Installed inst, BuildInfo b)
        {
            if (g.Entry.IsXbox && S.HasAccess(g))
                switch (a.Kind)
                {
                    case ActionKind.XboxSetUp: return "Install it on your own Xbox in Developer Mode, from this PC, over your home network. The guide takes you through it.";
                    case ActionKind.XboxCheck: return S.XboxProblem;
                    case ActionKind.Busy: return null;
                    case ActionKind.Install: return S.XboxLatest == null ? "No Xbox build is out yet." : $"{g.Name} {S.XboxLatest.Version} · {PcGames.Size(S.XboxLatest.Size)}: downloaded here, then sent to {S.XboxLabel}.";
                    case ActionKind.Update: return S.XboxReady == S.XboxLatest?.Version ? $"{S.XboxLatest?.Version} is downloaded: updating just sends it to {S.XboxLabel}." : $"{S.XboxLatest?.Version} is out ({PcGames.Size(S.XboxLatest?.Size ?? 0)}).";
                    case ActionKind.Running: return $"Playing on {S.XboxLabel}.";
                    case ActionKind.Play: return $"On {S.XboxLabel}, up to date. Play starts it on the Xbox: pick up your controller.";
                }
            if (g.Entry.IsRoblox) return RobloxInfo.PlayerInstalled() ? "Play opens the game straight in the Roblox player." : "Play opens the game's page on roblox.com (install Roblox to jump straight in).";
            switch (a.Kind)
            {
                case ActionKind.SignIn: return "Sign in with Discord: the launcher checks your Blackthorn Tester role for you.";
                case ActionKind.Join: return "You're not in the ParasiteGames Discord server yet.";
                case ActionKind.Apply: return inst != null ? "Your installed build stays on this PC, but the launcher only starts it for testers." : $"For the {S.Me.Str("tester_role", "Blackthorn Tester")} role. Apply in #{S.ApplyChannel}.";
                case ActionKind.Offline: return $"Can't reach ParasiteGames to check your role. Testers can play for {S.Settings.OfflineHours:0} hours after the last check.";
                case ActionKind.Running: return $"{g.Name} is running.";
                case ActionKind.Busy: return null;
                case ActionKind.Install:
                    return !S.Online ? "Can't reach ParasiteGames: installing needs it." : b == null ? (S.BuildProblems.TryGetValue(g.Key, out var p) ? p : "Checking for the latest build…")
                        : $"{g.Name} {b.Version} · {PcGames.Size(b.Size)}. It installs just for you (no admin needed).";
                case ActionKind.Update:
                    if (S.Downloaded(g) != null) return $"{b?.Version} is downloaded and checked: Update installs it in seconds. Your saves are kept.";
                    if (S.BgGame == g.Key) return $"{b?.Version} is downloading in the background ({PcGames.Size(b?.Size ?? 0)}). Your saves are kept.";
                    return $"{b?.Version} is out ({PcGames.Size(b?.Size ?? 0)}). Your saves are kept.";
                default:
                    if (S.Access() == AccessLevel.TesterOffline)
                        return $"Offline: you can play for {Math.Max(0, (S.Settings.LastCheck + S.Settings.OfflineHours * 3600 - DateTimeOffset.UtcNow.ToUnixTimeSeconds()) / 3600.0):0.#} more hours without checking in.";
                    return b == null ? "" : $"You have the latest build ({inst?.Version}).";
            }
        }

        // Builds the content of the selected tab (anything unknown falls back to the overview).
        FrameworkElement TabContent(Game g)
        {
            switch (Tab)
            {
                case "gallery": return Gallery(g);
                case "news": return News(g);
                case "build": return g.Entry.IsXbox ? XboxBuildTab(g) : BuildTab(g);
                case "you": return RngYou();
                case "codes": return RngCodes();
                case "boards": return RngBoards();
                default: return Overview(g);
            }
        }

        // Wraps tab content in a vertical scroll viewer (the card is a fixed height).
        FrameworkElement Scroll(UIElement el) => new ScrollViewer { Content = el, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 8, 0) };

        // OVERVIEW: Roblox's own description for a Roblox game; for a PC build, the release notes of the newest build,
        // or (for players without access) a short explanation of the closed test and how to apply.
        FrameworkElement Overview(Game g)
        {
            var e = g.Entry;
            if (e.IsRoblox)
            {
                var about = g.Roblox?.Description ?? "Couldn't load the game's details from Roblox yet.";
                var sp = new StackPanel();
                sp.Children.Add(Ui.Label(g.Roblox?.Creator != null ? $"About · by {g.Roblox.Creator}" + (g.Roblox.Genre != null && g.Roblox.Genre != "All" ? $" · {g.Roblox.Genre}" : "") : "About", Ui.Dim).M(0, 0, 0, 8));
                sp.Children.Add(Ui.Rich(about, 13.5, "#C9C0B9", 21));
                return Scroll(sp);
            }
            if (!S.HasAccess(g))
            {
                var sp = new StackPanel();
                sp.Children.Add(Ui.Label("Closed test").M(0, 0, 0, 8));
                sp.Children.Add(Ui.Rich($"**{g.Name}'s PC test** is for members of the ParasiteGames Discord with the **{S.Me.Str("tester_role", "Blackthorn Tester")}** role. " +
                                        $"Apply in **#{S.ApplyChannel}** (the Blackthorn tester button). Once you're approved, the build unlocks here by itself.\n\n" +
                                        "Test builds are confidential: please don't share them or post footage outside the server.", 13.5, "#C9C0B9", 21));
                var links = Ui.Row(10, Ui.Btn("SmallButton", "OPEN #" + S.ApplyChannel.ToUpperInvariant(), () => S.OpenUrl(S.ApplyUrl)),
                                       Ui.Btn("SmallButton", "JOIN THE SERVER", () => S.OpenUrl(S.Invite)));
                sp.Children.Add(links.M(0, 14));
                return Scroll(sp);
            }
            if (e.IsXbox)
            {
                var xb = S.XboxLatest;
                var xbox = new StackPanel();
                xbox.Children.Add(Ui.Label(xb != null ? $"What's new in Xbox {xb.Version}" : "Release notes").M(0, 0, 0, 8));
                xbox.Children.Add(Ui.Rich(string.IsNullOrWhiteSpace(xb?.Notes) ? (xb != null ? "No notes for this build." : S.XboxChecking ? "Checking for the latest Xbox build…" : "No Xbox build is out yet.") : xb.Notes,
                                          13.5, "#C9C0B9", 21));
                return Scroll(xbox);
            }
            S.Builds.TryGetValue(g.Key, out var b);
            var box = new StackPanel();
            box.Children.Add(Ui.Label(b != null ? $"What's new in {b.Version}" : "Release notes").M(0, 0, 0, 8));
            box.Children.Add(Ui.Rich(string.IsNullOrWhiteSpace(b?.Notes) ? (b != null ? "No notes for this build." : S.BuildProblems.TryGetValue(g.Key, out var why) ? why : "Checking for the latest build…") : b.Notes,
                                     13.5, "#C9C0B9", 21));
            return Scroll(box);
        }

        // GALLERY: one scrolling row of 262 x 147 tiles. Pictures open in the viewer (only the stills are paged through);
        // a video tile opens its link in the browser. Thumbnails load in the background. Pictures the player may not see
        // (the test build's, for non-testers) become one "N more" tile at the end.
        FrameworkElement Gallery(Game g)
        {
            var pics = Pictures();
            var locked = LockedPictures();
            if (pics.Count == 0)
                return Ui.T(locked > 0 ? "Pictures of the test build are for testers." : "No pictures yet.", 14, Ui.Soft);
            var stills = pics.Where(z => !z.IsVideo).ToList();
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            for (var i = 0; i < pics.Count; i++)
            {
                var it = pics[i];
                var k = i;   // copy for the lambdas below
                var tile = new Grid { Width = 262, Height = 147, Margin = new Thickness(0, 0, 14, 0), Cursor = Cursors.Hand, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(1, 1) };
                tile.Clip = new RectangleGeometry(new Rect(0, 0, 262, 147), 8, 8);
                var pic = new Border { Background = Ui.B("#1A1414") };
                tile.Children.Add(pic);
                Load(pic, it.Thumb, it.NeedsSession);
                if (it.IsVideo)
                {
                    tile.Children.Add(new Border { Background = Ui.B("#66000000") });
                    tile.Children.Add(new Border
                    {
                        Width = 58, Height = 58, CornerRadius = new CornerRadius(29), Background = Ui.B("#E0BA1C18"),
                        Child = Ui.Glyph("", 22, "#FFFFFF").M(4, 0), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    });
                }
                if (!string.IsNullOrEmpty(it.Caption))
                    tile.Children.Add(new Border
                    {
                        VerticalAlignment = VerticalAlignment.Bottom, Background = Ui.B("#C0000000"), Padding = new Thickness(10, 5, 10, 6),
                        Child = Ui.T(it.Caption, 12, Ui.Text),
                    });
                // Hover grows the tile a little; handlers belong to the tile and go with it when the page redraws.
                tile.MouseEnter += (s, x) => Ui.Grow(tile, 1.04);
                tile.MouseLeave += (s, x) => Ui.Grow(tile, 1);
                tile.MouseLeftButtonUp += (s, x) =>
                {
                    if (it.IsVideo) S.OpenUrl(it.Link);
                    else Shell.ShowLightbox(stills, stills.IndexOf(it));
                };
                System.Windows.Automation.AutomationProperties.SetName(tile, it.IsVideo ? "Video: " + it.Caption : "Picture " + (k + 1));
                row.Children.Add(tile);
            }
            if (locked > 0)
            {   // the test build's pictures, for testers: say they're there
                var test = F.Editions.First(x => !S.HasAccess(x));
                row.Children.Add(new Border
                {
                    Width = 262, Height = 147, CornerRadius = new CornerRadius(8), Background = Ui.B("#A0110D0D"), BorderBrush = Ui.B("#3A2E2E"), BorderThickness = new Thickness(1),
                    Child = Ui.Stack(Ui.Glyph("", 20, Ui.Soft).M(0, 0, 0, 10), Ui.T($"{locked} more from the {test.Entry.Edition}", 14, Ui.Text, Ui.Oswald),
                                     Ui.T("For testers", 12, Ui.Dim)).M(20, 34, 20, 0),
                });
            }
            return new ScrollViewer { Content = row, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalAlignment = VerticalAlignment.Center };
        }

        // Loads a gallery thumbnail (about 540 px wide, cached) into a tile. session = the picture is served by the bot and
        // needs the player's sign-in (the test build's pictures). async void: nobody waits; a failure leaves the tile dark.
        async void Load(Border into, string url, bool session)
        {
            var img = await Images.Get(url, 540, session ? S.Api.Token : null);
            if (img != null) into.Background = new ImageBrush(img) { Stretch = Stretch.UniformToFill };
        }

        // NEWS: the twelve newest items about this game (any edition), one short row each; a click opens the item on the News page.
        FrameworkElement News(Game g)
        {
            var items = S.News.Where(About).Take(12).ToList();
            if (items.Count == 0) return Ui.T("No news for this game yet.", 14, Ui.Soft);
            var sp = new StackPanel();
            foreach (var n in items)
            {
                var row = new StackPanel { Margin = new Thickness(0, 0, 0, 14), Cursor = Cursors.Hand, Background = Brushes.Transparent };
                row.Children.Add(Ui.T($"{n.KindLabel} · {Ui.Ago(n.Date)}", 11, Ui.Dim, Ui.Oswald));
                row.Children.Add(Ui.T(HomePage.Title(n.Title), 16, Ui.Text, Ui.Oswald));
                var body = HomePage.Clean(n.Body).Replace("\n", "  ");
                row.Children.Add(Ui.T(body.Length > 220 ? body.Substring(0, 220) + "…" : body, 12.5, Ui.Soft));
                row.MouseLeftButtonUp += (s, x) => Shell.Navigate("news", n.Id);
                sp.Children.Add(row);
            }
            return Scroll(sp);
        }

        // BUILD (PC edition, testers): a two-column key/value list (installed, latest, folder, saves...), the maintenance
        // buttons (verify files, open folder, uninstall, feedback, terms), the list of every build, and the Xbox card.
        FrameworkElement BuildTab(Game g)
        {
            var inst = PcGames.Detect(g.Entry.Install);
            S.Builds.TryGetValue(g.Key, out var b);
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            var rows = new List<(string, string)>
            {
                ("Installed", inst != null ? inst.DisplayVersion : "Not installed"),
                ("Latest", b != null ? $"{b.Version} ({PcGames.Size(b.Size)})" : "-"),
                ("Folder", inst?.Dir ?? (S.Settings.GamesFolder ?? "The installer's own (your user's Programs folder)")),
                ("Saves", @"%USERPROFILE%\AppData\LocalLow\Blackthorn (kept when you update or uninstall)"),
            };
            // Play time through the launcher (from the bot): inserted as the 2nd row, and a Channel row after it for nightly players.
            var played = S.MyPlaytime.Obj("builds");
            if (played != null && S.MyPlaytime.Long("total") > 0)
                rows.Insert(1, ("You've played", (inst != null && played.Long(inst.Version) > 0 ? $"{LauncherState.Duration(played.Long(inst.Version))} of {inst.Version} · " : "")
                                                 + $"{LauncherState.Duration(S.MyPlaytime.Long("total"))} in all, {S.MyPlaytime.Long("sessions")} sessions"));
            if (S.Settings.Nightly && S.NightlyAllowed) rows.Insert(2, ("Channel", "Nightly: you get pre-release builds first"));
            for (var i = 0; i < rows.Count; i++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var k = Ui.Label(rows[i].Item1);
                k.Margin = new Thickness(0, 3, 0, 7);
                var v = Ui.T(rows[i].Item2, 13.5, Ui.Text);
                Grid.SetRow(k, i); Grid.SetRow(v, i); Grid.SetColumn(v, 1);
                grid.Children.Add(k); grid.Children.Add(v);
            }
            var buttons = Ui.Row(10,
                inst != null && S.JobGame == null && S.Access() == AccessLevel.Tester ? Ui.Btn("SmallButton", "VERIFY FILES", async () => await S.InstallPc(g, repair: true), "Checks every file of the game and fixes the damaged or missing ones") : null,
                inst != null ? Ui.Btn("SmallButton", "OPEN FOLDER", () => Process.Start("explorer.exe", $"\"{inst.Dir}\"")) : null,
                inst != null && S.JobGame == null ? Ui.Btn("SmallButton", "UNINSTALL", async () => await S.UninstallPc(g)) : null,
                inst != null ? Ui.Btn("SmallButton", "GIVE FEEDBACK", () => Dialogs.Feedback(Shell, g, inst.Version)) : null,
                !string.IsNullOrEmpty(g.Entry.Terms) ? Ui.Btn("SmallButton", "TEST-BUILD TERMS", () => Shell.ShowTerms(g.Entry, readOnly: true)) : null);
            // "Every build": shows "Loading..." at once; LoadVersions replaces that line (child 1) when the list arrives.
            var versions = new StackPanel { Margin = new Thickness(0, 18, 0, 0) };
            versions.Children.Add(Ui.Label("Every build").M(0, 0, 0, 8));
            versions.Children.Add(Ui.T("Loading…", 12.5, Ui.Dim));
            LoadVersions(g, inst, versions);
            var xboxHint = g.Entry.Xbox != null && S.XboxGame is Game xg && S.HasAccess(xg)
                ? Ui.Row(8, Ui.Glyph("\uE990", 12, "#7BD08F"), Ui.T("There's an Xbox test build too:", 12.5, Ui.Soft).M(0, 2), Ui.Btn("LinkButton", "the Xbox test build", () => ShowEdition(xg))).M(0, 18) : null;
            return Scroll(Ui.Stack(grid, buttons.M(0, 8), versions, xboxHint));
        }

        /// <summary>
        /// The Xbox edition's BUILD tab (1.7): the Xbox the game goes on (status, play/stop/restart, remove, check, switch,
        /// set up), and every Xbox build, with a button to put any of them on the Xbox (an older one asks first: going back
        /// removes the game, and its saves on the Xbox, first).
        /// </summary>
        FrameworkElement XboxBuildTab(Game g)
        {
            var sp = new StackPanel();
            sp.Children.Add(Ui.Row(8, Ui.Glyph("", 13, "#7BD08F"), Ui.Label("Your Xbox · Developer Mode")));
            if (!S.XboxSetUp)
            {
                sp.Children.Add(Ui.T("Install the Xbox test build on your own Xbox in Developer Mode, straight from here, over your home network. " +
                                     "The guide takes you through it: Developer Mode, Device Portal, and finding your Xbox.", 13.5, Ui.Soft, wrap: true).M(0, 8, 0, 12));
                var set = Ui.Btn("SmallButton", "SET UP YOUR XBOX", () => Dialogs.XboxSetup(Shell, g));
                set.HorizontalAlignment = HorizontalAlignment.Left;
                sp.Children.Add(set);
            }
            else
            {
                var inst = S.XboxInstalled;
                var status = S.XboxProblem ?? (S.XboxRunning ? $"{g.Name} {inst?.Version} is running" : inst != null ? $"{g.Name} {inst.Version} is on it" + (S.XboxNewer ? " · an update is out" : " · up to date")
                                                : S.XboxChecking ? "Checking your Xbox…" : $"{g.Name} isn't on it yet");
                sp.Children.Add(Ui.T(S.XboxLabel, 20, Ui.Text, Ui.Oswald).M(0, 10, 0, 0));
                sp.Children.Add(Ui.T($"{S.Settings.XboxHost} · {status}", 12.5, S.XboxProblem != null ? "#FF8A80" : S.XboxRunning ? Ui.Green : Ui.Soft, wrap: true).M(0, 2, 0, 12));
                var row = new WrapPanel();
                void Add(UIElement b) { if (b is FrameworkElement fe) fe.Margin = new Thickness(0, 0, 8, 8); row.Children.Add(b); }
                if (inst != null && S.XboxJob == null || inst != null && S.XboxJobKind == "ahead")
                {
                    if (S.XboxRunning)
                    {
                        Add(Ui.Btn("SmallButton", "STOP", async () => await S.StopOnXbox(g)));
                        Add(Ui.Btn("SmallButton", "RESTART", async () => await S.RestartOnXbox(g)));
                    }
                    else Add(Ui.Btn("SmallButton", "PLAY ON XBOX", async () => await S.StartOnXbox(g)));
                    Add(Ui.Btn("SmallButton", "GIVE FEEDBACK", () => Dialogs.Feedback(Shell, g, inst.Version + "-Xbox")));
                    Add(Ui.Btn("SmallButton", "REMOVE FROM XBOX", async () => await S.UninstallFromXbox(g)));
                }
                Add(Ui.Btn("SmallButton", "CHECK AGAIN", async () => await S.RefreshXbox(g)));
                if (S.XboxConsoles.Count > 1)
                {
                    var sw = Ui.Btn("SmallButton", "SWITCH XBOX", null);
                    sw.Click += (o, x) =>
                    {
                        var cm = new ContextMenu { PlacementTarget = sw, Placement = PlacementMode.Bottom };
                        foreach (var c in S.XboxConsoles)
                        {
                            var host = c.Str("host");
                            var mi = new MenuItem { Header = (string.IsNullOrEmpty(c.Str("name")) ? host : $"{c.Str("name")} · {host}") + (host == S.Settings.XboxHost ? "  (current)" : "") };
                            mi.Click += (a, b) => S.SwitchXbox(host);
                            cm.Items.Add(mi);
                        }
                        cm.IsOpen = true;
                    };
                    Add(sw);
                }
                Add(Ui.Btn("SmallButton", "XBOX SETTINGS", () => Dialogs.XboxSetup(Shell, g)));
                sp.Children.Add(row);
                if (inst != null)
                    sp.Children.Add(Ui.T($"First time on this Xbox: in Dev Home, select {g.Name}, then View details, and set App type to Game so it gets the console's full power.",
                                         11.5, Ui.Dim, wrap: true).M(0, 2, 0, 0));
            }
            var played = S.MyPlaytime.Obj("builds");
            var xboxMinutes = played?.Where(kv => kv.Key.EndsWith("-Xbox")).Sum(kv => Convert.ToInt64(kv.Value ?? 0)) ?? 0;
            if (xboxMinutes > 0) sp.Children.Add(Ui.T($"You've played {LauncherState.Duration(xboxMinutes)} on Xbox.", 12.5, Ui.Soft).M(0, 10, 0, 0));

            // every Xbox build
            var versions = new StackPanel { Margin = new Thickness(0, 22, 0, 0) };
            versions.Children.Add(Ui.Label("Every Xbox build").M(0, 0, 0, 8));
            var list = S.XboxBuilds ?? (S.XboxLatest != null ? new List<Dictionary<string, object>> { new Dictionary<string, object> { ["version"] = S.XboxLatest.Version, ["published"] = S.XboxLatest.Published, ["size"] = S.XboxLatest.Size } } : null);
            if (list == null || list.Count == 0) versions.Children.Add(Ui.T(S.XboxChecking ? "Loading…" : "No Xbox build is out yet.", 12.5, Ui.Dim));
            foreach (var b in (list ?? new List<Dictionary<string, object>>()).Take(12))
            {
                var v = b.Str("version");
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
                var mine = S.XboxInstalled?.Version == v;
                var older = S.XboxInstalled != null && PcGames.CompareVersions(v, S.XboxInstalled.Version) < 0;
                UIElement act = mine ? Ui.T("on your Xbox", 12, Ui.Green).M(0, 4)
                    : !S.XboxSetUp || S.XboxJob != null && S.XboxJobKind == "install" ? (UIElement)Ui.T(S.XboxJobVersion == v ? "installing…" : "", 12, Ui.Dim).M(0, 4)
                    : Ui.Btn("LinkButton", older ? "Put this one back" : S.XboxInstalled == null ? "Install this build" : "Update to this build", async () => await S.InstallOnXbox(g, v));
                DockPanel.SetDock(act, Dock.Right);
                row.Children.Add(act);
                DateTime.TryParse(b.Str("published"), null, DateTimeStyles.RoundtripKind, out var when);
                row.Children.Add(Ui.Row(10, Ui.T(v, 14, Ui.Text, Ui.Oswald), b.Bool("nightly") ? Ui.Chip(null, "Nightly", Ui.Gold) : null,
                                        S.XboxReady == v && !mine ? Ui.Chip(null, "Downloaded", Ui.Green) : null,
                                        Ui.T($"{(when > DateTime.MinValue ? Ui.Ago(when.ToLocalTime()) : "")} · {PcGames.Size(b.Long("size"))}", 12, Ui.Dim).M(0, 3)));
                versions.Children.Add(row);
            }
            if (S.XboxBuilds == null && S.XboxLatest != null)
                versions.Children.Add(Ui.T("Older builds show here once the bot lists them.", 11.5, Ui.Dim).M(0, 4));
            var terms = !string.IsNullOrEmpty(g.Entry.Terms) ? Ui.Btn("SmallButton", "TEST-BUILD TERMS", () => Shell.ShowTerms(g.Entry, readOnly: true)) : null;
            return Scroll(Ui.Stack(Ui.Card(sp), versions, terms?.M(0, 16)));
        }

        /// <summary>The game's builds: go back to an older one, or try a nightly (pre-releases, for the nightly role).</summary>
        /// <param name="inst">The installed build, to mark it and to word the buttons ("Go back" vs "Install").</param>
        /// <param name="into">The "Every build" panel: child 1 is the "Loading..." line this replaces.</param>
        async void LoadVersions(Game g, Installed inst, StackPanel into)
        {
            var list = await S.ListBuilds(g);
            into.Children.RemoveAt(1);
            if (list == null) { into.Children.Add(Ui.T("Can't load the list of builds right now.", 12.5, Ui.Dim)); return; }
            foreach (var b in list.Take(12))
            {
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
                var mine = inst != null && inst.Version == b.Version;
                var act = mine ? (UIElement)Ui.T("installed", 12, Ui.Green).M(0, 4)
                    : Ui.Btn("LinkButton", PcGames.CompareVersions(b.Version, inst?.Version ?? "0") < 0 ? "Go back to this build" : "Install this build", async () =>
                    {
                        if (S.AskYesNo($"Install {g.Name} {b.Version}{(b.Nightly ? " (nightly)" : "")}? Your saves are kept, but an older build may not read saves from a newer one."))
                            await S.InstallPc(g, version: b.Version);
                    });
                DockPanel.SetDock(act, Dock.Right);
                row.Children.Add(act);
                DateTime.TryParse(b.Published, null, DateTimeStyles.RoundtripKind, out var when);
                row.Children.Add(Ui.Row(10, Ui.T(b.Version, 14, Ui.Text, Ui.Oswald), b.Nightly ? Ui.Chip(null, "Nightly", Ui.Gold) : null,
                                        Ui.T($"{(when > DateTime.MinValue ? Ui.Ago(when.ToLocalTime()) : "")} · {PcGames.Size(b.Size)}", 12, Ui.Dim).M(0, 3)));
                into.Children.Add(row);
            }
        }

        // ---- RNG Quest: you, codes, leaderboards (from the bot, which reads the game's own saves and boards) ----

        // YOU: the player's RNG Quest card picture (needs a linked Roblox account) with their name and two buttons.
        FrameworkElement RngYou()
        {
            var linked = S.Me.Obj("roblox");
            if (S.Api.Token == null || linked == null)
            {
                var sp = Ui.Stack(Ui.Label("Your RNG Quest card"),
                    Ui.T(S.Api.Token == null ? "Sign in with Discord and link your Roblox account to see your level, clan and best weapons here."
                                             : "Link your Roblox account (top right, your account) to see your level, clan and best weapons here.", 13.5, Ui.Soft, wrap: true).M(0, 8));
                return sp;
            }
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            var pic = new Border { Width = 312, Height = 164, CornerRadius = new CornerRadius(6), Background = Ui.B("#1A1414"), Cursor = Cursors.Hand };
            var side = Ui.Stack(Ui.Label("Your RNG Quest card"), Ui.T($"{linked.Str("display")} (@{linked.Str("name")})", 18, "#FFFFFF", Ui.Oswald).M(0, 6),
                                Ui.T("Level, clan and best weapons, from your RNG Quest save. The same card as /card in Discord.", 12.5, Ui.Soft, wrap: true).M(0, 4),
                                Ui.Row(8, Ui.Btn("SmallButton", "REFRESH", () => LoadCard(pic, side: null, fresh: true)),
                                       Ui.Btn("SmallButton", "ROBLOX PROFILE", () => S.OpenUrl($"https://www.roblox.com/users/{linked.Str("id")}/profile"))).M(0, 12));
            side.Margin = new Thickness(22, 0, 0, 0);
            Grid.SetColumn(side, 1);
            grid.Children.Add(pic);
            grid.Children.Add(side);
            LoadCard(pic, side, false);
            return grid;
        }

        // Fetches the card picture into the box (fresh = skip the cache). The "side" panel isn't used.
        async void LoadCard(Border pic, StackPanel side, bool fresh)
        {
            var img = await S.RngQuestCard(fresh);
            if (img != null)
            {
                pic.Background = new ImageBrush(img) { Stretch = Stretch.Uniform };
                pic.Tag = img;   // (the newest card: REFRESH CARD loads into the same box, so the click is hooked up only once)
                if (pic.Uid != "card-click")
                {
                    pic.Uid = "card-click";
                    pic.MouseLeftButtonUp += (s, e) => { if (pic.Tag is ImageSource shown) Shell.ShowLightbox(new List<GalleryItem> { new GalleryItem { Full = null, Caption = "Your RNG Quest card" } }, 0, shown); };
                }
            }
            else pic.Child = Ui.T(S.CardProblem ?? "No card yet.", 12.5, Ui.Soft, wrap: true).M(14, 14, 14, 0);
        }

        // CODES: the working RNG Quest codes. Shows "Loading..." at once; LoadCodes fills the panel when the bot answers.
        FrameworkElement RngCodes()
        {
            var sp = new StackPanel();
            sp.Children.Add(Ui.T("Loading…", 13, Ui.Dim));
            LoadCodes(sp);
            return Scroll(sp);
        }

        // One row per code: a COPY button on the right, the code in a gold box, its reward, who can use it and when it ends.
        async void LoadCodes(StackPanel sp)
        {
            var d = await S.RngQuestCodes();
            sp.Children.Clear();
            if (d == null) { sp.Children.Add(Ui.T("Can't load the codes right now.", 13.5, Ui.Soft)); return; }
            var codes = d.Arr("codes");
            sp.Children.Add(Ui.T(d.Str("how"), 12.5, Ui.Soft, wrap: true).M(0, 0, 0, 12));
            if (codes.Count == 0) sp.Children.Add(Ui.T("No codes right now: they're posted in #codes on the server.", 13.5, Ui.Soft));
            foreach (var c in codes)
            {
                var code = c.Str("code");
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
                var copy = Ui.Btn("SmallButton", "COPY", () => { try { Clipboard.SetText(code); S.Toast($"{code} copied. Paste it in RNG Quest: GIFTS → CODES."); } catch (Exception) { } });
                DockPanel.SetDock(copy, Dock.Right);
                row.Children.Add(copy);
                var exp = c.Long("expires") > 0 ? " · " + Ui.In(DateTimeOffset.FromUnixTimeSeconds(c.Long("expires")).LocalDateTime).Replace("in ", "ends in ") : "";
                row.Children.Add(Ui.Row(14, new Border
                {
                    Background = Ui.B("#2A1F08"), BorderBrush = Ui.B("#6A5414"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(10, 4, 10, 5), Child = Ui.T(code, 15, Ui.Gold, new FontFamily("Consolas"), bold: true),
                }, Ui.Stack(Ui.T(c.Str("reward"), 13.5, Ui.Text), Ui.T((c.Bool("new_only") ? "New players (first 7 days)" : "Everyone") + exp, 11.5, Ui.Dim))));
                sp.Children.Add(row);
            }
        }

        // LEADERBOARDS: the same loading pattern as the codes; scrolls both ways because the boards sit side by side.
        FrameworkElement RngBoards()
        {
            var host = new StackPanel();
            host.Children.Add(Ui.T("Loading…", 13, Ui.Dim));
            LoadBoards(host);
            return new ScrollViewer { Content = host, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
        }

        // Two groups ("this week" and the season / all time), each a row of board columns with the top ten. The player's own
        // row (matched by their linked Roblox name) is highlighted.
        async void LoadBoards(StackPanel host)
        {
            var d = await S.RngQuestBoards();
            host.Children.Clear();
            if (d == null) { host.Children.Add(Ui.T("Can't load the leaderboards right now.", 13.5, Ui.Soft)); return; }
            var myName = S.Me.Obj("roblox").Str("name");
            foreach (var (key, label) in new[] { ("week", "This week"), ("season", d.Long("season_id") > 1 ? $"Season {d.Long("season_id")}" : "All time") })
            {
                host.Children.Add(Ui.Label(label + (key == "week" && d.Long("resets") > 0 ? " · resets " + Ui.In(DateTimeOffset.FromUnixTimeSeconds(d.Long("resets")).LocalDateTime) : ""), Ui.Soft).M(0, 0, 0, 8));
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 16) };
                foreach (var b in d.Arr(key))
                {
                    var col = new StackPanel { Width = 220, Margin = new Thickness(0, 0, 18, 0) };
                    col.Children.Add(Ui.T(b.Str("name"), 15, Ui.Gold, Ui.Oswald));
                    var i = 0;
                    foreach (var r in b.Arr("rows").Take(10))
                    {
                        var me = myName != null && string.Equals(r.Str("name"), myName, StringComparison.OrdinalIgnoreCase);
                        var line = new DockPanel { Margin = new Thickness(0, 2, 0, 0) };
                        var v = Ui.T(r.Str("value"), 12.5, me ? Ui.Gold : Ui.Soft);
                        DockPanel.SetDock(v, Dock.Right);
                        line.Children.Add(v);
                        line.Children.Add(Ui.T($"{++i}. {r.Str("name")}" + (r.Str("member") != null ? $" ({r.Str("member")})" : ""), 12.5, me ? "#FFFFFF" : Ui.Text, bold: me));
                        col.Children.Add(line);
                    }
                    row.Children.Add(col);
                }
                host.Children.Add(row);
            }
        }

        // The "..." menu under the buttons: links for a Roblox game; for an installed PC build, repair / open folder / uninstall
        // (only when no job is running, and repair only for testers); always the Discord invite.
        void More(Game g, FrameworkElement at)
        {
            var e = g.Entry;
            var cm = new ContextMenu { PlacementTarget = at, Placement = PlacementMode.Bottom };
            void Add(string text, Action act)
            {
                var mi = new MenuItem { Header = text };
                mi.Click += (s, x) => act();
                cm.Items.Add(mi);
            }
            if (e.IsRoblox)
            {
                Add("Open the game's page", () => S.OpenUrl($"https://www.roblox.com/games/{e.Place}"));
                Add("Copy the game's link", () => { try { Clipboard.SetText($"https://www.roblox.com/games/{e.Place}"); S.Toast("Link copied."); } catch (Exception) { S.Toast("Couldn't copy the link."); } });
            }
            else
            {
                var inst = PcGames.Detect(e.Install);
                if (inst != null && S.JobGame == null && S.Access() == AccessLevel.Tester) Add("Verify and repair the files", async () => await S.InstallPc(g, repair: true));
                if (inst != null) Add("Open the game's folder", () => Process.Start("explorer.exe", $"\"{inst.Dir}\""));
                if (inst != null && S.JobGame == null) Add("Uninstall", async () => await S.UninstallPc(g));
            }
            if (e.IsRoblox || e.IsXbox && S.XboxInstalled != null || e.IsPc && PcGames.Detect(e.Install) != null)
                Add("Add a desktop shortcut", () =>
                {
                    try { Shortcuts.AddToDesktop(g); S.Toast($"{g.Name} is on your desktop: it opens through the launcher."); }
                    catch (Exception x) { Log.Error("desktop shortcut", x); S.Toast("Couldn't make the shortcut: " + x.Message); }
                });
            Add("Report a bug", () => Dialogs.BugReport(Shell, g));
            Add("Open the ParasiteGames Discord", () => S.OpenUrl(S.Invite));
            cm.IsOpen = true;
        }

        /// <summary>Moves the download bar and its two labels (percent, sizes, speed, time left) without redrawing the page.</summary>
        public override void Progress()
        {
            var p = G?.Entry.IsXbox == true ? S.XboxProgress : S.JobProgress;
            if (bar == null || p == null) return;
            var f = p.Total > 0 ? Math.Min(1, (double)p.Done / p.Total) : 0;
            // 580 px is the track's width. The install stage has no real percentage, so it shows a full bar.
            bar.Width = 580 * (p.Stage == "install" ? 1 : f);
            switch (p.Stage)
            {
                case "download":
                    barLeft.Text = $"Downloading · {f * 100:0}%";
                    var left = p.BytesPerSecond > 0 ? TimeSpan.FromSeconds((p.Total - p.Done) / p.BytesPerSecond) : TimeSpan.Zero;
                    barRight.Text = $"{PcGames.Size(p.Done)} of {PcGames.Size(p.Total)}" + (p.BytesPerSecond > 0 ? $" · {PcGames.Size((long)p.BytesPerSecond)}/s · {(left.TotalMinutes >= 1 ? $"{(int)left.TotalMinutes} min" : $"{Math.Max(1, (int)left.TotalSeconds)} s")} left" : "");
                    break;
                case "verify": barLeft.Text = $"Checking the download · {f * 100:0}%"; barRight.Text = ""; break;
                case "install": barLeft.Text = "Installing…"; barRight.Text = ""; break;
                case "upload": barLeft.Text = $"Sending it to {S.XboxLabel} · {f * 100:0}%"; barRight.Text = $"{PcGames.Size(p.Done)} of {PcGames.Size(p.Total)}"; break;
                case "xbox": bar.Width = 580; barLeft.Text = "Your Xbox is installing it…"; barRight.Text = ""; break;
                case "remove": bar.Width = 580; barLeft.Text = "Removing the other build from your Xbox first…"; barRight.Text = ""; break;
            }
            if (G?.Entry.IsXbox == true && S.XboxJobKind == "ahead" && p.Stage == "download") barLeft.Text = $"Downloading {S.XboxJobVersion} ahead · {f * 100:0}%";
        }
    }
}
