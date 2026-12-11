using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using ParasiteGames.Launcher.Core;

// LibraryPage.cs: the Library page. Every game as one big picture card with its button (Play, Install, Update,
// Testers only) and its line underneath, with filter pills on top (All / Roblox / Windows / Installed).
// 1.8: the website's picture cards, two to a row at the smallest window size.
namespace ParasiteGames.Launcher.UI
{
    /// <summary>Library: every game as a big card with its button (one card per game, whatever editions it has), filtered by where it plays.</summary>
    public class LibraryPage : Page
    {
        // The active filter pill: "all", "roblox", "pc" or "installed".
        string filter = "all";

        /// <param name="shell">The window that shows the page.</param>
        public LibraryPage(MainWindow shell) : base(shell) { }

        /// <inheritdoc/>
        public override string Key => "library";

        /// <summary>A little darker than the default so the cards stand out.</summary>
        public override double Darkness => 0.84;

        // The filter is part of the signature, although a click on a pill forces a redraw anyway.
        protected override string Signature() => AccessSig + "|" + filter;

        protected override void Build(bool entering)
        {
            Margin = new Thickness(56, 26, 56, 28);
            var pills = Ui.Row(0, Pill("all", "All"), Pill("roblox", "Roblox"), Pill("pc", "Windows"), Pill("installed", "Installed"));
            pills.VerticalAlignment = VerticalAlignment.Bottom;
            var list = S.Families.Where(f => filter == "all" || (filter == "roblox" && f.HasRoblox) || (filter == "pc" && f.HasPc)
                                             || (filter == "installed" && f.Editions.Any(g => g.Entry.IsPc && PcGames.Detect(g.Entry.Install) != null || g.Entry.IsXbox && S.XboxInstalled != null))).ToList();
            // Header on top (docked), the cards fill the rest in a scrolling wrap panel.
            var root = new DockPanel();
            var head = Header("Library", $"{S.Families.Count} game{(S.Families.Count == 1 ? "" : "s")} from ParasiteGames, on Windows, Xbox and Roblox.", pills, "Your games");
            DockPanel.SetDock(head, Dock.Top);
            root.Children.Add(head);
            var wrap = new WrapPanel();
            var n = 0;
            foreach (var f in list)
            {
                // The card, then the game's line under it (the website's picture cards have their text below the picture too).
                var g = S.EditionFor(f);
                var card = Ui.Stack(Ui.GameCard(S, f, 480, 290, () => Shell.OpenGame(f.Key), withAction: true),
                                    string.IsNullOrEmpty(g?.Entry.Tagline) ? null : Ui.T(g.Entry.Tagline, 13.5, Ui.Soft, wrap: true).M(4, 12, 4, 0));
                card.Width = 480;
                card.Margin = new Thickness(0, 0, 24, 28);
                wrap.Children.Add(card);
                // On first open the cards rise in one after another (60 ms apart); on a redraw they just appear.
                if (entering) Ui.Enter(card, 60 * n++);
            }
            if (list.Count == 0)
                wrap.Children.Add(Ui.T(filter == "installed" ? "No games installed yet. Roblox games play straight from Roblox." : "Nothing here.", 15, Ui.Soft));
            // 1.8: what's coming from the studio (the website's "More from the studio"), under the games, on the All filter.
            var all = Ui.Stack(wrap);
            if (filter == "all")
            {
                all.Children.Add(Ui.Eyebrow("Coming soon").M(0, 10, 0, 14));
                var soon = new WrapPanel();
                foreach (var c in Studio.Soon)
                {
                    var card = Ui.Stack(ComingCard(c, Shell, S, 330, 186), Ui.T(c.Text, 13, Ui.Soft, wrap: true).M(4, 10, 4, 0));
                    card.Width = 330;
                    card.Margin = new Thickness(0, 0, 20, 24);
                    soon.Children.Add(card);
                    if (entering) Ui.Enter(card, 60 * n++);
                }
                all.Children.Add(soon);
            }
            root.Children.Add(new ScrollViewer { Content = all, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 4, 0, 0) });
            Children.Add(root);
        }

        /// <summary>
        /// A coming-soon card (1.8): its picture, a dark fade, its tag and its name. A click opens what it's about: a game's tab
        /// (Chapter Four: Blackthorn's chapters) or a page on the website.
        /// </summary>
        public static FrameworkElement ComingCard(Studio.Coming c, MainWindow shell, LauncherState s, double w, double h)
        {
            var root = new Grid { Width = w, Height = h, Cursor = Cursors.Hand };
            root.Clip = new RectangleGeometry(new Rect(0, 0, w, h), Ui.RM, Ui.RM);
            var art = new Border { Background = new ImageBrush(Images.Bundled(c.Picture, 640)) { Stretch = Stretch.UniformToFill },
                                   RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(1, 1) };
            root.Children.Add(art);
            root.Children.Add(new Rectangle
            {
                Fill = new LinearGradientBrush(new GradientStopCollection
                {
                    new GradientStop(Color.FromArgb(0x20, 11, 8, 9), 0), new GradientStop(Color.FromArgb(0x30, 11, 8, 9), 0.35),
                    new GradientStop(Color.FromArgb(0xF2, 11, 8, 9), 0.95),
                }, 90),
            });
            var words = Ui.Stack(Ui.Chip(null, c.Tag, c.TagColour).M(0, 0, 0, 8), Ui.T(c.Title.ToUpperInvariant(), 24, Ui.Text, Ui.Oswald, bold: true));
            ((FrameworkElement)words.Children[0]).HorizontalAlignment = HorizontalAlignment.Left;
            words.Margin = new Thickness(18, 0, 18, 16);
            words.VerticalAlignment = VerticalAlignment.Bottom;
            root.Children.Add(words);
            root.Children.Add(new Border { CornerRadius = new CornerRadius(Ui.RM), BorderThickness = new Thickness(1), BorderBrush = Ui.B(Ui.Line), IsHitTestVisible = false });
            var glow = new Border { CornerRadius = new CornerRadius(Ui.RM), BorderThickness = new Thickness(2), BorderBrush = Ui.B(c.TagColour), Opacity = 0, IsHitTestVisible = false };
            root.Children.Add(glow);
            root.MouseEnter += (o, e) => { Ui.Grow(art, 1.06); Ui.Animate(glow, UIElement.OpacityProperty, 1, 180); Sound.Play("hover"); };
            root.MouseLeave += (o, e) => { Ui.Grow(art, 1); Ui.Animate(glow, UIElement.OpacityProperty, 0, 220); };
            root.MouseLeftButtonUp += (o, e) =>
            {
                var g = c.Game != null ? s.EditionFor(s.FindFamily(c.Game)) : null;
                if (g != null) shell.OpenGame(g.Key, c.Tab ?? "overview");
                else if (c.Url != null) s.OpenUrl(c.Url);
            };
            root.ToolTip = c.Game != null ? null : "Opens on the website";
            System.Windows.Automation.AutomationProperties.SetName(root, c.Title);
            return root;
        }

        // A filter pill: picking it sets the filter and redraws at once (forced, since the signature may not differ yet).
        Button Pill(string key, string text) => Ui.Pill(text, filter == key, () => { filter = key; Refresh(true); });
    }
}
