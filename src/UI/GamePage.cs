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

        /// <summary>The selected tab: "overview", "gallery", "news", "build", (RNG Quest) "you", "codes", "boards", or (Blackthorn, 1.8)
        /// "features", "chapters", "music", "faq".</summary>
        public string Tab = "overview";

        // The download bar on the main block; null when this game has no download or install running.
        Grid bar;
        TextBlock barLeft, barRight;

        /// <param name="shell">The window that shows the page.</param>
        public GamePage(MainWindow shell) : base(shell)
        {
            S.XboxChanged += () => { if (Shell.Current == this && G?.Entry.IsXbox == true) { Refresh(); Progress(); } };
            // The soundtrack's play buttons follow what's playing (a track ends, or another starts).
            Sound.ListenChanged += () => { if (Shell.Current == this && Tab == "music") Refresh(true); };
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

        /// <summary>Smoke and veins on Blackthorn's page (the website's Blackthorn hero); none for other games.</summary>
        public override double Veins => Blackthorn ? 0.35 : 0;

        bool Blackthorn => F?.Key?.StartsWith("blackthorn") == true;

        /// <summary>RNG Quest gets the gold look, every other game the horror look.</summary>
        public override string Theme => F?.Key == "rngquest" ? "gold" : "horror";

        /// <summary>Each game's own music.</summary>
        public override string Music => F?.Key == "rngquest" ? "rngquest" : "blackthorn";

        /// <summary>The catalog's gameplay loop for this game, if it has one (https only: the backdrop plays it muted).</summary>
        public override Uri Video => G?.Entry.Video != null && G.Entry.Video.StartsWith("https://") ? new Uri(G.Entry.Video) : null;

        // Common state, plus the game, the tab, how many news items are about it and how many pictures can be shown.
        // (The download bar and the Xbox card are not in here: they update themselves without a redraw.)
        protected override string Signature() => AccessSig + "|" + GameKey + "|" + Tab + "|" + S.News.Count(About) + "|" + Pictures().Count + "|" + PlayingSig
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
            // A tab this edition doesn't have (CODES while RNG Quest is paused, say) opens the overview instead.
            if (G != null && !TabsFor(G).Any(t => t.Item1 == Tab)) Tab = "overview";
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
            // A tab this edition no longer has (the HEALTH tab after losing staff, TESTING after losing the role): the overview.
            if (!TabsFor(g).Any(t => t.Item1 == Tab)) Tab = "overview";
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
            // The tab's content in a fixed 214 px card, so the main block above doesn't move when the tab changes.
            // Long content scrolls inside. (Right padding is smaller to leave room for the scroll bar.)
            var content = TabContent(g);
            var card = Ui.Card(content, new Thickness(24, 18, 14, 18), "#E6181214", Ui.RL);
            card.Height = 214;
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
                if (F?.Paused != true) yield return ("codes", "CODES");   // (1.8: the codes stopped with the game while it's rebuilt)
                yield return ("boards", "LEADERBOARDS");
            }
            if (Blackthorn) { yield return ("features", "FEATURES"); yield return ("chapters", "CHAPTERS"); yield return ("story", "STORY"); }
            var pics = Pictures().Count;
            yield return ("gallery", pics > 0 ? $"GALLERY  {pics}" : "GALLERY");
            if (Blackthorn) yield return ("music", "MUSIC");
            yield return ("news", "NEWS");
            if (Blackthorn) yield return ("faq", "FAQ");
            if (g.Entry.IsXbox ? S.HasAccess(g) : PcEdition() != null) yield return ("build", "BUILD");
            // 1.8: the testers' hub, on Blackthorn's test builds (PC and Xbox), for testers
            if (Blackthorn && (g.Entry.IsPc || g.Entry.IsXbox) && S.HasAccess(g)) yield return ("testing", "TESTING");
            // 1.8: build health, for staff
            if (Blackthorn && (g.Entry.IsPc || g.Entry.IsXbox) && S.Me.Bool("staff")) yield return ("health", "HEALTH");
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
            sp.Children.Add(Ui.Row(0,
                F?.Paused == true ? Ui.Chip("\ue895", "Being rebuilt · back in spring 2027", Ui.GoldHi) : null,
                many || e.IsXbox ? null : Ui.Chip(e.IsRoblox ? "" : "", e.IsRoblox ? "Roblox" + (e.Subtitle != null && e.Subtitle != "Roblox" ? " · " + e.Subtitle : "") : "Windows · " + (e.Subtitle ?? "PC"), Ui.Neutral),
                e.IsRoblox && (g.Roblox?.Playing ?? 0) > 0 ? Ui.Chip("", $"{g.Roblox.Playing:N0} playing now", Ui.Green) : null,
                e.TestersOnly ? (S.HasAccess(g) ? Ui.Chip("", access == AccessLevel.TesterOffline ? "Tester · offline" : "Tester access", Ui.Gold)
                                                : Ui.Chip("", "Testers only", Ui.Warn)) : null).M(0, 0, 0, 12));
            // Blackthorn's name in the typed font (the website's Blackthorn page), other games in the heading font.
            var title = Blackthorn ? Ui.T(g.Name, 86, Ui.Text, Ui.Elite) : Ui.Heading(g.Name, 78);
            title.Effect = Ui.Shadow(30, 0.85);
            title.Margin = new Thickness(-3, 0, 0, Blackthorn ? 2 : -2);
            sp.Children.Add(title);
            if (!string.IsNullOrEmpty(e.Tagline))
            {
                var tag = Blackthorn ? Ui.T(e.Tagline, 18, Ui.Body, Ui.Elite, wrap: true) : Ui.T(e.Tagline, 18, Ui.Body, wrap: true);
                tag.Effect = Ui.Shadow(16, 0.8);
                sp.Children.Add(tag);
            }

            // Stats: Roblox's numbers, or for a PC build installed / latest / size / release date (the latest ones only for testers).
            var stats = new WrapPanel { Margin = new Thickness(0, 20, 0, 0) };
            if (F?.Paused == true) { }   // a paused game's numbers are the old game's: none shown
            else if (e.IsRoblox && g.Roblox != null)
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
                bar = Ui.ProgressBar(0, e.Accent ?? Ui.Red, 5);
                bar.Width = 580;
                bar.HorizontalAlignment = HorizontalAlignment.Left;
                barLeft = Ui.T("Starting…", 12.5);
                barRight = Ui.T("", 12, Ui.Soft);
                var labels = new DockPanel { Margin = new Thickness(0, 18, 0, 7), Width = 580, HorizontalAlignment = HorizontalAlignment.Left };
                DockPanel.SetDock(barRight, Dock.Right);
                labels.Children.Add(barRight);
                labels.Children.Add(barLeft);
                sp.Children.Add(labels);
                sp.Children.Add(bar);
                Progress();
            }
            else bar = null;
            var status = StatusLine(g, a, inst, b);
            if (!string.IsNullOrEmpty(status)) sp.Children.Add(Ui.T(status, 13.5, Ui.Soft, wrap: true).M(0, 14, 0, 0));
            // 1.8: who's in a test build right now (testers see the names of those who share it)
            if (Blackthorn && PlayingLine() is string playing)
                sp.Children.Add(Ui.Row(8, Ui.Dot(Ui.Green, 8), Ui.T(playing, 13.5, Ui.Text)).M(0, 8, 0, 0));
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
                if (a.Kind == ActionKind.XboxSetUp) return Ui.Btn("GhostButton", "WHAT YOU NEED", () => S.OpenUrl(Ui.Site + "/help/#xbox-dev-mode"));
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
                case "features": return Features();
                case "chapters": return Chapters();
                case "music": return Soundtrack();
                case "faq": return Faq();
                case "story": return StoryTab();
                case "testing": return Testing(g);
                case "health": return Health();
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
                sp.Children.Add(Ui.Rich(about, 14, Ui.Body, 22));
                if (SiteLink() is UIElement l1) sp.Children.Add(l1);
                return Scroll(sp);
            }
            if (!S.HasAccess(g))
            {
                var sp = new StackPanel();
                sp.Children.Add(Ui.Label("Closed test").M(0, 0, 0, 8));
                sp.Children.Add(Ui.Rich($"**{g.Name}'s PC test** is for members of the ParasiteGames Discord with the **{S.Me.Str("tester_role", "Blackthorn Tester")}** role. " +
                                        $"Apply in **#{S.ApplyChannel}** (the Blackthorn tester button). Once you're approved, the build unlocks here by itself.\n\n" +
                                        "Test builds are confidential: please don't share them or post footage outside the server.", 14, Ui.Body, 22));
                var links = Ui.Row(10, Ui.Btn("SmallButton", "OPEN #" + S.ApplyChannel.ToUpperInvariant(), () => S.OpenUrl(S.ApplyUrl)),
                                       Ui.Btn("SmallButton", "JOIN THE SERVER", () => S.OpenUrl(S.Invite)),
                                       Blackthorn ? Ui.Btn("SmallButton", "HOW TESTING WORKS", () => S.OpenUrl(Ui.Site + "/testers/")) : null);
                sp.Children.Add(links.M(0, 14));
                return Scroll(sp);
            }
            if (e.IsXbox)
            {
                var xb = S.XboxLatest;
                var xbox = new StackPanel();
                xbox.Children.Add(Ui.Label(xb != null ? $"What's new in Xbox {xb.Version}" : "Release notes").M(0, 0, 0, 8));
                xbox.Children.Add(Ui.Rich(string.IsNullOrWhiteSpace(xb?.Notes) ? (xb != null ? "No notes for this build." : S.XboxChecking ? "Checking for the latest Xbox build…" : "No Xbox build is out yet.") : xb.Notes,
                                          14, Ui.Body, 22));
                if (SiteLink() is UIElement l2) xbox.Children.Add(l2);
                return Scroll(xbox);
            }
            S.Builds.TryGetValue(g.Key, out var b);
            var box = new StackPanel();
            box.Children.Add(Ui.Label(b != null ? $"What's new in {b.Version}" : "Release notes").M(0, 0, 0, 8));
            box.Children.Add(Ui.Rich(string.IsNullOrWhiteSpace(b?.Notes) ? (b != null ? "No notes for this build." : S.BuildProblems.TryGetValue(g.Key, out var why) ? why : "Checking for the latest build…") : b.Notes,
                                     14, Ui.Body, 22));
            if (SiteLink() is UIElement l3) box.Children.Add(l3);
            return Scroll(box);
        }

        // "More on the website": the game's own page on the studio's website (null for a game the website has no page for).
        UIElement SiteLink()
        {
            var path = F?.Key == "rngquest" ? "/games/rng-quest/" : Blackthorn ? "/games/blackthorn/" : null;
            if (path == null) return null;
            return Ui.Btn("LinkButton", Ui.IconText("\ue8a7", "More about " + F.Name + " on the website", 12.5), () => S.OpenUrl(Ui.Site + path)).M(-7, 12);
        }

        // GALLERY: one scrolling row of 262 x 147 tiles. Pictures open in the viewer (only the stills are paged through);
        // a video tile opens its link in the browser. Thumbnails load in the background. Pictures the player may not see
        // (the test build's, for non-testers) become one "N more" tile at the end.
        // ---- Blackthorn's showcase tabs (1.8): the website's Blackthorn page, in the launcher (content: Studio.cs) ----

        // The bundled showcase pictures, decoded small once and kept.
        static readonly Dictionary<string, ImageSource> Shows = new Dictionary<string, ImageSource>();
        static ImageSource Show(string file)
        {
            if (!Shows.TryGetValue(file, out var img)) Shows[file] = img = Images.Bundled(file, 480);
            return img;
        }

        // A strip of cards that scrolls sideways (the tab card is a fixed height), like the gallery.
        static FrameworkElement Strip(StackPanel row) =>
            new ScrollViewer { Content = row, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalAlignment = VerticalAlignment.Center };

        // FEATURES: what you do in the full game, a card each: its picture on the left, the words on the right.
        FrameworkElement Features()
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var f in Studio.Features)
            {
                var grid = new Grid { Width = 330, Height = 156 };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(128) });
                grid.ColumnDefinitions.Add(new ColumnDefinition());
                grid.Children.Add(new Border { CornerRadius = new CornerRadius(Ui.RS + 1, 0, 0, Ui.RS + 1), Background = new ImageBrush(Show(f.Picture)) { Stretch = Stretch.UniformToFill } });
                var words = Ui.Stack(Ui.T(f.Title.ToUpperInvariant(), 16, Ui.Text, Ui.Oswald, bold: true, wrap: true), Ui.T(f.Text, 12.5, Ui.Soft, wrap: true).M(0, 6));
                words.Margin = new Thickness(14, 12, 12, 10);
                Grid.SetColumn(words, 1);
                grid.Children.Add(words);
                row.Children.Add(new Border { Child = grid, CornerRadius = new CornerRadius(Ui.RS + 2), Background = Ui.B(Ui.Panel2), BorderBrush = Ui.B(Ui.Line), BorderThickness = new Thickness(1),
                                              Margin = new Thickness(0, 0, 12, 0) });
            }
            return Strip(row);
        }

        // CHAPTERS: the website's chapter cards (picture, a red label, the name, a line); the next one dimmed with its date.
        // A chapter that's out opens the story so far on the website (spoilers stay hidden until opened there).
        FrameworkElement Chapters()
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var c in Studio.Chapters)
            {
                var soon = c.Soon != null;
                var card = new Grid { Width = 268, Height = 156, Margin = new Thickness(0, 0, 12, 0), Cursor = soon ? null : Cursors.Hand };
                card.Clip = new RectangleGeometry(new Rect(0, 0, 268, 156), Ui.RS + 2, Ui.RS + 2);
                var art = new Border { Background = new ImageBrush(Show(c.Picture)) { Stretch = Stretch.UniformToFill }, Opacity = soon ? 0.45 : 1,
                                       RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(1, 1) };
                card.Children.Add(art);
                card.Children.Add(new Border { Background = new LinearGradientBrush(Color.FromArgb(0x10, 11, 8, 9), Color.FromArgb(0xF0, 11, 8, 9), 90) });
                var words = Ui.Stack(Ui.Eyebrow(soon ? $"{c.Label} · {c.Soon}" : c.Label, soon ? Ui.GoldHi : Ui.RedHi, 11),
                                     Ui.T(c.Title.ToUpperInvariant(), 19, Ui.Text, Ui.Oswald, bold: true).M(0, 4),
                                     Ui.T(c.Text, 12.5, Ui.Soft, wrap: true).M(0, 2));
                words.Margin = new Thickness(14, 0, 14, 12);
                words.VerticalAlignment = VerticalAlignment.Bottom;
                card.Children.Add(words);
                card.Children.Add(new Border { CornerRadius = new CornerRadius(Ui.RS + 2), BorderThickness = new Thickness(1), BorderBrush = Ui.B(Ui.Line), IsHitTestVisible = false });
                if (!soon)
                {
                    card.MouseEnter += (s, x) => Ui.Grow(art, 1.06);
                    card.MouseLeave += (s, x) => Ui.Grow(art, 1);
                    card.MouseLeftButtonUp += (s, x) => S.OpenUrl(Ui.Site + "/games/blackthorn/story/");
                    card.ToolTip = "The story so far, on the website (spoilers hidden until you open them)";
                }
                System.Windows.Automation.AutomationProperties.SetName(card, c.Label + ": " + c.Title);
                row.Children.Add(card);
            }
            return Strip(row);
        }

        // MUSIC: Blackthorn's soundtrack, streamed from the website, one track at a time (the page's own music steps aside).
        // Two columns of three; the playing track shows how far it is (Tick moves it).
        TextBlock listenTime;
        FrameworkElement Soundtrack()
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            for (var r = 0; r < 3; r++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            listenTime = null;
            for (var i = 0; i < Studio.Tracks.Length; i++)
            {
                var t = Studio.Tracks[i];
                var on = Sound.Listening == t.File;
                var btn = Ui.Btn("LinkButton", Ui.Glyph(on ? "\uE71A" : "\uE768", 14, on ? Ui.Text : Ui.RedHi), () =>
                {
                    if (Sound.Listening == t.File) Sound.StopListening(); else Sound.Listen(t.File, t.Url);
                }, on ? "Stop" : "Play " + t.Title);
                btn.Width = 40;
                btn.Height = 40;
                btn.Background = Ui.B(on ? Ui.Red : Ui.Panel2);
                System.Windows.Automation.AutomationProperties.SetName(btn, (on ? "Stop " : "Play ") + t.Title);
                var title = Ui.Row(10, Ui.T($"{i + 1:00}", 12, Ui.Dim, Ui.Oswald).M(0, 3), Ui.T(t.Title.ToUpperInvariant(), 15.5, on ? Ui.Text : Ui.Text, Ui.Oswald, bold: true));
                var line = Ui.T(t.Text, 12.5, Ui.Soft);
                if (on) { listenTime = Ui.T("Starting…", 12.5, Ui.RedHi); line = listenTime; }
                var cell = Ui.Row(14, btn, Ui.Stack(title, line.M(0, 2)));
                cell.Margin = new Thickness(0, 0, 18, 10);
                Grid.SetColumn(cell, i % 2);
                Grid.SetRow(cell, i / 2);
                grid.Children.Add(cell);
            }
            Tick();
            return Scroll(Ui.Stack(grid, Ui.T("Streamed from the website. © ParasiteGames: please don't re-upload these.", 11.5, Ui.Dim).M(0, 2)));
        }

        /// <summary>Once a second: how far the soundtrack track has played.</summary>
        public override void Tick()
        {
            if (listenTime == null || Sound.Listening == null) return;
            var at = Sound.ListenPosition;
            var len = Sound.ListenLength;
            listenTime.Text = len > TimeSpan.Zero ? $"Playing · {at:m\\:ss} of {len:m\\:ss}" : "Starting…";
        }

        // ---- TESTING (1.8): the testers' hub: what's new since the last build you saw (and what to test in the newest), the known
        // issues, and this month's tester board. Its data is fetched when the tab opens (at most every 2 minutes) and the tab
        // redraws when it arrives.
        List<BuildInfo> hubBuilds;
        Dictionary<string, object> hubKnown;
        List<Dictionary<string, object>> hubBoard;
        string hubKey, seenKey, seenBefore;
        DateTime hubAt;
        bool hubLoading;

        async void LoadHub(Game g)
        {
            hubKey = g.Key;
            hubAt = DateTime.Now;
            hubLoading = true;
            var builds = g.Entry.IsXbox ? S.XboxBuilds?.Select(BuildInfo.From).ToList() : await S.ListBuilds(g);
            hubKnown = await S.KnownIssues();
            hubBoard = await S.TesterBoard();
            if (S.MyProfile == null) await S.LoadProfile();
            hubBuilds = builds?.Where(b => !b.Nightly).ToList();
            hubLoading = false;
            // Seen now: next time, only builds newer than this one are NEW.
            var newest = hubBuilds?.FirstOrDefault()?.Version;
            if (newest != null) { S.Settings.SeenBuilds[g.Key] = newest; S.Settings.Save(); }
            if (Shell.Current == this && Tab == "testing") Refresh(true);
        }

        // Is version a newer than b? (1.0.14.0 > 1.0.9.0; anything is newer than nothing.)
        static bool Newer(string a, string b) =>
            b == null || (Version.TryParse(a, out var va) && Version.TryParse(b, out var vb) ? va > vb : string.CompareOrdinal(a, b) > 0);

        // The "what to test" part of a build's notes: the lines under a heading that mentions testing ("## What to test",
        // "**Please test:**"), up to the next heading. Null when the notes don't have one.
        static string WhatToTest(string notes)
        {
            if (string.IsNullOrWhiteSpace(notes)) return null;
            var lines = notes.Replace("\r", "").Split('\n');
            var start = Array.FindIndex(lines, l => System.Text.RegularExpressions.Regex.IsMatch(l, @"^\s*(#{1,3}\s*|\*\*)?(what to test|please test|test this|to test)", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
            if (start < 0) return null;
            var take = lines.Skip(start + 1).TakeWhile(l => !l.TrimStart().StartsWith("#") && !(l.TrimStart().StartsWith("**") && l.TrimEnd().EndsWith("**"))).Where(l => l.Trim().Length > 0).Take(6);
            var text = string.Join("\n", take);
            return text.Length == 0 ? null : text;
        }

        FrameworkElement Testing(Game g)
        {
            if (hubKey != g.Key || DateTime.Now - hubAt > TimeSpan.FromMinutes(2)) LoadHub(g);
            if (seenKey != g.Key) { seenKey = g.Key; seenBefore = S.Settings.SeenBuilds.Str(g.Key); }
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.35, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.85, GridUnitType.Star) });

            // what's new since the last build you saw here, and what to test in the newest
            var news = new StackPanel();
            var fresh = hubBuilds?.Where(b => Newer(b.Version, seenBefore)).ToList() ?? new List<BuildInfo>();
            news.Children.Add(Ui.Row(10, Ui.Eyebrow("What's new"), fresh.Count > 0 && seenBefore != null ? Ui.Chip(null, $"{fresh.Count} new since {seenBefore}", Ui.GoldHi) : null));
            if (hubBuilds == null)
                news.Children.Add(Ui.T(hubLoading ? "Loading the builds…" : "Can't load the builds right now.", 13, Ui.Soft).M(0, 10));
            else
            {
                var test = WhatToTest(hubBuilds.FirstOrDefault()?.Notes);
                if (test != null)
                    news.Children.Add(new Border
                    {
                        Margin = new Thickness(0, 10, 0, 4), Padding = new Thickness(12, 9, 12, 10), CornerRadius = new CornerRadius(Ui.RS), Background = Ui.B("#2A1413"),
                        BorderBrush = Ui.B("#6A2826"), BorderThickness = new Thickness(1),
                        Child = Ui.Stack(Ui.Eyebrow($"Please test in {hubBuilds[0].Version}", Ui.Warn, 11), Ui.Rich(test, 13, Ui.Text, 19).M(0, 6)),
                    });
                foreach (var b in hubBuilds.Take(4))
                {
                    var isNew = seenBefore != null && Newer(b.Version, seenBefore);
                    var when = DateTime.TryParse(b.Published, null, DateTimeStyles.RoundtripKind, out var pub) ? Ui.Ago(pub.ToLocalTime()) : "";
                    news.Children.Add(Ui.Row(8, Ui.T(b.Version, 15, Ui.Text, Ui.Oswald, bold: true), isNew ? Ui.Chip(null, "New", Ui.GoldHi) : null, Ui.T(when, 12, Ui.Dim).M(0, 3)).M(0, 12, 0, 2));
                    var notes = Ui.Rich(string.IsNullOrWhiteSpace(b.Notes) ? "No notes for this build." : b.Notes, 13, Ui.Body, 19);
                    news.Children.Add(new Border { Child = notes, MaxHeight = isNew ? 400 : 58, ClipToBounds = true });
                }
            }
            var c1 = Scroll(news);
            c1.Margin = new Thickness(0, 0, 18, 0);
            grid.Children.Add(c1);

            // the known issues: still open or confirmed, the player's own marked; a click opens its thread in Discord
            var known = new StackPanel();
            var issues = hubKnown?.Arr("issues") ?? new List<Dictionary<string, object>>();
            var forGame = issues.Where(i => (i.Str("game") ?? "").StartsWith("blackthorn") || i.Str("game") == null).ToList();
            known.Children.Add(Ui.Row(10, Ui.Eyebrow("Known issues"), hubKnown != null ? Ui.Chip(null, $"{forGame.Count} open", forGame.Count > 0 ? Ui.Warn : Ui.Green) : null));
            if (hubKnown == null)
                known.Children.Add(Ui.T(hubLoading ? "Loading…" : "Can't load the known issues right now.", 13, Ui.Soft).M(0, 10));
            else if (forGame.Count == 0)
                known.Children.Add(Ui.T("Nothing open right now. Found something? Report it: it lands here for every tester.", 13, Ui.Soft, wrap: true).M(0, 10));
            foreach (var i in forGame.Take(12))
            {
                var confirmed = i.Str("status") == "confirmed";
                var row = new DockPanel { Margin = new Thickness(0, 10, 6, 0), Cursor = i.Str("url") != null ? Cursors.Hand : null, Background = Brushes.Transparent };
                var tag = Ui.Chip(null, i.Str("label", "Open"), confirmed ? "#F0A050" : Ui.GoldHi);
                tag.VerticalAlignment = VerticalAlignment.Top;
                DockPanel.SetDock(tag, Dock.Left);
                row.Children.Add(tag);
                row.Children.Add(Ui.Stack(Ui.T(i.Str("title", "A bug"), 13.5, Ui.Text, wrap: true),
                                          i.Bool("mine") ? Ui.T("Yours", 11.5, Ui.GoldHi, Ui.Oswald).M(0, 2) : null));
                if (i.Str("url") != null) { var u = i.Str("url"); row.MouseLeftButtonUp += (s, x) => S.OpenUrl(u); row.ToolTip = "Open its thread in Discord"; }
                known.Children.Add(row);
            }
            var c2 = Scroll(known);
            c2.Margin = new Thickness(0, 0, 18, 0);
            Grid.SetColumn(c2, 1);
            grid.Children.Add(c2);

            // this month's tester board (testers with a public profile, like the website) and the player's own points
            var board = new StackPanel();
            board.Children.Add(Ui.Eyebrow("Tester board"));
            var month = S.MyProfile?.Obj("tester")?.Obj("month");
            if (month != null)
                board.Children.Add(Ui.Row(8, Ui.T(month.Long("points").ToString("N0"), 26, Ui.Text, Ui.Oswald),
                    Ui.T(month.Long("rank") > 0 ? $"points this month · #{month.Long("rank")}" : "points this month", 12.5, Ui.Soft).M(0, 11)).M(0, 6));
            if (hubBoard == null)
                board.Children.Add(Ui.T(hubLoading ? "Loading…" : "Can't load the board right now.", 13, Ui.Soft).M(0, 8));
            else if (hubBoard.Count == 0)
                board.Children.Add(Ui.T("No public tester profiles yet.", 13, Ui.Soft).M(0, 8));
            var n = 0;
            foreach (var t in (hubBoard ?? new List<Dictionary<string, object>>()).Take(5))
            {
                n++;
                var line = new DockPanel { Margin = new Thickness(0, 6, 4, 0) };
                var pts = Ui.T($"{t.Long("tester_points")}", 13.5, Ui.Text, Ui.Oswald);
                DockPanel.SetDock(pts, Dock.Right);
                line.Children.Add(pts);
                line.Children.Add(Ui.Row(8, Ui.T($"{n}", 13, n == 1 ? Ui.GoldHi : Ui.Dim, Ui.Oswald), Ui.T(t.Str("name", "?"), 13.5, Ui.Body)));
                board.Children.Add(line);
            }
            var report = Ui.Btn("SmallButton", Ui.IconText("\uEBE8", "REPORT A BUG", 12.5), () => Dialogs.BugReport(Shell, g));
            System.Windows.Automation.AutomationProperties.SetName(report, "REPORT A BUG");
            report.HorizontalAlignment = HorizontalAlignment.Left;
            board.Children.Add(report.M(0, 12));
            var c3 = Scroll(board);
            Grid.SetColumn(c3, 2);
            grid.Children.Add(c3);
            return grid;
        }

        // ---- HEALTH (1.8, staff): each build side by side: testers who downloaded and played it, hours, crashes, bug reports,
        // stutters an hour (the game's own log), feedback; arrows say whether a build is better or worse than the one before.
        Dictionary<string, object> health;
        DateTime healthAt;
        bool healthLoading;

        async void LoadHealth()
        {
            healthAt = DateTime.Now;
            healthLoading = true;
            health = await S.BuildHealth();
            healthLoading = false;
            if (Shell.Current == this && Tab == "health") Refresh(true);
        }

        FrameworkElement Health()
        {
            if (DateTime.Now - healthAt > TimeSpan.FromMinutes(2)) LoadHealth();
            var sp = new StackPanel();
            if (health == null)
            {
                sp.Children.Add(Ui.Eyebrow("Build health"));
                sp.Children.Add(Ui.T(healthLoading ? "Loading the numbers…" : "Can't load the numbers right now (staff only).", 13, Ui.Soft).M(0, 10));
                return Scroll(sp);
            }
            var rows = health.Arr("rows");
            var have = health.Get("have") as System.Collections.IEnumerable;
            var behind = (health.Get("behind") as System.Collections.IEnumerable)?.Cast<object>().Select(x => x.ToString()).ToList() ?? new List<string>();
            var haveN = have?.Cast<object>().Count() ?? 0;
            var head = $"Newest {health.Str("newest") ?? "-"}: {haveN} of {health.Long("testers")} testers have it" + (behind.Count > 0 ? $" · not yet: {string.Join(", ", behind.Take(6))}{(behind.Count > 6 ? $" and {behind.Count - 6} more" : "")}" : "")
                       + $" · {health.Long("playing")} playing now";
            sp.Children.Add(Ui.Row(10, Ui.Eyebrow("Build health"), Ui.T(head, 12.5, Ui.Soft)).M(0, 0, 0, 10));
            // the table: one row a build, newest first, in columns
            var cols = new[] { ("Build", 1.1), ("Testers", 0.9), ("Hours", 0.6), ("Crashes", 0.8), ("Bugs", 0.8), ("Stutters / h", 1.0), ("Fun", 0.55), ("Scary", 0.6), ("Ran smooth", 0.85) };
            var grid = new Grid();
            foreach (var (_, w) in cols) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w, GridUnitType.Star) });
            void Cell(int r, int c, UIElement el) { Grid.SetRow(el, r); Grid.SetColumn(el, c); grid.Children.Add(el); }
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (var c = 0; c < cols.Length; c++) Cell(0, c, Ui.Label(cols[c].Item1, Ui.Dim, 10.5).M(0, 0, 0, 6));
            // a value with an arrow against the build before it (lower is better for crashes and stutters)
            UIElement Trend(string text, double? now, double? before, bool lowerBetter = true)
            {
                var t = Ui.T(text, 13.5, Ui.Text);
                if (now == null || before == null || Math.Abs(now.Value - before.Value) < 0.05) return t;
                var worse = lowerBetter ? now > before : now < before;
                return Ui.Row(5, t, Ui.T(worse ? "▲" : "▼", 10.5, worse ? Ui.Warn : Ui.Green).M(0, 3));
            }
            double? Rate(Dictionary<string, object> r) => r.Num("hours") > 0 ? r.Num("crashes") / r.Num("hours") : (double?)null;
            double? Stut(Dictionary<string, object> r) => r.Get("stutters_per_hour") == null ? (double?)null : r.Num("stutters_per_hour");
            for (var i = 0; i < rows.Count; i++)
            {
                var r = rows[i];
                var older = i + 1 < rows.Count ? rows[i + 1] : null;
                var rr = i + 1;
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var ran = r.Obj("ran") ?? new Dictionary<string, object>();
                var ranTotal = ran.Values.Sum(v => Convert.ToDouble(v));
                var smooth = ranTotal > 0 ? ran.Num("smooth") / ranTotal : (double?)null;
                Cell(rr, 0, Ui.T(r.Str("version"), 14, i == 0 ? Ui.GoldHi : Ui.Text, Ui.Oswald, bold: i == 0).M(0, 5));
                Cell(rr, 1, Ui.T($"{r.Long("players")} / {r.Long("downloads")}", 13.5, Ui.Text).M(0, 5));
                Cell(rr, 2, Ui.T($"{r.Num("hours"):0.#}", 13.5, Ui.Text).M(0, 5));
                Cell(rr, 3, ((FrameworkElement)Trend($"{r.Long("crashes")}", Rate(r), older == null ? null : Rate(older))).M(0, 5));
                Cell(rr, 4, Ui.T($"{r.Long("bugs")}" + (r.Long("bugs_open") > 0 ? $" ({r.Long("bugs_open")} open)" : ""), 13.5, r.Long("bugs_open") > 0 ? Ui.Warn : Ui.Text).M(0, 5));
                Cell(rr, 5, ((FrameworkElement)Trend(Stut(r) is double s ? $"{s:0.#}" + (r.Long("worst_ms") > 0 ? $"  ·  worst {r.Long("worst_ms")} ms" : "") : "-",
                                                     Stut(r), older == null ? null : Stut(older))).M(0, 5));
                Cell(rr, 6, Ui.T(r.Get("fun") == null ? "-" : $"{r.Num("fun"):0.0}", 13.5, Ui.Text).M(0, 5));
                Cell(rr, 7, Ui.T(r.Get("scary") == null ? "-" : $"{r.Num("scary"):0.0}", 13.5, Ui.Text).M(0, 5));
                Cell(rr, 8, Ui.T(smooth == null ? "-" : $"{smooth * 100:0}%" + $"  ({r.Long("feedback")})", 13.5, Ui.Text).M(0, 5));
            }
            sp.Children.Add(grid);
            sp.Children.Add(Ui.T("Testers: played / downloaded. Stutters: frames over 48 ms the game logged (at most one a second), per hour played through the launcher. " +
                                 "Fun and scary: the feedback forms' averages (1 to 5). Ran smooth: the share of forms that said so (how many forms). ▲ worse, ▼ better than the build before.",
                                 11.5, Ui.Dim, wrap: true).M(0, 10));
            return Scroll(sp);
        }

        // STORY (1.8): the story so far, as on the website, following the player's own save on this PC: the prologue for everyone,
        // and each chapter once it's finished (or a later one reached). A chapter not played yet stays hidden until "Show it anyway".
        readonly HashSet<string> storyShown = new HashSet<string>();
        FrameworkElement StoryTab()
        {
            var save = BlackthornProgress.Read();
            bool Played(string id)
            {
                if (save == null) return false;
                if (save.Completed.Contains(id)) return true;
                var i = Array.FindIndex(BlackthornProgress.Chapters, c => c.Id == id);
                return BlackthornProgress.Chapters.Skip(i + 1).Any(c => save.Reached.Contains(c.Id));
            }
            var sp = new StackPanel();
            sp.Children.Add(Ui.T(save == null ? "Spoilers follow your progress: no Blackthorn save on this PC yet, so only the prologue shows. Play first if you can."
                                              : "Spoilers follow your progress on this PC: a chapter shows once you've finished it.", 12.5, Ui.Dim, wrap: true).M(0, 0, 0, 10));
            foreach (var part in Studio.Story)
            {
                var open = part.Id == null || Played(part.Id) || storyShown.Contains(part.Id);
                sp.Children.Add(Ui.Row(10, Ui.Eyebrow(part.Label, part.Id == null || Played(part.Id) ? Ui.RedHi : Ui.Dim, 11.5),
                                       Ui.T(part.Title.ToUpperInvariant(), 17, Ui.Text, Ui.Oswald, bold: true)).M(0, 8, 0, 6));
                if (open)
                    foreach (var p in part.Text) sp.Children.Add(Ui.Rich(p, 13.5, Ui.Body, 21).M(0, 0, 0, 8));
                else
                {
                    var id = part.Id;
                    sp.Children.Add(Ui.Row(12, Ui.Glyph("\uE72E", 12, Ui.Dim), Ui.T($"Finish {part.Label} to read it here.", 13, Ui.Soft),
                                           Ui.Btn("LinkButton", "Show it anyway (spoilers)", () => { storyShown.Add(id); Refresh(true); })).M(0, 0, 0, 8));
                }
            }
            sp.Children.Add(Ui.Row(10, Ui.Eyebrow("Next", Ui.GoldHi, 11.5), Ui.T("CHAPTER FOUR: THE LAST PATIENT", 17, Ui.Text, Ui.Oswald, bold: true)).M(0, 10, 0, 6));
            sp.Children.Add(Ui.T("What's waiting at the end of the long table, whether Iris is still alive, and what happened to Harrow. Testers play new chapters first, here in the launcher.",
                                 13.5, Ui.Body, wrap: true));
            return Scroll(sp);
        }

        // FAQ: good to know, question by question.
        FrameworkElement Faq()
        {
            var sp = new StackPanel();
            foreach (var q in Studio.Faq)
            {
                sp.Children.Add(Ui.T(q.Q, 14.5, Ui.Text, bold: true, wrap: true));
                sp.Children.Add(Ui.T(q.A, 13.5, Ui.Body, wrap: true).M(0, 4, 0, 14));
            }
            sp.Children.Add(Ui.Btn("LinkButton", Ui.IconText("\uE8A7", "All about testing, on the website", 12.5), () => S.OpenUrl(Ui.Site + "/testers/")).M(-7, 0));
            return Scroll(sp);
        }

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
                var tile = new Grid { Width = 280, Height = 158, Margin = new Thickness(0, 0, 14, 0), Cursor = Cursors.Hand, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(1, 1) };
                tile.Clip = new RectangleGeometry(new Rect(0, 0, 280, 158), Ui.RS + 2, Ui.RS + 2);
                var pic = new Border { Background = Ui.B(Ui.Panel2) };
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
                        VerticalAlignment = VerticalAlignment.Bottom, Background = new LinearGradientBrush(Color.FromArgb(0x00, 11, 8, 9), Color.FromArgb(0xE6, 11, 8, 9), 90),
                        Padding = new Thickness(12, 18, 12, 8), Child = Ui.T(it.Caption, 12.5, Ui.Text),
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
                    Width = 280, Height = 158, CornerRadius = new CornerRadius(Ui.RS + 2), Background = Ui.B(Ui.Panel2), BorderBrush = Ui.B(Ui.Line2), BorderThickness = new Thickness(1),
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
            var pic = new Border { Width = 312, Height = 164, CornerRadius = new CornerRadius(Ui.RS), Background = Ui.B(Ui.Panel2), Cursor = Cursors.Hand };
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
            Ui.SetProgress(bar, p.Stage == "install" ? 1 : f);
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
