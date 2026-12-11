using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ParasiteGames.Launcher.Core;

// CommunityPage.cs: the Community page (1.8: the website's community and roadmap, in the studio's look). Two columns:
//   left (a third):      the server (members, online), then the next Discord events (they scroll)
//   right (two thirds):  what's coming: the studio roadmap, the same one the website shows (it scrolls), then the
//                        community showcase under it, when anyone has shared a picture
// The server and events come from S.Community; the roadmap and showcase from the bot's site routes (S.LoadSiteExtras).
// RNG Quest's world boss, weekly challenge and live drops were here until 1.8; RNG Quest is paused, so they're gone.
namespace ParasiteGames.Launcher.UI
{
    /// <summary>Community: the Discord server, its events, the studio roadmap and the community's shared pictures.</summary>
    public class CommunityPage : Page
    {
        /// <param name="shell">The window that shows the page.</param>
        public CommunityPage(MainWindow shell) : base(shell) { }

        /// <inheritdoc/>
        public override string Key => "community";

        // Redraw when the member or online count, an event, the roadmap or the showcase changes.
        protected override string Signature()
        {
            var c = S.Community;
            var road = S.Roadmap?.Obj("studio")?.Str("updated");
            var show = string.Join(",", S.Showcase?.Arr("items")?.Select(x => x.Str("id")) ?? Enumerable.Empty<string>());
            return (c == null ? "none" + S.Online : $"{c.Members}|{c.Online}|{string.Join(",", c.Events.Select(e => e.Name + e.Start + e.Live))}") + "|" + road + "|" + show + "|" + PlayingSig;
        }

        protected override void Build(bool entering)
        {
            Margin = new Thickness(56, 26, 56, 28);
            // The roadmap and showcase are fetched when the page opens (at most every 5 minutes); the page redraws when they arrive.
            if (entering) LoadExtras();
            // c is null until the first answer from the bot has come in.
            var c = S.Community;
            var join = Ui.Btn("DiscordButton", Ui.IconText("", "JOIN THE SERVER", 13), () => S.OpenUrl(c?.Invite ?? S.Invite));
            join.Padding = new Thickness(20, 0, 20, 0);
            join.Height = 42;
            var root = new DockPanel();
            var head = Header("Community", c != null ? $"{c.Server} on Discord · {c.Members:N0} members. Sneak peeks, playtests and a direct line to the developer."
                                                     : "The ParasiteGames Discord server: sneak peeks, playtests and a direct line to the developer.", join, "Join us");
            DockPanel.SetDock(head, Dock.Top);
            root.Children.Add(head);
            // No data yet: just the header and a line saying why (still loading, or no connection).
            if (c == null)
            {
                root.Children.Add(Ui.T(S.Online ? "Loading…" : "Can't reach ParasiteGames right now.", 15, Ui.Soft));
                Children.Add(root);
                return;
            }
            // Two columns (1 : 2), each a little grid of its own: on the left the server (as tall as it needs) over the events
            // (the rest, scrolling); on the right the roadmap (the rest, scrolling) over the showcase (as tall as its pictures).
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
            var left = new Grid { Margin = new Thickness(0, 0, 9, 0) };
            left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            left.RowDefinitions.Add(new RowDefinition());
            var right = new Grid { Margin = new Thickness(9, 0, 0, 0) };
            right.RowDefinitions.Add(new RowDefinition());
            right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetColumn(right, 1);
            grid.Children.Add(left);
            grid.Children.Add(right);

            // the server
            var server = Ui.Stack(
                Ui.Eyebrow("The server"),
                Ui.Row(34,
                    Ui.Stack(Ui.T(c.Members.ToString("N0"), 42, Ui.Text, Ui.Oswald), Ui.Label("Members")),
                    c.Online >= 0 ? Ui.Stack(Ui.Row(8, Ui.Dot(Ui.Green, 9), Ui.T(c.Online.ToString("N0"), 42, Ui.Text, Ui.Oswald)), Ui.Label("Online now")) : null).M(0, 10),
                PlayingLine() is string playing ? Ui.Row(8, Ui.Dot(Ui.Green, 8), Ui.T("Blackthorn · " + playing, 13, Ui.Text, wrap: true)).M(0, 14, 0, 0) : null,
                Ui.T("Testers get every Blackthorn build first. Everyone gets the news, the playtests and the events.", 13, Ui.Soft, wrap: true).M(0, 14, 0, 0));
            Place(left, Ui.Card(server), 0, entering, 0);

            // events: the next three. A "Live now" tag if it has started, else how long until it starts. Clicking one opens it in Discord.
            var events = new StackPanel();
            events.Children.Add(Ui.Eyebrow("Events").M(0, 0, 0, 12));
            var upcoming = c.Events.Where(e => e.Live || e.Start > DateTime.Now || e.End > DateTime.Now).Take(3).ToList();
            if (upcoming.Count == 0) events.Children.Add(Ui.T("No events planned right now. They're announced in the Discord first.", 13.5, Ui.Soft, wrap: true));
            var first = true;
            foreach (var e in upcoming)
            {
                if (!first) events.Children.Add(Ui.Divider(4, 12));
                first = false;
                var row = new StackPanel { Cursor = e.Url != null ? Cursors.Hand : null, Background = Brushes.Transparent };
                row.Children.Add(Ui.Row(0, e.Live ? Ui.Chip("", "Live now", Ui.Green) : Ui.Chip(null, Ui.In(e.Start), Ui.GoldHi),
                                        Ui.T(Ui.When(e.Start), 12.5, Ui.Dim).M(4, 3)));
                row.Children.Add(Ui.T(e.Name, 19, Ui.Text, Ui.Oswald, wrap: true).M(0, 8, 0, 2));
                if (!string.IsNullOrEmpty(e.About)) row.Children.Add(Ui.T(Trim(e.About, 180), 13, Ui.Soft, wrap: true));
                row.Children.Add(Ui.T((e.Where != null ? e.Where + " · " : "") + $"{e.Interested} interested", 12, Ui.Dim).M(0, 4));
                if (e.Url != null) row.MouseLeftButtonUp += (s, x) => S.OpenUrl(e.Url);
                events.Children.Add(row);
            }
            Place(left, Ui.Card(Scroll(events)), 1, entering, 120);

            // what's coming: the studio roadmap
            Place(right, Ui.Card(Roadmap(), new Thickness(26, 22, 16, 22)), 0, entering, 60);

            // the showcase: the community's shared pictures (only when there are some)
            var items = S.Showcase?.Arr("items") ?? new List<Dictionary<string, object>>();
            if (items.Count > 0) Place(right, Ui.Card(Showcase(items)), 1, entering, 180);

            root.Children.Add(grid);
            Children.Add(root);
        }

        // Fetches the roadmap and showcase, then redraws if they changed. async void: nobody waits for it, and a failure
        // keeps the "can't load" text.
        async void LoadExtras()
        {
            await S.LoadSiteExtras();
            Refresh();
        }

        // The studio roadmap, like the website's: a column per project (its name, one line about it, then what's being made
        // now, next and later; what's done is left out here), and the date it was updated.
        FrameworkElement Roadmap()
        {
            var sp = new StackPanel();
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 16) };
            var more = Ui.Btn("LinkButton", Ui.IconText("", "The full roadmap, and your ideas", 12.5), () => S.OpenUrl(Ui.Site + "/news/#roadmap"));
            DockPanel.SetDock(more, Dock.Right);
            head.Children.Add(more);
            head.Children.Add(Ui.Stack(Ui.Eyebrow("Roadmap"), Ui.Heading("What's coming, and when", 26).M(0, 6)));
            sp.Children.Add(head);
            var studio = S.Roadmap?.Obj("studio");
            var projects = studio?.Arr("projects") ?? new List<Dictionary<string, object>>();
            if (projects.Count == 0)
            {
                sp.Children.Add(Ui.T(S.Roadmap == null ? (S.Online ? "Loading the roadmap…" : "Can't reach ParasiteGames for the roadmap right now.") : "Nothing on the roadmap yet.", 13.5, Ui.Soft));
                return Scroll(sp);
            }
            var cols = new Grid();
            var shown = projects.Take(3).ToList();
            for (var i = 0; i < shown.Count; i++) cols.ColumnDefinitions.Add(new ColumnDefinition());
            for (var i = 0; i < shown.Count; i++)
            {
                var p = shown[i];
                var col = new StackPanel { Margin = new Thickness(i == 0 ? 0 : 16, 0, i == shown.Count - 1 ? 0 : 16, 0) };
                col.Children.Add(Ui.Heading(p.Str("name", "?"), 19));
                if (!string.IsNullOrEmpty(p.Str("summary"))) col.Children.Add(Ui.T(p.Str("summary"), 13, Ui.Soft, wrap: true).M(0, 6, 0, 12));
                foreach (var ph in p.Arr("phases") ?? new List<Dictionary<string, object>>())
                {
                    var status = ph.Str("status", "");
                    if (status == "done") continue;
                    var colour = status == "now" ? Ui.RedHi : status == "next" ? Ui.Gold : Ui.Dim;
                    col.Children.Add(Ui.Row(8, Ui.Dot(colour, 8),
                        Ui.T((ph.Str("name", "") + (ph.Str("season") != null ? " · " + ph.Str("season") : "")).ToUpperInvariant(), 13.5, Ui.Text, Ui.Oswald)).M(0, 4, 0, 4));
                    foreach (var it in Strings(ph.Get("items")))
                        col.Children.Add(Ui.T("•  " + it, 13, Ui.Body, wrap: true).M(16, 0, 0, 3));
                }
                Grid.SetColumn(col, i);
                cols.Children.Add(col);
            }
            sp.Children.Add(cols);
            if (studio.Str("updated") != null)
                sp.Children.Add(Ui.T($"Updated {studio.Str("updated")}. Times are rough seasons, not promises.", 12, Ui.Dim).M(0, 14, 0, 0));
            return Scroll(sp);
        }

        // The showcase strip: up to four pictures, each opening the picture viewer, and a link to the rest on the website.
        FrameworkElement Showcase(List<Dictionary<string, object>> items)
        {
            var sp = new StackPanel();
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
            var more = Ui.Btn("LinkButton", Ui.IconText("", "See it all on the website", 12.5), () => S.OpenUrl(Ui.Site + "/showcase/"));
            DockPanel.SetDock(more, Dock.Right);
            head.Children.Add(more);
            head.Children.Add(Ui.Eyebrow("Showcase").M(0, 4, 0, 0));
            sp.Children.Add(head);
            var gallery = items.Take(4).Select(x => new GalleryItem
            {
                Thumb = S.ShowcasePicture(x.Str("id")), Full = S.ShowcasePicture(x.Str("id")),
                Caption = (string.IsNullOrEmpty(x.Str("caption")) ? "" : x.Str("caption") + " · ") + "by " + x.Str("name", "someone"),
            }).ToList();
            var row = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Columns = 4, Height = 118 };
            for (var i = 0; i < gallery.Count; i++)
            {
                var k = i;
                var pic = new Border { CornerRadius = new CornerRadius(Ui.RS), Background = Ui.B(Ui.Panel2), Margin = new Thickness(0, 0, 10, 0), Cursor = Cursors.Hand,
                                       ToolTip = gallery[i].Caption };
                LoadInto(pic, gallery[i].Thumb);
                pic.MouseLeftButtonUp += (s, e) => Shell.ShowLightbox(gallery, k);
                row.Children.Add(pic);
            }
            sp.Children.Add(row);
            return sp;
        }

        // Fetches a picture (cached) and paints it into the box; the box stays dark if it can't be fetched.
        static async void LoadInto(Border b, string url)
        {
            var img = await Images.Get(url, 360);
            if (img != null) b.Background = new ImageBrush(img) { Stretch = Stretch.UniformToFill };
        }

        // A JSON list of strings (the roadmap's items), as strings; anything else gives nothing.
        static IEnumerable<string> Strings(object o) =>
            o is IEnumerable e && !(o is string) ? e.Cast<object>().Where(x => x != null).Select(x => x.ToString()) : Enumerable.Empty<string>();

        // Lets a card's content scroll when the card is shorter than it.
        static FrameworkElement Scroll(UIElement el) => new ScrollViewer { Content = el, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

        // Cuts a text to n characters and adds "..." if it was longer.
        static string Trim(string s, int n)
        {
            s = (s ?? "").Trim();
            return s.Length > n ? s.Substring(0, n).TrimEnd() + "…" : s;
        }

        // Puts a card in a row of one column's grid, with an 18 px gutter above every row but the first.
        static void Place(Grid grid, Border card, int row, bool entering, int delay)
        {
            card.Margin = new Thickness(0, row == 0 ? 0 : 18, 0, 0);
            Grid.SetRow(card, row);
            grid.Children.Add(card);
            if (entering) Ui.Enter(card, delay);
        }
    }
}
