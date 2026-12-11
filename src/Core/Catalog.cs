// The game list. catalog.json (kept in the studio's releases repo and served by the bot) says which games exist, how each
// is played (Roblox or an installed PC build) and what to show. Adding a game or an edition is a data change, not a code
// change. If the bot can't be reached, the last copy seen, then a copy built into the exe, is used.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

namespace ParasiteGames.Launcher.Core
{
    /// <summary>How a PC game is installed and found again afterwards.</summary>
    public class InstallSpec
    {
        public string Kind = "inno";     // an Inno Setup installer (the Blackthorn test builds)
        public string AppId;             // its AppId: where Windows keeps what's installed
        public string Exe;               // the game's program, in the install folder
        /// <summary>Command-line flags for a silent install (no windows, no restart, close a running copy first).</summary>
        public string Args = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /CLOSEAPPLICATIONS";
    }

    /// <summary>A PC game's Xbox test builds (1.5): their releases, and the package's name on the Xbox.</summary>
    public class XboxSpec
    {
        /// <summary>TagPrefix: the GitHub release tags to look for (like "blackthorn-xbox-v"). Identity: the package name on the console. Name: shown to the player.</summary>
        public string TagPrefix, Identity, Name;
    }

    /// <summary>A gallery picture (Url is a path in the repo or a web address) or a trailer video, with its caption.</summary>
    public class MediaLink
    {
        public string Title, Url, Caption;
    }

    /// <summary>One game (or one edition of a game) from catalog.json.</summary>
    public class GameEntry
    {
        /// <summary>Key: the unique id. Type: "roblox" or "pc". TagPrefix: the release tags of a PC game's builds. Terms: the test-build terms text. Video: an https address of a short looping background video for the game's page (optional).</summary>
        public string Key, Name, Subtitle, Type, Accent, Tagline, TagPrefix, Terms, About, Video;
        public string Family;    // editions of one game share it (Blackthorn: the Roblox preview and the PC test build): one card, one page
        public string Edition;   // this edition's name on that page ("Roblox preview", "PC test build")
        /// <summary>Roblox's ids for the game (Universe for the public APIs, Place for starting it). Zero for PC games.</summary>
        public long Universe, Place;
        /// <summary>Only people with the Blackthorn Tester role may install or play it (the bot checks).</summary>
        public bool TestersOnly;
        /// <summary>1.8: the game is paused (RNG Quest, being rebuilt for spring 2027). Its live extras (codes, world boss
        /// alerts) are hidden; taking "paused" out of the catalog brings them back, no new launcher needed.</summary>
        public bool Paused;
        public InstallSpec Install;
        public XboxSpec Xbox;    // it also has Xbox test builds (installed on a Dev Mode Xbox from the Build tab)
        public List<MediaLink> Gallery = new List<MediaLink>();    // pictures in the repo (served by the bot), with captions
        public List<MediaLink> Trailers = new List<MediaLink>();   // videos: opened in the browser
        /// <summary>Played through the Roblox player.</summary>
        public bool IsRoblox => Type == "roblox";
        /// <summary>A Windows build the launcher downloads and installs.</summary>
        public bool IsPc => Type == "pc";
        /// <summary>An Xbox test build (1.7), installed on the tester's own Dev Mode Xbox. Made by the launcher from a PC
        /// entry's "xbox" details (<see cref="XboxEdition"/>), so the catalog doesn't change and older launchers aren't affected.</summary>
        public bool IsXbox => Type == "xbox";
        /// <summary>For the Xbox edition: the PC entry it was made from (the bot knows the game by that key).</summary>
        public string ParentKey;
        /// <summary>The key the bot knows this game by (an Xbox edition asks for its PC entry's builds).</summary>
        public string BotKey => ParentKey ?? Key;

        /// <summary>The Xbox edition of a PC game that has Xbox test builds: its own pill on the game's page, with its
        /// own button (set up, install, update, play on Xbox) and Build tab.</summary>
        public static GameEntry XboxEdition(GameEntry pc) => new GameEntry
        {
            Key = (pc.Key.EndsWith("-pc") ? pc.Key.Substring(0, pc.Key.Length - 3) : pc.Key) + "-xbox", ParentKey = pc.Key,
            Name = pc.Name, Subtitle = "Xbox", Type = "xbox", Accent = pc.Accent, Tagline = pc.Tagline, Terms = pc.Terms, About = pc.About,
            Video = pc.Video, Family = pc.Family, Edition = pc.Xbox.Name ?? "Xbox test build", TestersOnly = true, Xbox = pc.Xbox,
            Gallery = pc.Gallery, Trailers = pc.Trailers,
        };

        /// <summary>Reads one entry from the catalog's JSON. Every field is optional and has a default, so a newer catalog with extra fields still loads.</summary>
        public static GameEntry From(Dictionary<string, object> d)
        {
            var g = new GameEntry
            {
                Key = d.Str("key"), Name = d.Str("name", "?"), Subtitle = d.Str("subtitle"), Type = d.Str("type", "roblox"),
                Accent = d.Str("accent", "#ba1c18"), Tagline = d.Str("tagline"), TagPrefix = d.Str("tag_prefix"),
                Terms = d.Str("terms"), Universe = d.Long("universe"), Place = d.Long("place"), TestersOnly = d.Bool("testers_only"),
                About = d.Str("about"), Video = d.Str("video"), Paused = d.Bool("paused"),
            };
            // A gallery item is either a plain string (a path or address) or an object with a caption.
            if (d.Get("gallery") is System.Collections.IEnumerable gal && !(d.Get("gallery") is string))
                foreach (var x in gal)
                    g.Gallery.Add(x is Dictionary<string, object> o ? new MediaLink { Url = o.Str("path") ?? o.Str("url"), Caption = o.Str("caption") }
                                                                     : new MediaLink { Url = x as string });
            foreach (var t in d.Arr("trailers"))
                g.Trailers.Add(new MediaLink { Title = t.Str("title", "Trailer"), Url = t.Str("url"), Caption = t.Str("caption") });
            var i = d.Obj("install");
            if (i != null)
                g.Install = new InstallSpec
                {
                    Kind = i.Str("kind", "inno"), AppId = i.Str("app_id"), Exe = i.Str("exe"),
                    Args = i.Str("args", "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /CLOSEAPPLICATIONS"),
                };
            var xb = d.Obj("xbox");
            if (xb?.Str("tag_prefix") != null) g.Xbox = new XboxSpec { TagPrefix = xb.Str("tag_prefix"), Identity = xb.Str("identity", g.Name), Name = xb.Str("name", "Xbox test build") };
            if (g.Subtitle == null) g.Subtitle = g.IsRoblox ? "Roblox" : "PC";
            // No explicit family: the name with everything but letters and digits removed ("RNG Quest" -> "rngquest").
            g.Family = d.Str("family") ?? System.Text.RegularExpressions.Regex.Replace(g.Name.ToLowerInvariant(), "[^a-z0-9]", "");
            if (g.Family.Length == 0) g.Family = g.Key;
            // The edition name falls back to the subtitle when that is more specific than plain "Roblox"/"PC".
            g.Edition = d.Str("edition") ?? (g.Subtitle != "Roblox" && g.Subtitle != "PC" ? g.Subtitle : g.IsRoblox ? "Roblox" : "PC");
            return g;
        }
    }

    /// <summary>The game list: the bot's (catalog.json in the releases repo), else the last one seen, else the one built in.</summary>
    public static class Catalog
    {
        // The last good catalog from the bot, saved by Remember().
        static string CacheFile => Path.Combine(Paths.Cache, "catalog.json");

        /// <summary>Reads the "games" list. Entries the launcher can't use are skipped (not an error): no key, a Roblox game without a place id,
        /// a PC game without an install id or exe, or a type this version doesn't know yet.</summary>
        public static List<GameEntry> Parse(Dictionary<string, object> d)
        {
            var list = new List<GameEntry>();
            foreach (var g in d.Arr("games"))
            {
                var e = GameEntry.From(g);
                if (string.IsNullOrEmpty(e.Key)) continue;
                if (e.IsRoblox && e.Place == 0) continue;
                if (e.IsPc && (e.Install?.AppId == null || e.Install?.Exe == null)) continue;
                if (!e.IsRoblox && !e.IsPc) continue;   // (a kind of game this launcher doesn't know yet)
                list.Add(e);
            }
            return list;
        }

        /// <summary>The list to use when the bot can't be reached: the cached catalog if it has games, else the built-in one.</summary>
        public static List<GameEntry> Offline()
        {
            try
            {
                if (File.Exists(CacheFile))
                {
                    var cached = Parse(Json.Parse(File.ReadAllText(CacheFile)));
                    if (cached.Count > 0) return cached;
                }
            }
            catch (Exception e) { Log.Error("reading the cached catalog", e); }
            return BuiltIn();
        }

        /// <summary>The catalog.default.json compiled into the exe: the last resort on a first run with no connection.
        /// An empty list (not an error) if the resource is missing.</summary>
        public static List<GameEntry> BuiltIn()
        {
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("catalog.default.json"))
            {
                if (s == null) { Log.Write("the built-in catalog is missing from the exe"); return new List<GameEntry>(); }
                using (var r = new StreamReader(s))
                    return Parse(Json.Parse(r.ReadToEnd()));
            }
        }

        /// <summary>Saves the bot's catalog reply for next time (called only after a good fetch).</summary>
        public static void Remember(Dictionary<string, object> d)
        {
            try
            {
                Directory.CreateDirectory(Paths.Cache);
                File.WriteAllText(CacheFile, Json.Write(d));
            }
            catch (Exception e) { Log.Error("caching the catalog", e); }
        }
    }
}
