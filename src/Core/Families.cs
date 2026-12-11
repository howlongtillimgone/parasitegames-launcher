// Groups the catalog's games into "families": one game with several editions (Blackthorn's Roblox preview and its PC test
// build). The library and home show a family once; its page has a pill for each edition. Part of LauncherState (State.cs).
using System.Collections.Generic;
using System.Linq;

namespace ParasiteGames.Launcher.Core
{
    /// <summary>
    /// One game with all its editions (Blackthorn: the Roblox preview and the PC test build, later Xbox). The library and
    /// home show it once; its page switches between the editions.
    /// </summary>
    public class GameFamily
    {
        /// <summary>The catalog's "family" value (or the game's own key when it has none). Name is the first edition's name.</summary>
        public string Key, Name;
        /// <summary>The editions in catalog order.</summary>
        public List<Game> Editions = new List<Game>();
        /// <summary>More than one edition, so the page shows edition pills.</summary>
        public bool Many => Editions.Count > 1;
        /// <summary>At least one edition plays through Roblox.</summary>
        public bool HasRoblox => Editions.Any(g => g.Entry.IsRoblox);
        /// <summary>At least one edition is a Windows build the launcher installs.</summary>
        public bool HasPc => Editions.Any(g => g.Entry.IsPc);
        /// <summary>An Xbox edition (1.7).</summary>
        public bool HasXbox => Editions.Any(g => g.Entry.IsXbox);
        /// <summary>The game is paused (1.8): see <see cref="GameEntry.Paused"/>.</summary>
        public bool Paused => Editions.Any(g => g.Entry.Paused);
    }

    public partial class LauncherState
    {
        /// <summary>All families, rebuilt whenever the catalog changes.</summary>
        public List<GameFamily> Families = new List<GameFamily>();

        /// <summary>Groups the games by family, in the catalog's order (a family sits where its first edition is).</summary>
        void BuildFamilies()
        {
            var list = new List<GameFamily>();
            foreach (var g in Games)
            {
                var f = list.FirstOrDefault(x => x.Key == g.Entry.Family);
                if (f == null) list.Add(f = new GameFamily { Key = g.Entry.Family, Name = g.Name });
                f.Editions.Add(g);
            }
            Families = list;
        }

        /// <summary>The family a game belongs to, or null.</summary>
        public GameFamily FamilyOf(Game g) => g == null ? null : Families.FirstOrDefault(f => f.Editions.Contains(g));

        /// <summary>A family by its own key, or by one of its editions' keys.</summary>
        public GameFamily FindFamily(string key) => Families.FirstOrDefault(f => f.Key == key) ?? FamilyOf(Find(key));

        /// <summary>
        /// The edition a family's card and page start on: one that needs you (downloading, running, an update waiting), then
        /// the one you looked at last, then the test build if you're a tester, else the first one anyone can play.
        /// </summary>
        public Game EditionFor(GameFamily f)
        {
            if (f == null || f.Editions.Count == 0) return null;
            if (!f.Many) return f.Editions[0];
            // Something already happening wins, so a card never hides a download or a running game behind another edition.
            var busy = f.Editions.FirstOrDefault(g => g.Key == JobGame || (Running != null && g.Key == RunningGame) || ActionFor(g).Kind == ActionKind.Update
                                                      || g.Entry.IsXbox && (XboxJobKind == "install" || XboxRunning));
            if (busy != null) return busy;
            // The last pick is stored by family key in settings (see ChooseEdition).
            if (Settings.Editions.Str(f.Key) is string last && f.Editions.FirstOrDefault(g => g.Key == last) is Game picked) return picked;
            return f.Editions.FirstOrDefault(g => g.Entry.TestersOnly && HasAccess(g))
                ?? f.Editions.FirstOrDefault(g => !g.Entry.TestersOnly) ?? f.Editions[0];
        }

        /// <summary>Remember the edition picked on a family's page, so its card and page open on it next time.</summary>
        public void ChooseEdition(Game g)
        {
            var f = FamilyOf(g);
            // Single-edition families have nothing to remember; and an unchanged pick needs no disk write.
            if (f == null || !f.Many || Settings.Editions.Str(f.Key) == g.Key) return;
            Settings.Editions[f.Key] = g.Key;
            Settings.Save();
        }

        /// <summary>A family card's line: the starting edition's status, named when there's more than one.</summary>
        public string FamilyStatus(GameFamily f, out bool alert)
        {
            var g = EditionFor(f);
            var status = StatusOf(g, out alert);
            return f.Many ? $"{g.Entry.Edition} · {status}" : status;
        }
    }
}
