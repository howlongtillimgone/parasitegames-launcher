using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ParasiteGames.Launcher.Core;

// HomePage.cs: the Home page (1.8: the website's home). The top is the "featured game": its art fills the backdrop and
// its eyebrow, name, tagline, tags, stats and buttons sit over it (a carousel that turns by itself, Blackthorn first).
// Blackthorn gets the website's Blackthorn hero: its name in the typed font, smoke and veins. A paused game (RNG Quest,
// being rebuilt) says so instead of showing live numbers. The strip underneath has your games on the left and, on the
// right, the latest news with pictures and what's next in the community (the next Discord event, who's online).
namespace ParasiteGames.Launcher.UI
{
    /// <summary>Home: one game at a time, big, over the moving backdrop (it turns every few seconds), your games underneath,
    /// and the latest news with what's next in the community.</summary>
    public class HomePage : Page
    {
        int featured;                    // index into S.Families; may go below 0 or past the end: it is wrapped when used
        readonly DispatcherTimer turn;   // turns the carousel; only runs while the page is open (see Build and Hidden)
        bool hovering;                   // the mouse is over the featured game: don't turn under it
        Grid bar;                        // the download bar on the featured game, null when it isn't downloading
        TextBlock barText;

        /// <param name="shell">The window that shows the page.</param>
        public HomePage(MainWindow shell) : base(shell)
        {
            // Every 12 s the next game is featured, unless the player is pointing at it, there is only one game,
            // or a download is running (the bar should not jump to another game).
            turn = new DispatcherTimer { Interval = TimeSpan.FromSeconds(12) };
            turn.Tick += (s, e) => { if (!hovering && S.Families.Count > 1 && S.JobGame == null) Feature(featured + 1); };
        }

        /// <inheritdoc/>
        public override string Key => "home";
        int Count => S.Families.Count;

        // The featured game, with the index wrapped into range (so -1 is the last game).
        GameFamily FeaturedFamily => Count == 0 ? null : S.Families[((featured % Count) + Count) % Count];
        Game Featured => S.EditionFor(FeaturedFamily);   // the edition its button is for

        /// <summary>The game featured right now, as the edition its button is for (the self-test checks it).</summary>
        public Game FeaturedGame => Featured;

        /// <summary>The featured game's art: the backdrop changes as the carousel turns.</summary>
        public override ImageSource BackdropImage => Featured?.Hero;

        /// <summary>Light: this page is mostly picture.</summary>
        public override double Darkness => 0.14;

        /// <summary>Smoke and veins while Blackthorn is featured (the website's Blackthorn hero); none for other games.</summary>
        public override double Veins => IsBlackthorn(FeaturedFamily) ? 0.4 : 0;

        /// <summary>RNG Quest is shown in the gold look, everything else in the horror look.</summary>
        public override string Theme => FeaturedFamily?.Key == "rngquest" ? "gold" : "horror";

        /// <summary>The music of the game the page opens on. Worked out from the same rule as the opening slide
        /// (<see cref="OpeningIndex"/>), because the window starts the music before the page is drawn.</summary>
        public override string Music => Count == 0 ? "blackthorn" : S.Families[Wrap(OpeningIndex())].Key == "rngquest" ? "rngquest" : "blackthorn";

        int Wrap(int i) => ((i % Count) + Count) % Count;

        // The slide the page opens on: the game that needs you (an update waiting, a download going), else where it was.
        int OpeningIndex()
        {
            var want = S.Families.FindIndex(f => f.Editions.Any(g => S.JobGame == g.Key || S.ActionFor(g).Kind == ActionKind.Update));
            return want >= 0 ? want : featured;
        }

        static bool IsBlackthorn(GameFamily f) => f?.Key?.StartsWith("blackthorn") ?? false;

        // Besides the common state: which game is featured, the three newest news ids, the online count and the next event.
        protected override string Signature() => AccessSig + "|" + featured + "|" + string.Join(",", S.News.Take(3).Select(n => n.Id)) + "|" + S.Community?.Online +
                                                 "|" + NextEvent()?.Name + "|" + S.Roadmap?.Obj("studio")?.Str("updated") + "|" + PlayingSig;

        // Features another game: moves the backdrop to its art and redraws at once.
        void Feature(int i)
        {
            featured = i;
            Shell.ShowBackdrop(this);
            Refresh(true);
        }

        /// <summary>Stops the carousel timer when the player leaves, so a page nobody sees isn't turning.</summary>
        public override void Hidden() => turn.Stop();

        // The small capitals over the game's name: what kind of game it is, or that it's being rebuilt.
        static string EyebrowFor(GameFamily f) =>
            f.Paused ? "Being rebuilt · back in spring 2027" : IsBlackthorn(f) ? "ParasiteGames · Psychological horror" : f.HasRoblox ? "ParasiteGames · Roblox" : "ParasiteGames";

        protected override void Build(bool entering)
        {
            if (entering) { featured = OpeningIndex(); LoadExtras(); }
            Shell.ShowBackdrop(this);
            // Restart the carousel timer on every draw, so a manual change gets a full 12 seconds before it turns again.
            turn.Stop();
            turn.Start();
            var g = Featured;
            if (g == null) return;
            Margin = new Thickness(56, 0, 56, 28);
            // Three rows: the featured game takes all the space that is left; the "what's coming" strip and the bottom strip
            // are as tall as their content. (Children are cleared on redraw but RowDefinitions are not, so reset them here.)
            RowDefinitions.Clear();
            RowDefinitions.Add(new RowDefinition());
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // ---- the featured game ----
            // The text block hugs the bottom left of the top row. A transparent (not null) background makes the empty
            // gaps count for the mouse, so the carousel stays paused while the pointer is anywhere on it.
            var hero = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, MaxWidth = 840, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 22), Background = Brushes.Transparent };
            hero.MouseEnter += (s, e) => hovering = true;
            hero.MouseLeave += (s, e) => hovering = false;
            var a = S.ActionFor(g);
            var fam = FeaturedFamily;
            var bt = IsBlackthorn(fam);
            var eyebrow = Ui.Eyebrow(EyebrowFor(fam), fam.Paused ? Ui.GoldHi : fam.Key == "rngquest" ? Ui.Gold : Ui.RedHi, 12.5);
            eyebrow.Effect = Ui.Shadow(12, 0.9);
            hero.Children.Add(eyebrow.M(2, 0, 0, 6));
            // Blackthorn's name in the typed font, like the website; other games in the heading font.
            var title = bt ? Ui.T(g.Name, 88, Ui.Text, Ui.Elite) : Ui.Heading(g.Name, 84);
            title.Effect = Ui.Shadow(30, 0.85);
            // Nudged left and down a few pixels: the big letters have side padding that would otherwise misalign them with the text below.
            title.Margin = new Thickness(-3, 0, 0, bt ? 2 : -4);
            hero.Children.Add(title);
            if (!string.IsNullOrEmpty(g.Entry.Tagline))
            {
                var tag = bt ? Ui.T(g.Entry.Tagline, 19, Ui.Body, Ui.Elite, wrap: true) : Ui.T(g.Entry.Tagline, 19, Ui.Body, wrap: true);
                tag.Effect = Ui.Shadow(16, 0.8);
                hero.Children.Add(tag.M(0, 4, 0, 0));
            }
            // Tags: where it plays (left out when the edition pills below say it), and one status tag (being rebuilt / update
            // ready / testers only / players now). No row at all when there's nothing to say.
            var chips = Ui.Row(0,
                fam.Many ? null
                : Ui.Chip(g.Entry.IsRoblox ? "" : "", g.Entry.IsRoblox ? "Roblox" : g.Entry.IsXbox ? "Xbox · Developer Mode" : "Windows · " + (g.Entry.Subtitle ?? "PC"), Ui.Neutral),
                fam.Paused ? Ui.Chip("", "Original still playable", Ui.Gold)
                : a.Kind == ActionKind.Update ? Ui.Chip("", "Update ready", Ui.Gold)
                : g.Entry.TestersOnly && !S.HasAccess(g) ? Ui.Chip("", "Testers only", Ui.Warn)
                : g.Entry.TestersOnly ? Ui.Chip("", "Tester", Ui.Gold)
                : g.Entry.IsRoblox && (g.Roblox?.Playing ?? 0) > 0 ? Ui.Chip("", $"{g.Roblox.Playing:N0} playing now", Ui.Green) : null);
            // 1.8: testers in a test build right now
            if (bt && S.PlayingCount > 0) chips.Children.Add(Ui.Chip("\ue716", $"{S.PlayingCount} tester{(S.PlayingCount == 1 ? "" : "s")} in now", Ui.Green));
            if (chips.Children.Count > 0) hero.Children.Add(chips.M(0, 14, 0, 0));
            // Stats: Roblox numbers for a Roblox game, installed / latest / download size for a PC build. None for a paused game
            // (its numbers are the old game's).
            var stats = new WrapPanel { Margin = new Thickness(0, 16, 0, 0) };
            if (fam.Paused) { }
            else if (g.Entry.IsRoblox && g.Roblox != null)
            {
                stats.Children.Add(Ui.Stat(Ui.Compact(g.Roblox.Visits), "Visits"));
                if (g.Roblox.LikePercent >= 0) stats.Children.Add(Ui.Stat($"{g.Roblox.LikePercent:0}%", "Likes"));
                stats.Children.Add(Ui.Stat(Ui.Compact(g.Roblox.Favorites), "Favourites"));
                if (g.Roblox.Updated > DateTime.MinValue) stats.Children.Add(Ui.Stat(Ui.Ago(g.Roblox.Updated.ToLocalTime()), "Updated"));
            }
            else if (g.Entry.IsPc)
            {
                var inst = PcGames.Detect(g.Entry.Install);
                S.Builds.TryGetValue(g.Key, out var b);
                if (inst != null) stats.Children.Add(Ui.Stat(inst.Version, "Installed"));
                if (b != null)
                {
                    stats.Children.Add(Ui.Stat(b.Version, "Latest"));
                    stats.Children.Add(Ui.Stat(PcGames.Size(b.Size), "Download"));
                }
            }
            if (stats.Children.Count > 0) hero.Children.Add(stats);
            // Picking another edition remembers it as the one to start, then redraws the same game on that edition.
            if (fam.Many) hero.Children.Add(Ui.EditionPills(S, fam, g, x => { S.ChooseEdition(x); Feature(featured); }).M(0, 16, 0, 0));
            var buttons = Ui.Row(12, Ui.ActionButton(a, g.Entry.Accent, async () => await S.Do(g)),
                                 Ui.Btn("GhostButton", "VIEW GAME", () => Shell.OpenGame(g.Key)));
            buttons.Margin = new Thickness(0, 18, 0, 0);
            // the carousel: arrows and a mark for each game (the current one is longer, in its colour)
            var dots = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(26, 0, 0, 0) };
            dots.Children.Add(Ui.Btn("LinkButton", Ui.Glyph("", 12, Ui.Soft), () => Feature(featured - 1), "Previous game"));
            for (var i = 0; i < Count; i++)
            {
                var k = i;   // a copy for the click handler (the loop variable changes)
                var on = Wrap(featured) == i;
                var mark = new Border { Width = on ? 30 : 14, Height = 4, CornerRadius = new CornerRadius(2), Margin = new Thickness(4, 0, 4, 0),
                                        Background = Ui.B(on ? (fam.Key == "rngquest" ? Ui.Gold : Ui.RedHi) : Ui.Line2), Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center };
                mark.MouseLeftButtonUp += (s, e) => Feature(k);
                // The mark is only 4 px tall; the padded transparent border around it is the real click target.
                dots.Children.Add(new Border { Child = mark, Background = Brushes.Transparent, Padding = new Thickness(0, 8, 0, 8), Cursor = Cursors.Hand });
            }
            dots.Children.Add(Ui.Btn("LinkButton", Ui.Glyph("", 12, Ui.Soft), () => Feature(featured + 1), "Next game"));
            buttons.Children.Add(dots);
            hero.Children.Add(buttons);
            // A download or install on this game: a thin bar with a line of text. Progress() moves it later without a redraw.
            if (S.JobGame == g.Key)
            {
                bar = Ui.ProgressBar(0, g.Entry.Accent ?? Ui.Red, 4);
                bar.Width = 520;
                bar.HorizontalAlignment = HorizontalAlignment.Left;
                barText = Ui.T("", 12.5, Ui.Soft);
                hero.Children.Add(Ui.Stack(barText.M(0, 18, 0, 6), bar));
                Progress();
            }
            else bar = null;
            SetRow(hero, 0);
            Children.Add(hero);
            // Only the first draw fades in; the carousel's redraws swap the text at once.
            if (entering) Ui.Enter(hero);

            // ---- underneath: your games, then the news and what's next ----
            // Left: the game cards (flexible width). Right: the news card (fixed 430 px).
            var bottom = new Grid();
            bottom.ColumnDefinitions.Add(new ColumnDefinition());
            bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(430) });
            var games = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom };
            games.Children.Add(Ui.Eyebrow("Your games").M(2, 0, 0, 10));
            // the cards share the width (scaled to fit, so all of them always show)
            var row = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Columns = Math.Max(1, Count), Margin = new Thickness(0, 0, 4, 0), Height = 172 };   // (a fixed height: with only two cards they'd grow taller than the row)
            var n = 0;
            foreach (var x in S.Families)
            {
                var wrap = new Border { Child = new Viewbox { Child = Ui.GameCard(S, x, 320, 190, () => Shell.OpenGame(x.Key)), Stretch = Stretch.Uniform,
                                                              VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left },
                                        Margin = new Thickness(0, 0, 18, 0) };
                row.Children.Add(wrap);
                if (entering) Ui.Enter(wrap, 120 + 70 * n++);
            }
            games.Children.Add(row);
            bottom.Children.Add(games);
            var side = SidePanel();
            SetColumn(side, 1);
            bottom.Children.Add(side);
            if (entering) Ui.Enter(side, 300);
            SetRow(bottom, 2);
            Children.Add(bottom);

            // ---- the "what's coming" strip: each project's next step from the studio roadmap ----
            var strip = Coming();
            SetRow(strip, 1);
            Children.Add(strip);
            if (entering) Ui.Enter(strip, 200);
        }

        // Fetches the roadmap (with the showcase, at most every 5 minutes), then redraws if it changed.
        async void LoadExtras()
        {
            await S.LoadSiteExtras();
            Refresh();
        }

        // One slim bar: "What's coming", then each project's next step (its name, when, and the first thing in it), then a
        // link to the whole roadmap on the Community page. Before the roadmap has loaded: the studio's coming-soon list.
        FrameworkElement Coming()
        {
            var items = new System.Collections.Generic.List<(string, string, string)>();   // (name, detail, dot colour)
            foreach (var p in S.Roadmap?.Obj("studio")?.Arr("projects") ?? new System.Collections.Generic.List<System.Collections.Generic.Dictionary<string, object>>())
            {
                var phases = p.Arr("phases");
                var ph = phases.FirstOrDefault(x => x.Str("status") == "next") ?? phases.FirstOrDefault(x => x.Str("status") == "now");
                if (ph == null) continue;
                var first = (ph.Get("items") as System.Collections.IEnumerable)?.Cast<object>().FirstOrDefault()?.ToString();
                items.Add((p.Str("name", "?"), $"{ph.Str("season")}{(first != null ? " · " + first : "")}", ph.Str("status") == "next" ? Ui.Gold : Ui.RedHi));
            }
            if (items.Count == 0)
                foreach (var c in Studio.Soon) items.Add((c.Title, c.Tag, c.TagColour));
            var grid = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Columns = Math.Min(3, items.Count), VerticalAlignment = VerticalAlignment.Center };
            foreach (var (name, detail, colour) in items.Take(3))
            {
                var t = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, ToolTip = $"{name}: {detail}" };
                t.Inlines.Add(new System.Windows.Documents.Run(name.ToUpperInvariant()) { FontFamily = Ui.Oswald, FontSize = 13.5, Foreground = Ui.B(Ui.Text) });
                t.Inlines.Add(new System.Windows.Documents.Run("   " + detail) { FontSize = 12.5, Foreground = Ui.B(Ui.Soft) });
                grid.Children.Add(Ui.Row(9, Ui.Dot(colour, 8), t).M(0, 0, 18, 0));
            }
            var dock = new DockPanel();
            var head = Ui.Eyebrow("What's coming", Ui.RedHi, 11.5).M(0, 1, 22, 0);
            head.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(head, Dock.Left);
            dock.Children.Add(head);
            var more = Ui.Btn("LinkButton", "Roadmap", () => Shell.Navigate("community"), "The whole roadmap, on the Community page");
            more.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(more, Dock.Right);
            dock.Children.Add(more);
            dock.Children.Add(grid);
            return new Border { Child = dock, Background = Ui.B("#C7181214"), BorderBrush = Ui.B(Ui.Line), BorderThickness = new Thickness(1),
                                CornerRadius = new CornerRadius(999), Padding = new Thickness(20, 7, 10, 7), Margin = new Thickness(0, 0, 0, 16) };
        }

        // The next Discord event that hasn't ended: the one running now, else the soonest.
        CommunityEvent NextEvent() =>
            S.Community?.Events?.Where(e => e.Live || e.Start > DateTime.Now).OrderBy(e => e.Live ? DateTime.MinValue : e.Start).FirstOrDefault();

        // The card on the right of the bottom strip: the three newest news items with their pictures (click one to open it
        // on the News page), then what's next: the next Discord event and how many are online (click: Community).
        FrameworkElement SidePanel()
        {
            var sp = new StackPanel();
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var all = Ui.Btn("LinkButton", "All news", () => Shell.Navigate("news"));
            DockPanel.SetDock(all, Dock.Right);
            head.Children.Add(all);
            head.Children.Add(Ui.Eyebrow("Latest").M(0, 4, 0, 0));
            sp.Children.Add(head);
            var items = S.News.Take(3).ToList();
            if (items.Count == 0) sp.Children.Add(Ui.T(S.Online ? "Nothing new yet." : "Can't reach ParasiteGames for the news.", 13, Ui.Dim).M(0, 4, 0, 10));
            foreach (var it in items)
            {
                // A news row: its picture (or its game's art), then the title and a detail line. The transparent background
                // makes the whole row clickable, and it dims a little on hover.
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 10), Cursor = Cursors.Hand, Background = Brushes.Transparent };
                var pic = NewsPage.Picture(it, 88, 50, new CornerRadius(Ui.RS));
                pic.Margin = new Thickness(0, 0, 12, 0);
                DockPanel.SetDock(pic, Dock.Left);
                row.Children.Add(pic);
                row.Children.Add(Ui.Stack(Ui.T(Title(it.Title), 14, Ui.Text),
                                          Ui.Row(0, Ui.T(it.GameLabel, 11, it.Accent, Ui.Oswald), Ui.T($"  ·  {it.KindLabel.ToLowerInvariant()} · {Ui.Ago(it.Date)}", 11.5, Ui.Dim)).M(0, 4)));
                row.MouseLeftButtonUp += (s, e) => Shell.Navigate("news", it.Id);
                row.MouseEnter += (s, e) => row.Opacity = 0.8;
                row.MouseLeave += (s, e) => row.Opacity = 1;
                sp.Children.Add(row);
            }
            // what's next: the next event, and who's online
            var c = S.Community;
            var ev = NextEvent();
            var next = new DockPanel { Margin = new Thickness(0, 2, 0, 0), Cursor = Cursors.Hand, Background = Brushes.Transparent };
            next.MouseLeftButtonUp += (s, e) => Shell.Navigate("community");
            if (c != null && c.Online >= 0)
            {
                var online = Ui.Row(7, Ui.Dot(Ui.Green), Ui.T($"{c.Online:N0} online", 12.5, Ui.Soft)).M(12, 0);
                DockPanel.SetDock(online, Dock.Right);
                next.Children.Add(online);
            }
            next.Children.Add(Ui.Row(8, Ui.Glyph("", 12, Ui.RedHi),
                ev == null ? Ui.T("Events and playtests are on our Discord", 12.5, Ui.Soft)
                           : Ui.T(ev.Live ? $"Live now: {ev.Name}" : $"Next: {ev.Name} · {Ui.In(ev.Start)}", 12.5, ev.Live ? Ui.Text : Ui.Soft)));
            sp.Children.Add(Ui.Divider(0, 10));
            sp.Children.Add(next);
            return Ui.Card(sp, new Thickness(18, 14, 18, 14), "#D9181214");
        }

        /// <summary>Moves the download bar and its text on the featured game, without redrawing the page.</summary>
        public override void Progress()
        {
            if (bar == null || S.JobProgress == null) return;
            var p = S.JobProgress;
            var f = p.Total > 0 ? Math.Min(1, (double)p.Done / p.Total) : 0;
            Ui.SetProgress(bar, p.Stage == "install" ? 1 : f);
            barText.Text = p.Stage == "download" ? $"Downloading · {f * 100:0}% · {PcGames.Size(p.Done)} of {PcGames.Size(p.Total)}"
                : p.Stage == "verify" ? $"Checking the download · {f * 100:0}%" : "Installing…";
        }

        /// <summary>Removes Discord formatting marks (bold, underline, code ticks, custom emoji) from a text, for plain one-line uses.</summary>
        public static string Clean(string s) => System.Text.RegularExpressions.Regex.Replace(s ?? "", @"\*\*|__|`|<a?:\w+:\d+>", "").Trim();

        /// <summary>A title without the emoji it starts with (Windows 10 can't draw all of them, and the headline font has none).</summary>
        public static string Title(string s) => System.Text.RegularExpressions.Regex.Replace(Clean(s), @"^[^\p{L}\p{N}""'(\[]+", "").Trim();
    }
}
