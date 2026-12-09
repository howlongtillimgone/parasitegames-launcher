using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ParasiteGames.Launcher.Core;

// NewsPage.cs: the News page. A list of cards (newest first, up to 40) with filter pills on top (All / RNG Quest /
// Blackthorn / Launcher). Each card has the game and kind tags, the date, a title, the text as Discord-style markup
// (long ones are cut short with "Read more") and a picture on the right when the post has one.
namespace ParasiteGames.Launcher.UI
{
    /// <summary>News: RNG Quest's updates, announcements, sneak peeks, launcher releases and (testers) Blackthorn's build notes.</summary>
    public class NewsPage : Page
    {
        string filter = "all";   // "all", a game key, or "launcher"

        /// <summary>A news item to open on (from the home page or a game's News tab). It is expanded and scrolled into view on the next draw, then cleared.</summary>
        public string FocusId;
        readonly HashSet<string> open = new HashSet<string>();   // ids of the long items the player has expanded
        ScrollViewer scroller;

        /// <param name="shell">The window that shows the page.</param>
        public NewsPage(MainWindow shell) : base(shell) { }

        /// <inheritdoc/>
        public override string Key => "news";

        /// <inheritdoc/>
        public override double Darkness => 0.84;

        /// <inheritdoc/>
        public override double Veins => 0.3;

        // The filter, the list of news ids (so a new post redraws), which cards are expanded, and whether we are online
        // (the empty-list message depends on it). This page doesn't use AccessSig: it doesn't depend on access.
        protected override string Signature() => $"{filter}|{string.Join(",", S.News.Select(n => n.Id))}|{string.Join(",", open)}|{S.Online}";

        protected override void Build(bool entering)
        {
            Margin = new Thickness(56, 26, 40, 0);
            // Coming here to read one item: show every item (so it isn't filtered out) and expand it.
            if (FocusId != null) { open.Add(FocusId); filter = "all"; }
            var pills = Ui.Row(0, Pill("all", "All"), Pill("rngquest", "RNG Quest"), Pill("blackthorn", "Blackthorn"), Pill("launcher", "Launcher"));
            pills.VerticalAlignment = VerticalAlignment.Bottom;
            var root = new DockPanel();
            var head = Header("News", "Updates, announcements and what's coming", pills);
            head.Margin = new Thickness(0, 0, 16, 18);
            DockPanel.SetDock(head, Dock.Top);
            root.Children.Add(head);
            var list = new StackPanel { MaxWidth = 1000, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 16, 30) };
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

        // One news card. Columns: a 4 px stripe in the item's colour, the text, and (if it has one) a 280 px picture.
        FrameworkElement Card(NewsItem n)
        {
            var expanded = open.Contains(n.Id);
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            if (n.Image != null) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(280) });
            grid.Children.Add(new Border { Background = Ui.B(n.Accent), CornerRadius = new CornerRadius(8, 0, 0, 8) });
            var body = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
            body.Children.Add(Ui.Row(8, Ui.Chip(null, n.GameLabel, n.Accent), Ui.Chip(null, n.KindLabel, "#CFC6BE"),
                                     Ui.T(Ui.Ago(n.Date) + " · " + n.Date.ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture), 12, Ui.Dim)
                                       .M(4, 3)));
            var title = Ui.T(HomePage.Title(n.Title), 25, "#FFFFFF", Ui.Oswald, wrap: true);
            title.Margin = new Thickness(0, 10, 0, 8);
            body.Children.Add(title);
            var text = Ui.Rich(n.Body, 13.5, "#C9C0B9", 21);
            // A long post (over 420 characters or 6 line breaks) is shown cut off at 128 px, fading out at the bottom,
            // until "Read more" is clicked. The fade is an opacity mask: fully visible down to 60% of the box's height,
            // then fading to transparent at the bottom.
            var long_ = (n.Body ?? "").Length > 420 || (n.Body ?? "").Count(c => c == '\n') > 6;
            if (long_ && !expanded) body.Children.Add(new Border { Child = text, MaxHeight = 128, ClipToBounds = true,
                                                                   OpacityMask = new LinearGradientBrush(Colors.White, Colors.Transparent, 90) { StartPoint = new Point(0, 0.6), EndPoint = new Point(0, 1) } });
            else body.Children.Add(text);
            // Under the text: expand/collapse (toggles this id in "open" and redraws) and a link to the Discord post.
            var links = Ui.Row(6,
                long_ ? Ui.Btn("LinkButton", expanded ? "Show less" : "Read more", () => { if (!open.Remove(n.Id)) open.Add(n.Id); Refresh(true); }) : null,
                n.Url != null ? Ui.Btn("LinkButton", Ui.IconText("", "Open in Discord", 12), () => S.OpenUrl(n.Url)) : null);
            if (links.Children.Count > 0) body.Children.Add(links.M(-6, 8));
            Grid.SetColumn(body, 1);
            grid.Children.Add(body);
            if (n.Image != null)
            {
                var pic = new Border { Margin = new Thickness(0, 18, 18, 18), CornerRadius = new CornerRadius(6), Height = 158, VerticalAlignment = VerticalAlignment.Top, Background = Ui.B("#1A1414") };
                Grid.SetColumn(pic, 2);
                grid.Children.Add(pic);
                // The box is shown at once (dark) and the picture fills it when it has downloaded.
                LoadInto(pic, n.Image);
            }
            var card = Ui.Card(grid, new Thickness(0), "#D0120E0E");
            card.Margin = new Thickness(0, 0, 0, 16);
            return card;
        }

        // Fetches a picture (cached, about 560 px wide) and paints it into the box. async void because nobody waits for
        // it: if the download fails the box simply stays dark.
        static async void LoadInto(Border b, string url)
        {
            var img = await Images.Get(url, 560);
            if (img != null) b.Background = new ImageBrush(img) { Stretch = Stretch.UniformToFill };
        }

        // A filter pill: sets the filter and redraws.
        Button Pill(string key, string text) => Ui.Pill(text, filter == key, () => { filter = key; Refresh(true); });
    }
}
