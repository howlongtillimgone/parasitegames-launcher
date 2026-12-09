using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ParasiteGames.Launcher.Core;

// CommunityPage.cs: the Community page, in the gold (RNG Quest) look. A 3 x 2 grid of cards:
//   top row:    the server (members, online) | the world boss countdown | the weekly challenge
//   bottom row: Discord events (one column) | live drops (two columns)
// Its data (S.Community) comes from the bot; the page shows a message until it has arrived.
namespace ParasiteGames.Launcher.UI
{
    /// <summary>Community: the Discord server, its events, RNG Quest's world boss clock, the live drops and the weekly challenge.</summary>
    public class CommunityPage : Page
    {
        // The world boss card's live parts, set up in Build and counted down by Tick().
        TextBlock bossBig, bossSmall;
        StackPanel bossList;

        /// <param name="shell">The window that shows the page.</param>
        public CommunityPage(MainWindow shell) : base(shell) { }

        /// <inheritdoc/>
        public override string Key => "community";

        /// <summary>RNG Quest's art (the page is about its world boss and drops), or the default picture if the game isn't in the list.</summary>
        public override ImageSource BackdropImage => S.Find("rngquest")?.Hero ?? base.BackdropImage;

        /// <inheritdoc/>
        public override double Darkness => 0.8;

        /// <inheritdoc/>
        public override double Veins => 0.32;

        /// <summary>Always the gold look.</summary>
        public override string Theme => "gold";

        /// <summary>RNG Quest's lobby music.</summary>
        public override string Music => "rngquest";

        // Redraw when the member or online count, an event, a drop or the challenge changes. The boss countdown is
        // not in here: Tick() moves it every second without a redraw.
        protected override string Signature()
        {
            var c = S.Community;
            return c == null ? "none" + S.Online : $"{c.Members}|{c.Online}|{string.Join(",", c.Events.Select(e => e.Name + e.Start))}|{string.Join(",", c.Drops.Select(d => d.Id))}|{c.Challenge?.Id}";
        }

        protected override void Build(bool entering)
        {
            Margin = new Thickness(56, 26, 56, 28);
            // c is null until the first answer from the bot has come in.
            var c = S.Community;
            var join = Ui.Btn("DiscordButton", Ui.IconText("", "JOIN THE SERVER", 13), () => S.OpenUrl(c?.Invite ?? S.Invite));
            join.Padding = new Thickness(20, 0, 20, 0);
            join.Height = 42;
            join.VerticalAlignment = VerticalAlignment.Bottom;
            var root = new DockPanel();
            var head = Header("Community", c != null ? $"{c.Server} on Discord · {c.Members:N0} members" : "The ParasiteGames Discord server", join);
            DockPanel.SetDock(head, Dock.Top);
            root.Children.Add(head);
            // No data yet: just the header and a line saying why (still loading, or no connection).
            if (c == null)
            {
                root.Children.Add(Ui.T(S.Online ? "Loading…" : "Can't reach ParasiteGames right now.", 15, Ui.Soft));
                Children.Add(root);
                return;
            }
            // Three equal columns; the first row is as tall as its cards need, the second row takes the rest and scrolls inside.
            var grid = new Grid();
            for (var i = 0; i < 3; i++) grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition());

            // the server
            var server = Ui.Stack(
                Ui.Label("The server"),
                Ui.Row(30,
                    Ui.Stack(Ui.T(c.Members.ToString("N0"), 40, "#FFFFFF", Ui.Oswald), Ui.Label("Members")),
                    c.Online >= 0 ? Ui.Stack(Ui.Row(8, Ui.Dot(Ui.Green, 9), Ui.T(c.Online.ToString("N0"), 40, "#FFFFFF", Ui.Oswald)), Ui.Label("Online now")) : null).M(0, 8));
            Place(grid, Ui.Card(server), 0, 0, entering, 0);

            // the world boss clock: a big countdown, a line under it, and the next few spawn times as small chips.
            // The texts are filled in by Tick(), which is called right after the card is made.
            bossBig = Ui.T("", 40, "#FFFFFF", Ui.Oswald);
            bossSmall = Ui.T("", 12.5, Ui.Soft);
            bossList = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            var boss = Ui.Stack(Ui.Row(8, Ui.Glyph("", 12, Ui.Gold), Ui.Label("RNG Quest · world boss")), bossBig.M(0, 6), bossSmall, bossList);
            Place(grid, Ui.Card(boss), 1, 0, entering, 60);
            Tick();

            // the weekly challenge
            var ch = c.Challenge;
            var challenge = Ui.Stack(Ui.Row(8, Ui.Glyph("", 12, Ui.Red), Ui.Label("Weekly challenge")),
                                     ch != null ? Ui.T(HomePage.Title(ch.Title), 20, "#FFFFFF", Ui.Oswald, wrap: true).M(0, 8, 0, 4) : Ui.T("No challenge this week yet.", 13.5, Ui.Soft).M(0, 8),
                                     ch != null ? Ui.Rich(Trim(ch.Body, 260), 13, "#C9C0B9", 20) : null,
                                     ch?.Url != null ? Ui.Btn("LinkButton", Ui.IconText("", "Open in Discord", 12), () => S.OpenUrl(ch.Url)).M(-6, 6) : null);
            Place(grid, Ui.Card(challenge), 2, 0, entering, 120);

            // events: the next five. A "Live now" tag if it has started, else how long until it starts. Clicking a row opens the event in Discord.
            var events = new StackPanel();
            events.Children.Add(Ui.Label("Events").M(0, 0, 0, 10));
            if (c.Events.Count == 0) events.Children.Add(Ui.T("No events planned right now.", 13.5, Ui.Soft));
            foreach (var e in c.Events.Take(5))
            {
                var row = new StackPanel { Margin = new Thickness(0, 0, 0, 14), Cursor = e.Url != null ? Cursors.Hand : null, Background = Brushes.Transparent };
                row.Children.Add(Ui.Row(8, e.Live ? Ui.Chip("", "Live now", Ui.Green) : Ui.Chip(null, Ui.In(e.Start), Ui.Gold),
                                        Ui.T(Ui.When(e.Start), 12, Ui.Dim).M(0, 3)));
                row.Children.Add(Ui.T(e.Name, 17, "#FFFFFF", Ui.Oswald, wrap: true).M(0, 6, 0, 2));
                if (!string.IsNullOrEmpty(e.About)) row.Children.Add(Ui.T(Trim(e.About, 160), 12.5, Ui.Soft, wrap: true));
                row.Children.Add(Ui.T((e.Where != null ? e.Where + " · " : "") + $"{e.Interested} interested", 11.5, Ui.Dim).M(0, 3));
                if (e.Url != null) row.MouseLeftButtonUp += (s, x) => S.OpenUrl(e.Url);
                events.Children.Add(row);
            }
            Place(grid, Ui.Card(Scroll(events)), 0, 1, entering, 160);

            // live drops: the eight latest rare drops from RNG Quest, newest first, with how long ago on the right
            var drops = new StackPanel();
            drops.Children.Add(Ui.Label("Live drops · RNG Quest").M(0, 0, 0, 10));
            if (c.Drops.Count == 0) drops.Children.Add(Ui.T("Nothing rare yet today.", 13.5, Ui.Soft));
            foreach (var d in c.Drops.Take(8))
            {
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
                var when = Ui.T(Ui.Ago(d.Date), 11.5, Ui.Dim);
                DockPanel.SetDock(when, Dock.Right);
                row.Children.Add(when);
                row.Children.Add(Ui.Stack(Ui.T(HomePage.Title(d.Title), 14.5, Ui.Gold, Ui.Oswald), Ui.Rich(Trim(d.Body, 140), 12.5, "#C9C0B9")));
                drops.Children.Add(row);
            }
            // The drops card spans the two right-hand columns. (The span is set before Place, which reads it for the right margin.)
            var dropsCard = Ui.Card(Scroll(drops));
            Grid.SetColumnSpan(dropsCard, 2);
            Place(grid, dropsCard, 1, 1, entering, 220);
            root.Children.Add(grid);
            Children.Add(root);
        }

        // Lets a card's content scroll when the card is shorter than it.
        static FrameworkElement Scroll(UIElement el) => new ScrollViewer { Content = el, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

        // Cuts a text to n characters and adds "..." if it was longer.
        static string Trim(string s, int n)
        {
            s = (s ?? "").Trim();
            return s.Length > n ? s.Substring(0, n).TrimEnd() + "…" : s;
        }

        // Puts a card in a grid cell with gutters between cards (9 px sideways, 18 px between rows) and none at the outer edges.
        static void Place(Grid grid, Border card, int col, int row, bool entering, int delay)
        {
            card.Margin = new Thickness(col == 0 ? 0 : 9, row == 0 ? 0 : 18, col == 2 || Grid.GetColumnSpan(card) > 1 ? 0 : 9, 0);
            Grid.SetColumn(card, col);
            Grid.SetRow(card, row);
            grid.Children.Add(card);
            if (entering) Ui.Enter(card, delay);
        }

        /// <summary>Once a second: counts down the world boss (or shows how long it stays out), and fills in the next spawn times once.</summary>
        public override void Tick()
        {
            if (bossBig == null) return;
            var c = S.Community;
            if (c != null && c.BossOut && c.BossOutUntil > DateTime.Now)
            {
                var left = c.BossOutUntil.Value - DateTime.Now;
                bossBig.Text = "OUT NOW" + (c.BossOutDuo ? " · DUO" : "");
                bossSmall.Text = $"For {(int)left.TotalMinutes}:{left.Seconds:00} more. Every server, together.";
            }
            else
            {
                // Between spawns: the bosses follow a fixed clock, so the next time is worked out here.
                var next = CommunityInfo.BossFrom(DateTime.UtcNow, 1)[0];
                var left = next.At - DateTime.Now;
                bossBig.Text = $"{(int)left.TotalMinutes}:{left.Seconds:00}";
                bossSmall.Text = next.Duo ? "until a DUO world boss (x1.5 rewards)" : $"until the next world boss, at {next.At:HH:mm}";
            }
            // The row of upcoming spawn times (the next one is already in the big text, so skip it) is filled only once per draw; duo spawns are gold.
            if (bossList.Children.Count == 0)
                foreach (var t in CommunityInfo.BossFrom(DateTime.UtcNow, 6).Skip(1))
                    bossList.Children.Add(new Border
                    {
                        Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(7, 2, 7, 3), CornerRadius = new CornerRadius(3),
                        Background = Ui.B(t.Duo ? "#40D4A52C" : "#22FFFFFF"), Child = Ui.T(t.At.ToString("HH:mm") + (t.Duo ? " duo" : ""), 11.5, t.Duo ? Ui.Gold : Ui.Soft),
                    });
        }
    }
}
