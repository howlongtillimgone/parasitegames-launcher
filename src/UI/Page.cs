using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ParasiteGames.Launcher.Core;

// Page.cs: the base class of every page (Home, Library, a game, News, Community, Settings, Profile).
//
// The UI is built in code, with no XAML. A page is a Grid that fills itself in Build(). The shell (MainWindow)
// calls Refresh() whenever the state changes; the page compares its Signature() (a short string that sums up
// everything it shows) with the one it last drew, and only rebuilds when they differ. That keeps scrolling,
// hover states and animations from being reset by background updates that change nothing on screen.
namespace ParasiteGames.Launcher.UI
{
    /// <summary>A page of the launcher. It draws itself from the state, and again only when what it shows has changed.</summary>
    public abstract class Page : Grid
    {
        /// <summary>The main window that hosts this page: navigation, the state and the shared top bar.</summary>
        protected readonly MainWindow Shell;

        /// <summary>The launcher's state (sign-in, access, installs, feeds): shorthand for <c>Shell.State</c>.</summary>
        protected LauncherState S => Shell.State;

        // The signature the page was last drawn with. Compared in Refresh().
        string drawn;

        /// <param name="shell">The window that shows the page.</param>
        protected Page(MainWindow shell) { Shell = shell; }

        /// <summary>A short id for the page ("home", "library", ...): the nav bar uses it to mark the current page.</summary>
        public abstract string Key { get; }

        /// <summary>The picture behind the page. The <see cref="Backdrop"/> cross-fades to it when the page opens.</summary>
        public virtual ImageSource BackdropImage => Images.Bundled("hero_default.jpg");

        /// <summary>How dark the backdrop is made, 0 (as is) to 1 (black). Pages with more text are darker
        /// (1.8: the calm look, the picture only just there behind the cards).</summary>
        public virtual double Darkness => 0.86;

        /// <summary>How strong the creeping red veins and the smoke are, 0 to 1 (horror theme only). 1.8: none, except on
        /// Blackthorn's own big screens (Home while it's featured, its game page), like the website's Blackthorn hero.</summary>
        public virtual double Veins => 0;
        public virtual string Theme => "horror";       // the backdrop's look: "horror" or "gold" (RNG Quest)
        public virtual string Music => "blackthorn";   // the music on this page: a game's own theme
        public virtual Uri Video => null;              // a muted gameplay loop behind the page (catalog "video")

        /// <summary>A summary of what the page shows: it's redrawn when this changes.</summary>
        protected abstract string Signature();

        /// <summary>Builds the page's content into <c>Children</c>. It is called on an empty grid.</summary>
        /// <param name="entering">True when the page has just been opened (play the fade-in), false for a redraw.</param>
        protected abstract void Build(bool entering);

        /// <summary>Called by the shell when the page is opened: always draws it fresh, with the entrance animation.</summary>
        public void Shown()
        {
            drawn = Signature();
            Children.Clear();
            Build(true);
        }

        /// <summary>Redraws the page if what it shows has changed (or if <paramref name="force"/> is set, for example after a click on a filter).</summary>
        public void Refresh(bool force = false)
        {
            var sig = Signature();
            if (!force && sig == drawn) return;
            drawn = sig;
            Children.Clear();
            // entering = false: a redraw must not replay the fade-in, or the page would flash on every update.
            Build(false);
        }

        /// <summary>Called when the player leaves the page. Pages that subscribe to events or run timers undo that here.</summary>
        public virtual void Hidden() { }

        /// <summary>The download moved on (pages with a bar update just that, without a full redraw).</summary>
        public virtual void Progress() { }

        /// <summary>Called once a second (countdowns and "x min ago" texts).</summary>
        public virtual void Tick() { }

        /// <summary>
        /// A ready-made signature part for pages that depend on the common state: access, sign-in, running game,
        /// installed versions, the game list (player counts, hero art, gallery size) and any launcher update.
        /// Pages add their own bits (a filter, a selected tab) to it.
        /// </summary>
        protected string AccessSig => $"{S.Access()}|{S.Me.Bool("staff")}|{S.Online}|{S.Me.Obj("user").Str("name")}|{S.Me.Obj("roblox").Str("id")}|{S.JobGame}|{S.RunningGame}|{S.SigningIn}|" +
                                      string.Join(",", System.Linq.Enumerable.Select(S.Builds.Values, b => b.Version)) + "|" +
                                      string.Join(",", S.Games.ConvertAll(g => g.Key + (g.Roblox?.Playing ?? 0) + "/" + (g.Hero?.GetHashCode() ?? 0) + "/" + g.Gallery.Count)) +
                                      "|" + (S.LauncherUpdate?.Version ?? "");

        /// <summary>The standard page title (the website's page heading): an optional red eyebrow, a big heading, a line of detail.</summary>
        /// <param name="right">Optional element (filter pills, a button) docked to the right edge, level with the heading's foot.</param>
        /// <param name="eyebrow">Optional small capitals above the heading ("ParasiteGames on Discord").</param>
        protected FrameworkElement Header(string title, string detail, UIElement right = null, string eyebrow = null)
        {
            // The right-hand element is docked first so the title stack takes whatever width is left.
            var dock = new DockPanel { Margin = new Thickness(0, 0, 0, 26), LastChildFill = true };
            if (right != null)
            {
                DockPanel.SetDock(right, Dock.Right);
                if (right is FrameworkElement fe) fe.VerticalAlignment = VerticalAlignment.Bottom;
                dock.Children.Add(right);
            }
            var sp = Ui.Stack(eyebrow != null ? Ui.Eyebrow(eyebrow).M(2, 0, 0, 8) : null, Ui.Heading(title, 48),
                              detail != null ? Ui.T(detail, 15, Ui.Soft).M(2, 6) : null);
            dock.Children.Add(sp);
            return dock;
        }

        /// <summary>1.8: who's playing a test build now (the count and the names shown), for the pages that show it.</summary>
        protected string PlayingSig => S.PlayingCount + ":" + string.Join(",", S.Playing?.Arr("players").Select(p => p.Str("name") + p.Str("platform")) ?? Enumerable.Empty<string>());

        /// <summary>"Playing now: Ana, Ben (Xbox) and 2 more", or "3 testers playing now" when the names aren't shown (null when nobody is).</summary>
        protected string PlayingLine()
        {
            var n = S.PlayingCount;
            if (n <= 0) return null;
            var names = (S.Playing?.Arr("players") ?? new List<Dictionary<string, object>>())
                .Select(p => (p.Bool("me") ? "You" : p.Str("name", "A tester")) + (p.Str("platform") == "Xbox" ? " (Xbox)" : "")).ToList();
            if (names.Count == 0) return $"{n} tester{(n == 1 ? "" : "s")} playing now";
            var shown = names.Take(4).ToList();
            var more = n - shown.Count;
            return "Playing now: " + string.Join(", ", shown) + (more > 0 ? $" and {more} more" : "");
        }

        /// <summary>A signature part for an installable build: it changes when the version or size does.</summary>
        protected static string BuildSig(BuildInfo b) => b == null ? "" : b.Version + b.Size;
    }
}
