using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ParasiteGames.Launcher.Core;

// NewsPage.cs: the News page (1.8: the website's news cards). A list of cards (newest first, up to 40) with filter pills
// on top (All / Blackthorn / RNG Quest / Launcher / Studio). Each card has a picture on the left (the post's own, else its
// game's art), then the game and kind tags with the date, a title, and the text as Discord-style markup (long ones are
// cut short with "Read more").
namespace ParasiteGames.Launcher.UI
{
    /// <summary>News: announcements, sneak peeks, RNG Quest's updates, launcher releases and (testers) Blackthorn's build notes.</summary>
    public class NewsPage : Page
    {
        string filter = "all";   // "all", a game key, "launcher" or "studio"

        /// <summary>A news item to open on (from the home page or a game's News tab). It is expanded and scrolled into view on the next draw, then cleared.</summary>
        public string FocusId;
        readonly HashSet<string> open = new HashSet<string>();   // ids of the long items the player has expanded
        ScrollViewer scroller;

        /// <param name="shell">The window that shows the page.</param>
        public NewsPage(MainWindow shell) : base(shell) { }

        /// <inheritdoc/>
        public override string Key => "news";

        // The filter, the list of news ids (so a new post redraws), which cards are expanded, and whether we are online
        // (the empty-list message depends on it). This page doesn't use AccessSig: it doesn't depend on access.
        protected override string Signature() => $"{filter}|{string.Join(",", S.News.Select(n => n.Id))}|{string.Join(",", open)}|{S.Online}";

        protected override void Build(bool entering)
        {
            Margin = new Thickness(56, 26, 40, 0);
            // Coming here to read one item: show every item (so it isn't filtered out) and expand it.
            if (FocusId != null) { open.Add(FocusId); filter = "all"; }
            var pills = Ui.Row(0, Pill("all", "All"), Pill("blackthorn", "Blackthorn"), Pill("rngquest", "RNG Quest"), Pill("launcher", "Launcher"), Pill("studio", "Studio"));
            var root = new DockPanel();
            var head = Header("News", "Updates, announcements and what's coming, from the studio and our Discord.", pills, "From the studio");
            head.Margin = new Thickness(0, 0, 16, 22);
            DockPanel.SetDock(head, Dock.Top);
            root.Children.Add(head);
            var list = new StackPanel { MaxWidth = 1060, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 16, 30) };
            // "Blackthorn" covers both of its feeds (the Roblox preview and the PC build notes, whose game keys start with "blackthorn").
            var items = S.News.Where(n => filter == "all" || n.Game == filter || (filter == "blackthorn" && n.Game.StartsWith("blackthorn"))).ToList();
            if (items.Count == 0)
                list.Children.Add(Ui.T(S.News.Count == 0 && !S.Online ? "Can't reach ParasiteGames for the news right now." : "Nothing here yet.", 15, Ui.Soft));
            FrameworkElement focusCard = null;
            var i = 0;
            foreach (var n in items.Take(40))
            {
                var card = Card(n);
                list.Children.Add(card);
                if (n.Id == FocusId) focusCard = card;
                // Only the first six cards animate in (50 ms apart): the rest are off-screen anyway.
                if (entering && i < 6) Ui.Enter(card, 50 * i);
                i++;
            }
            scroller = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            root.Children.Add(scroller);
            Children.Add(root);
            // Looking at the page counts as reading: this clears the NEWS badge in the top bar.
            S.MarkNewsSeen();
            // Scrolling needs the layout to have run, so wait until the page has loaded (BringIntoView does nothing before that).
            if (focusCard != null)
                Dispatcher.BeginInvoke(new System.Action(() => focusCard.BringIntoView(new Rect(0, 0, 10, 400))), System.Windows.Threading.DispatcherPriority.Loaded);
            FocusId = null;
        }

        // One news card. Columns: the picture (300 px, the card's full height) and the text.
        FrameworkElement Card(NewsItem n)
        {
            var expanded = open.Contains(n.Id);
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            var pic = Picture(n, double.NaN, double.NaN, new CornerRadius(Ui.RM - 1, 0, 0, Ui.RM - 1));
            pic.MinHeight = 168;
            grid.Children.Add(pic);
            var body = new StackPanel { Margin = new Thickness(26, 20, 26, 20) };
            body.Children.Add(Ui.Row(0, Ui.Chip(null, n.GameLabel, n.Accent), Ui.Chip(null, n.KindLabel, Ui.Neutral),
                                     Ui.T(Ui.Ago(n.Date) + " · " + n.Date.ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture), 12.5, Ui.Dim)
                                       .M(4, 3)));
            var title = Ui.T(HomePage.Title(n.Title), 25, Ui.Text, Ui.Oswald, wrap: true);
            title.Margin = new Thickness(0, 12, 0, 8);
            body.Children.Add(title);
            var text = Ui.Rich(n.Body, 14, Ui.Body, 22);
            // A long post (over 420 characters or 6 line breaks) is shown cut off at 132 px, fading out at the bottom,
            // until "Read more" is clicked. The fade is an opacity mask: fully visible down to 60% of the box's height,
            // then fading to transparent at the bottom.
            var long_ = (n.Body ?? "").Length > 420 || (n.Body ?? "").Count(c => c == '\n') > 6;
            if (long_ && !expanded) body.Children.Add(new Border { Child = text, MaxHeight = 132, ClipToBounds = true,
                                                                   OpacityMask = new LinearGradientBrush(Colors.White, Colors.Transparent, 90) { StartPoint = new Point(0, 0.6), EndPoint = new Point(0, 1) } });
            else body.Children.Add(text);
            // Under the text: expand/collapse (toggles this id in "open" and redraws) and a link to the Discord post.
            var links = Ui.Row(6,
                long_ ? Ui.Btn("LinkButton", expanded ? "Show less" : "Read more", () => { if (!open.Remove(n.Id)) open.Add(n.Id); Refresh(true); }) : null,
                n.Url != null ? Ui.Btn("LinkButton", Ui.IconText("", "Open in Discord", 12.5), () => S.OpenUrl(n.Url)) : null);
            if (links.Children.Count > 0) body.Children.Add(links.M(-7, 10));
            Grid.SetColumn(body, 1);
            grid.Children.Add(body);
            var card = Ui.Card(grid, new Thickness(0));
            card.Margin = new Thickness(0, 0, 0, 18);
            // hover: the edge lights up a little (the website's cards do the same)
            card.MouseEnter += (s, e) => card.BorderBrush = Ui.B("#5A4A4C");
            card.MouseLeave += (s, e) => card.BorderBrush = Ui.B(Ui.Line);
            return card;
        }

        // The game art bundled with the launcher, decoded small once and kept (news pictures for posts without their own).
        static readonly Dictionary<string, ImageSource> Fallbacks = new Dictionary<string, ImageSource>();
        static ImageSource Fallback(string file)
        {
            if (!Fallbacks.TryGetValue(file, out var img)) Fallbacks[file] = img = Images.Bundled(file, 640);
            return img;
        }

        /// <summary>
        /// A news item's picture in a rounded box: the post's own picture when it has one (downloaded and cached, filled in when
        /// it arrives), else its game's art; launcher and studio posts without one get the studio's emblem on a dark panel.
        /// </summary>
        /// <param name="w">Width, or NaN to fill the space it's given.</param>
        /// <param name="h">Height, or NaN to fill the space it's given.</param>
        public static Border Picture(NewsItem n, double w, double h, CornerRadius radius)
        {
            var b = new Border { CornerRadius = radius, Background = Ui.B(Ui.Panel2), ClipToBounds = true };
            if (!double.IsNaN(w)) b.Width = w;
            if (!double.IsNaN(h)) b.Height = h;
            var art = n.Game == "rngquest" ? "hero_rngquest.jpg" : n.Game.StartsWith("blackthorn") ? "hero_blackthorn-pc.jpg" : null;
            if (art != null) b.Background = new ImageBrush(Fallback(art)) { Stretch = Stretch.UniformToFill };
            else b.Child = new Image { Source = Fallback("emblem.png"), Width = double.IsNaN(h) ? 76 : h * 0.6, Opacity = 0.75, OpacityMask = Ui.RoundMask(),
                                       HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            if (n.Image != null) LoadInto(b, n.Image);
            return b;
        }

        // Fetches a picture (cached, about 600 px wide) and paints it into the box. async void because nobody waits for
        // it: if the download fails the box keeps its game art.
        static async void LoadInto(Border b, string url)
        {
            var img = await Images.Get(url, 600);
            if (img == null) return;
            b.Child = null;
            b.Background = new ImageBrush(img) { Stretch = Stretch.UniformToFill };
        }

        // A filter pill: sets the filter and redraws.
        Button Pill(string key, string text) => Ui.Pill(text, filter == key, () => { filter = key; Refresh(true); });
    }
}
