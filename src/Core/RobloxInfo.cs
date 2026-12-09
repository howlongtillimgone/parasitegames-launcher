// Roblox side of the launcher: game details (name, players, likes, pictures) from Roblox's public web APIs, a disk cache
// of them, and starting a Roblox game. Nothing here needs a sign-in or holds a secret. The catalog (Catalog.cs) says which
// universes to ask about; the UI pages show the result.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace ParasiteGames.Launcher.Core
{
    /// <summary>What Roblox says about one experience. Saved to the cache file with ToDict and read back with FromDict.</summary>
    public class RobloxGame
    {
        /// <summary>The universe id (the game as a whole; what Roblox's APIs are keyed by) and its start place id (what Play opens).</summary>
        public long Universe, Place;
        public string Name, Description, Creator, Genre, IconUrl;
        /// <summary>Players online now, total visits, favourites, thumbs up and down, and the server size.</summary>
        public long Playing, Visits, Favorites, Up, Down, MaxPlayers;
        public DateTime Updated, Created;
        /// <summary>Picture addresses (768x432), as many as Roblox returned.</summary>
        public List<string> Thumbnails = new List<string>();
        /// <summary>Thumbs-up share in percent, or -1 when nobody has voted yet (so the UI can hide it).</summary>
        public double LikePercent => Up + Down > 0 ? 100.0 * Up / (Up + Down) : -1;

        /// <summary>The cache file's form of this game (dates as round-trip ISO text).</summary>
        public Dictionary<string, object> ToDict() => new Dictionary<string, object>
        {
            ["universe"] = Universe, ["place"] = Place, ["name"] = Name, ["description"] = Description, ["creator"] = Creator,
            ["genre"] = Genre, ["icon"] = IconUrl, ["playing"] = Playing, ["visits"] = Visits, ["favorites"] = Favorites,
            ["up"] = Up, ["down"] = Down, ["max"] = MaxPlayers, ["updated"] = Updated.ToString("o"), ["created"] = Created.ToString("o"),
            ["thumbs"] = Thumbnails,
        };

        /// <summary>The reverse of ToDict. Missing fields stay empty, so an older cache file still loads.</summary>
        public static RobloxGame FromDict(Dictionary<string, object> d)
        {
            var g = new RobloxGame
            {
                Universe = d.Long("universe"), Place = d.Long("place"), Name = d.Str("name"), Description = d.Str("description"),
                Creator = d.Str("creator"), Genre = d.Str("genre"), IconUrl = d.Str("icon"), Playing = d.Long("playing"),
                Visits = d.Long("visits"), Favorites = d.Long("favorites"), Up = d.Long("up"), Down = d.Long("down"), MaxPlayers = d.Long("max"),
            };
            DateTime.TryParse(d.Str("updated"), null, System.Globalization.DateTimeStyles.RoundtripKind, out g.Updated);
            DateTime.TryParse(d.Str("created"), null, System.Globalization.DateTimeStyles.RoundtripKind, out g.Created);
            if (d.Get("thumbs") is IEnumerable e) foreach (var t in e) if (t is string s) g.Thumbnails.Add(s);
            return g;
        }
    }

    /// <summary>
    /// Everything about the Roblox games comes from Roblox's own public web APIs (no sign-in, nothing secret): name,
    /// description, players online, visits, likes, favourites, icon and thumbnails. Kept on disk for when Roblox can't be reached.
    /// </summary>
    public static class RobloxInfo
    {
        // Kept in the launcher's cache folder so the pages still have numbers and pictures when Roblox can't be reached.
        static string CacheFile => Path.Combine(Paths.Cache, "roblox_games.json");

        /// <summary>The games saved last time, by universe id. Empty (never null) when there is no cache or it is unreadable.</summary>
        public static Dictionary<long, RobloxGame> Cached()
        {
            var map = new Dictionary<long, RobloxGame>();
            try
            {
                if (!File.Exists(CacheFile)) return map;
                foreach (var g in Json.Parse(File.ReadAllText(CacheFile)).Arr("games"))
                {
                    var r = RobloxGame.FromDict(g);
                    map[r.Universe] = r;
                }
            }
            catch (Exception e) { Log.Error("reading cached Roblox info", e); }
            return map;
        }

        /// <summary>
        /// Asks Roblox about these universes and merges the answers over the cached copies. Four requests run at once:
        /// details, votes, icons and thumbnails. Each can fail on its own (it then gives null and the old value stays), so a
        /// partial answer still updates what it can. Never throws.
        /// </summary>
        /// <param name="universes">Universe ids from the catalog (Roblox accepts a comma-separated list).</param>
        public static async Task<Dictionary<long, RobloxGame>> Fetch(IList<long> universes, CancellationToken ct = default)
        {
            var map = Cached();   // start from the cache: whatever Roblox doesn't answer keeps its last known value
            if (universes.Count == 0) return map;
            var ids = string.Join(",", universes);
            var gamesTask = Api.GetPublicJson($"https://games.roblox.com/v1/games?universeIds={ids}", ct);
            var votesTask = Api.GetPublicJson($"https://games.roblox.com/v1/games/votes?universeIds={ids}", ct);
            var iconsTask = Api.GetPublicJson($"https://thumbnails.roblox.com/v1/games/icons?universeIds={ids}&returnPolicy=PlaceHolder&size=512x512&format=Png&isCircular=false", ct);
            var thumbsTask = Api.GetPublicJson($"https://thumbnails.roblox.com/v1/games/multiget/thumbnails?universeIds={ids}&countPerUniverse=6&defaults=true&size=768x432&format=Png&isCircular=false", ct);
            await Task.WhenAll(gamesTask, votesTask, iconsTask, thumbsTask).ConfigureAwait(false);

            // "got" is true only when the main details call worked, so a total outage never overwrites the cache with nothing new.
            var got = false;
            foreach (var g in Data(gamesTask.Result))
            {
                var u = g.Long("id");
                if (u == 0) continue;
                if (!map.TryGetValue(u, out var r)) map[u] = r = new RobloxGame { Universe = u };
                r.Place = g.Long("rootPlaceId", r.Place);
                r.Name = g.Str("name", r.Name);
                r.Description = g.Str("description", r.Description);
                r.Creator = g.Obj("creator").Str("name", r.Creator);
                r.Genre = g.Str("genre", r.Genre);
                // Live numbers are replaced (0 is a real answer); text fields fall back to the cached value if absent.
                r.Playing = g.Long("playing");
                r.Visits = g.Long("visits");
                r.Favorites = g.Long("favoritedCount");
                r.MaxPlayers = g.Long("maxPlayers");
                DateTime.TryParse(g.Str("updated"), null, System.Globalization.DateTimeStyles.RoundtripKind, out r.Updated);
                DateTime.TryParse(g.Str("created"), null, System.Globalization.DateTimeStyles.RoundtripKind, out r.Created);
                got = true;
            }
            foreach (var v in Data(votesTask.Result))
                if (map.TryGetValue(v.Long("id"), out var r)) { r.Up = v.Long("upVotes"); r.Down = v.Long("downVotes"); }
            foreach (var i in Data(iconsTask.Result))
                // Roblox makes icons in the background: only a "Completed" one has a usable address.
                if (map.TryGetValue(i.Long("targetId"), out var r) && i.Str("state") == "Completed") r.IconUrl = i.Str("imageUrl", r.IconUrl);
            foreach (var t in Data(thumbsTask.Result))
            {
                if (!map.TryGetValue(t.Long("universeId"), out var r)) continue;
                var urls = t.Arr("thumbnails").Where(x => x.Str("state") == "Completed").Select(x => x.Str("imageUrl")).Where(x => x != null).ToList();
                if (urls.Count > 0) r.Thumbnails = urls;
            }
            if (got)
            {
                try
                {
                    Directory.CreateDirectory(Paths.Cache);
                    File.WriteAllText(CacheFile, Json.Write(new Dictionary<string, object> { ["games"] = map.Values.Select(x => x.ToDict()).ToList() }));
                }
                catch (Exception e) { Log.Error("caching Roblox info", e); }
            }
            return map;
        }

        // Roblox wraps lists as { "data": [ ... ] }. A null (failed) reply gives an empty list.
        static IEnumerable<Dictionary<string, object>> Data(object json) =>
            (json as Dictionary<string, object>).Arr("data");

        /// <summary>The headshot picture of a Roblox user (for "who's linked").</summary>
        public static async Task<string> Headshot(string userId, CancellationToken ct = default)
        {
            var j = await Api.GetPublicJson($"https://thumbnails.roblox.com/v1/users/avatar-headshot?userIds={userId}&size=150x150&format=Png&isCircular=false", ct).ConfigureAwait(false);
            return Data(j).FirstOrDefault()?.Str("imageUrl");
        }

        /// <summary>Is the Roblox player installed (it registers the roblox:// protocol)?</summary>
        // (Checked in the registry, not by looking for files, because Roblox installs per user in a changing folder.)
        public static bool PlayerInstalled()
        {
            try
            {
                using (var k = Registry.ClassesRoot.OpenSubKey(@"roblox\shell\open\command"))
                    return k?.GetValue(null) is string cmd && cmd.Length > 0;
            }
            catch (Exception) { return false; }
        }

        /// <summary>The address Play opens: straight into the game with the Roblox player, or its page on roblox.com.</summary>
        public static string PlayUrl(long place, bool player) =>
            player ? $"roblox://experiences/start?placeId={place}" : $"https://www.roblox.com/games/{place}";

        /// <summary>Starts the game: through the Roblox player when it is installed, else the game's page in the browser (also the fallback if starting the player fails).</summary>
        public static void Play(long place)
        {
            var url = PlayUrl(place, PlayerInstalled());
            Log.Write($"play roblox place {place}: {url.Split(':')[0]}");   // only the scheme (roblox / https) is logged
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception e)
            {
                Log.Error("opening Roblox", e);
                SignIn.OpenBrowser(PlayUrl(place, false));
            }
        }
    }
}
