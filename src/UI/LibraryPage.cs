using System.Linq;
using System.Windows;
using System.Windows.Controls;
using ParasiteGames.Launcher.Core;

// LibraryPage.cs: the Library page. Every game as one big card with its button (Play, Install, Update,
// Testers only), with filter pills on top (All / Roblox / Windows / Installed).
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
        public override double Darkness => 0.8;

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
            var head = Header("Library", $"{S.Families.Count} game{(S.Families.Count == 1 ? "" : "s")} from ParasiteGames", pills);
            DockPanel.SetDock(head, Dock.Top);
            root.Children.Add(head);
            var wrap = new WrapPanel();
            var n = 0;
            foreach (var f in list)
            {
                var card = new Border { Child = Ui.GameCard(S, f, 400, 236, () => Shell.OpenGame(f.Key), withAction: true), Margin = new Thickness(0, 0, 22, 22) };
                wrap.Children.Add(card);
                // On first open the cards rise in one after another (60 ms apart); on a redraw they just appear.
                if (entering) Ui.Enter(card, 60 * n++);
            }
            if (list.Count == 0)
                wrap.Children.Add(Ui.T(filter == "installed" ? "No games installed yet. Roblox games play straight from Roblox." : "Nothing here.", 15, Ui.Soft));
            root.Children.Add(new ScrollViewer { Content = wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 4, 0, 0) });
            Children.Add(root);
        }

        // A filter pill: picking it sets the filter and redraws at once (forced, since the signature may not differ yet).
        Button Pill(string key, string text) => Ui.Pill(text, filter == key, () => { filter = key; Refresh(true); });
    }
}
