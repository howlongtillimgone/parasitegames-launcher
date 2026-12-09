using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ParasiteGames.Launcher.Core;

// HomePage.cs: the Home page. The top half is the "featured game": its art fills the backdrop and its name, tags,
// stats and buttons sit over it (a carousel that turns by itself). The bottom strip has a card per game on the
// left, and on the right the latest news and what is live (players online, the next world boss).
namespace ParasiteGames.Launcher.UI
{
    /// <summary>Home: one game at a time, big, over the moving backdrop (it turns every few seconds), your games underneath,
    /// and the latest news with what's live in the community.</summary>
    public class HomePage : Page
    {
        int featured;                    // index into S.Families; may go below 0 or past the end: it is wrapped when used
        readonly DispatcherTimer turn;   // turns the carousel; only runs while the page is open (see Build and Hidden)
        bool hovering;                   // the mouse is over the featured game: don't turn under it
        Border bar;                      // the download bar on the featured game, null when it isn't downloading
        TextBlock barText;

        /// <param name="shell">The window that shows the page.</param>
        public HomePage(MainWindow shell) : base(shell)
        {
            // Every 11 s the next game is featured, unless the player is pointing at it, there is only one game,
            // or a download is running (the bar should not jump to another game).
            turn = new DispatcherTimer { Interval = TimeSpan.FromSeconds(11) };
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

        /// <inheritdoc/>
        public override double Veins => 0.5;

        /// <summary>RNG Quest is shown in the gold look, everything else in the horror look.</summary>
        public override string Theme => FeaturedFamily?.Key == "rngquest" ? "gold" : "horror";

        /// <summary>The music follows the game that was featured when the page opened (not each turn of the carousel).</summary>
        public override string Music => music;
        string music = "blackthorn";

        // Besides the common state: which game is featured, the three newest news ids and the online count.
        protected override string Signature() => AccessSig + "|" + featured + "|" + string.Join(",", S.News.Take(3).Select(n => n.Id)) + "|" + S.Community?.Online;

        // Features another game: moves the backdrop to its art and redraws at once.
        void Feature(int i)
        {
            featured = i;
            Shell.ShowBackdrop(this);
            Refresh(true);
        }

        /// <summary>Stops the carousel timer when the player leaves, so a page nobody sees isn't turning.</summary>
        public override void Hidden() => turn.Stop();

        protected override void Build(bool entering)
        {
            if (entering)
            {   // open on the game that needs you: an update waiting, a download going
                var want = S.Families.FindIndex(f => f.Editions.Any(g => S.JobGame == g.Key || S.ActionFor(g).Kind == ActionKind.Update));
                if (want >= 0) featured = want;
                music = FeaturedFamily?.Key == "rngquest" ? "rngquest" : "blackthorn";
            }
            Shell.ShowBackdrop(this);
            // Restart the carousel timer on every draw, so a manual change gets a full 11 seconds before it turns again.
            turn.Stop();
            turn.Start();
            var g = Featured;
            if (g == null) return;
            Margin = new Thickness(56, 0, 56, 28);
            // Two rows: the featured game takes all the space that is left, the bottom strip is as tall as its content.
            // (Children are cleared on redraw but RowDefinitions are not, so reset them here.)
            RowDefinitions.Clear();
            RowDefinitions.Add(new RowDefinition());
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // ---- the featured game ----
            // The text block hugs the bottom left of the top row. A transparent (not null) background makes the empty
            // gaps count for the mouse, so the carousel stays paused while the pointer is anywhere on it.
            var hero = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, MaxWidth = 820, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 30), Background = Brushes.Transparent };
            hero.MouseEnter += (s, e) => hovering = true;
            hero.MouseLeave += (s, e) => hovering = false;
            var a = S.ActionFor(g);
            var fam = FeaturedFamily;
            // Tags above the title: "Featured", where it plays, and one status tag (update ready / testers only / players now).
            var chips = Ui.Row(8,Ui.Chip("", "Featured", Ui.Red),
                               fam.Many ? Ui.Chip(fam.HasRoblox ? "" : "", string.Join(" · ", fam.Editions.Select(x => x.Entry.IsRoblox ? "Roblox" : x.Entry.IsXbox ? "Xbox" : "Windows").Distinct()), "#CFC6BE")
                               : Ui.Chip(g.Entry.IsRoblox ? "" : "", g.Entry.IsRoblox ? "Roblox" : g.Entry.IsXbox ? "Xbox · Developer Mode" : "Windows · " + (g.Entry.Subtitle ?? "PC"), "#CFC6BE"),
                               a.Kind == ActionKind.Update ? Ui.Chip("", "Update ready", Ui.Gold)
                               : g.Entry.TestersOnly && !S.HasAccess(g) ? Ui.Chip("", "Testers only", "#E05A50")
                               : g.Entry.IsRoblox && (g.Roblox?.Playing ?? 0) > 0 ? Ui.Chip("", $"{g.Roblox.Playing:N0} playing now", Ui.Green) : null);
            hero.Children.Add(chips.M(0, 0, 0, 14));
            var title = Ui.Heading(g.Name, 92);
            title.Effect = Ui.Shadow(30, 0.85);
            // Nudged left and down a few pixels: the big letters have side padding that would otherwise misalign them with the text below.
            title.Margin = new Thickness(-3, 0, 0, -4);
            hero.Children.Add(title);
            if (!string.IsNullOrEmpty(g.Entry.Tagline)) hero.Children.Add(Ui.T(g.Entry.Tagline, 19, "#DDD3CA", Ui.Elite, wrap: true).M(0, 0, 0, 0));
            // Stats: Roblox numbers for a Roblox game, installed / latest / download size for a PC build.
            var stats = new WrapPanel { Margin = new Thickness(0, 22, 0, 0) };
            if (g.Entry.IsRoblox && g.Roblox != null)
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
            if (fam.Many) hero.Children.Add(Ui.EditionPills(S, fam, g, x => { S.ChooseEdition(x); Feature(featured); }).M(0, 22, 0, 0));
            var buttons = Ui.Row(12, Ui.ActionButton(a, g.Entry.Accent, async () => await S.Do(g)),
                                 Ui.Btn("GhostButton", "VIEW GAME", () => Shell.OpenGame(g.Key)));
            buttons.Margin = new Thickness(0, 24, 0, 0);
            // the carousel: arrows and a mark for each game (the current one is longer and red)
            var dots = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(26, 0, 0, 0) };
            dots.Children.Add(Ui.Btn("LinkButton", Ui.Glyph("", 12, Ui.Soft), () => Feature(featured - 1), "Previous game"));
            for (var i = 0; i < Count; i++)
            {
                var k = i;   // a copy for the click handler (the loop variable changes)
                var on = ((featured % Count) + Count) % Count == i;
                var mark = new Border { Width = on ? 30 : 14, Height = 4, CornerRadius = new CornerRadius(2), Margin = new Thickness(4, 0, 4, 0),
                                        Background = Ui.B(on ? Ui.Red : "#4A3A3A"), Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center };
                mark.MouseLeftButtonUp += (s, e) => Feature(k);
                // The mark is only 4 px tall; the padded transparent border around it is the real click target.
                dots.Children.Add(new Border { Child = mark, Background = Brushes.Transparent, Padding = new Thickness(0, 8, 0, 8), Cursor = Cursors.Hand });
            }
            dots.Children.Add(Ui.Btn("LinkButton", Ui.Glyph("", 12, Ui.Soft), () => Feature(featured + 1), "Next game"));
            buttons.Children.Add(dots);
            hero.Children.Add(buttons);
            // A download or install on this game: a thin bar (a red fill over a dark track, 520 px) with a line of text.
            // Progress() moves it later without a redraw.
            if (S.JobGame == g.Key)
            {
                bar = new Border { Height = 4, CornerRadius = new CornerRadius(2), Background = Ui.B(Ui.Red), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
                barText = Ui.T("", 12.5, Ui.Soft);
                hero.Children.Add(Ui.Stack(barText.M(0, 18, 0, 6), new Grid { Width = 520, HorizontalAlignment = HorizontalAlignment.Left, Children = { new Border { Height = 4, CornerRadius = new CornerRadius(2), Background = Ui.B("#2A2020") }, bar } }));
                Progress();
            }
            else bar = null;
            SetRow(hero, 0);
            Children.Add(hero);
            // Only the first draw fades in; the carousel's redraws swap the text at once.
            if (entering) Ui.Enter(hero);

            // ---- underneath: your games, then the news and what's live ----
            // Left: the game cards (flexible width). Right: the news card (fixed 380 px).
            var bottom = new Grid { Height = 214 };
            bottom.ColumnDefinitions.Add(new ColumnDefinition());
            bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(380) });
            var games = new StackPanel();
            games.Children.Add(Ui.Label("Your games", Ui.Soft).M(2, 0, 0, 10));
            // the cards share the width (scaled to fit, so all of them always show)
            var row = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Columns = Math.Max(1, Count), Margin = new Thickness(0, 0, 4, 0), Height = 176 };   // (a fixed height: with only two cards they'd grow taller than the row)
            var n = 0;
            foreach (var x in S.Families)
            {
                var wrap = new Border { Child = new Viewbox { Child = Ui.GameCard(S, x, 300, 178, () => Shell.OpenGame(x.Key)), Stretch = Stretch.Uniform,
                                                              VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left },
                                        Margin = new Thickness(0, 0, 16, 0) };
                row.Children.Add(wrap);
                if (entering) Ui.Enter(wrap, 120 + 70 * n++);
            }
            games.Children.Add(row);
            bottom.Children.Add(games);
            var side = SidePanel();
            SetColumn(side, 1);
            bottom.Children.Add(side);
            if (entering) Ui.Enter(side, 300);
            SetRow(bottom, 1);
            Children.Add(bottom);
        }

        // The card on the right of the bottom strip: the three newest news items (click one to open it on the News
        // page), then a line with how many are online in the Discord server and the next world boss (click: Community).
        FrameworkElement SidePanel()
        {
            var sp = new StackPanel();
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var all = Ui.Btn("LinkButton", "All news", () => Shell.Navigate("news"));
            DockPanel.SetDock(all, Dock.Right);
            head.Children.Add(all);
            head.Children.Add(Ui.Label("Latest", Ui.Soft));
            sp.Children.Add(head);
            var items = S.News.Take(3).ToList();
            if (items.Count == 0) sp.Children.Add(Ui.T(S.Online ? "Nothing new yet." : "Can't reach ParasiteGames for the news.", 13, Ui.Dim).M(0, 4, 0, 10));
            foreach (var it in items)
            {
                // A news row: a coloured stripe (the kind's colour) on the left, then the title and a detail line.
                // The transparent background makes the whole row clickable, and it dims a little on hover.
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 10), Cursor = Cursors.Hand, Background = Brushes.Transparent };
                var bar = new Border { Width = 3, CornerRadius = new CornerRadius(1.5), Background = Ui.B(it.Accent), Margin = new Thickness(0, 2, 10, 2) };
                DockPanel.SetDock(bar, Dock.Left);
                row.Children.Add(bar);
                row.Children.Add(Ui.Stack(Ui.T(Title(it.Title), 14, Ui.Text, bold: false),
                                          Ui.T($"{it.GameLabel} · {it.KindLabel.ToLowerInvariant()} · {Ui.Ago(it.Date)}", 11.5, Ui.Dim)));
                row.MouseLeftButtonUp += (s, e) => Shell.Navigate("news", it.Id);
                row.MouseEnter += (s, e) => row.Opacity = 0.8;
                row.MouseLeave += (s, e) => row.Opacity = 1;
                sp.Children.Add(row);
            }
            // live: who's online, the next world boss
            var c = S.Community;
            var live = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0), Cursor = Cursors.Hand, Background = Brushes.Transparent };
            live.MouseLeftButtonUp += (s, e) => Shell.Navigate("community");
            if (c != null && c.Online >= 0) live.Children.Add(Ui.Row(7, Ui.Dot(Ui.Green), Ui.T($"{c.Online:N0} online in the server", 12.5, Ui.Soft)).M(0, 0, 18));
            // The boss text is filled in (and counted down) by Tick(); Tick() is called once below so it isn't empty for a second.
            bossLine = Ui.T("", 12.5, Ui.Soft);
            live.Children.Add(Ui.Row(7, Ui.Glyph("", 12, Ui.Gold), bossLine));
            sp.Children.Add(live);
            Tick();
            return Ui.Card(sp, new Thickness(18, 14, 18, 14), "#B0110D0D");
        }

        TextBlock bossLine;

        /// <summary>Once a second: updates the world boss line (out now, or a countdown to the next one).</summary>
        public override void Tick()
        {
            if (bossLine == null) return;
            var c = S.Community;
            if (c != null && c.BossOut && c.BossOutUntil > DateTime.Now) { bossLine.Text = $"World boss out now{(c.BossOutDuo ? " (duo!)" : "")}"; return; }
            // The bosses come on a fixed clock, so the next one is worked out locally (no request needed).
            var next = CommunityInfo.BossFrom(DateTime.UtcNow, 1)[0];
            var left = next.At - DateTime.Now;
            bossLine.Text = $"{(next.Duo ? "Duo world boss" : "World boss")} in {(int)left.TotalMinutes}:{left.Seconds:00}";
        }

        /// <summary>Moves the download bar and its text on the featured game, without redrawing the page.</summary>
        public override void Progress()
        {
            if (bar == null || S.JobProgress == null) return;
            var p = S.JobProgress;
            var f = p.Total > 0 ? Math.Min(1, (double)p.Done / p.Total) : 0;
            bar.Width = 520 * (p.Stage == "install" ? 1 : f);
            barText.Text = p.Stage == "download" ? $"Downloading · {f * 100:0}% · {PcGames.Size(p.Done)} of {PcGames.Size(p.Total)}"
                : p.Stage == "verify" ? $"Checking the download · {f * 100:0}%" : "Installing…";
        }

        /// <summary>Removes Discord formatting marks (bold, underline, code ticks, custom emoji) from a text, for plain one-line uses.</summary>
        public static string Clean(string s) => System.Text.RegularExpressions.Regex.Replace(s ?? "", @"\*\*|__|`|<a?:\w+:\d+>", "").Trim();

        /// <summary>A title without the emoji it starts with (Windows 10 can't draw all of them, and the headline font has none).</summary>
        public static string Title(string s) => System.Text.RegularExpressions.Regex.Replace(Clean(s), @"^[^\p{L}\p{N}""'(\[]+", "").Trim();
    }
}
