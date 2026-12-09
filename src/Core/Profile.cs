using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

// Profile.cs: data behind the profile page. LauncherState.LoadProfile fetches the bot's side; BlackthornProgress reads
// the game's own save file for chapters and achievements (so that part works with no network).

namespace ParasiteGames.Launcher.Core
{
    /// <summary>
    /// The profile page (1.5): who they are across the studio's games. The bot sends what it keeps (/launcher/profile:
    /// Discord roles and chat level, tester stats, the linked Roblox account, launcher playtime); Blackthorn's chapters
    /// and achievements come from the game's own save on this PC, so they show even offline.
    /// </summary>
    public partial class LauncherState
    {
        /// <summary>The last profile from the bot (null until it's loaded, or when it couldn't be).</summary>
        public Dictionary<string, object> MyProfile;
        /// <summary>A short message for the page when the profile couldn't be loaded (null when fine).</summary>
        public string ProfileProblem;
        /// <summary>True while a request is in flight, so the page can show a spinner.</summary>
        public bool ProfileLoading;

        /// <summary>Fetches the signed-in player's profile from the bot. Never throws; on failure sets <see cref="ProfileProblem"/>.</summary>
        /// <returns>The profile data, or null if not signed in or the request failed.</returns>
        public async Task<Dictionary<string, object>> LoadProfile()
        {
            // No session token means no profile: the bot identifies the player from it.
            if (Api.Token == null) { MyProfile = null; ProfileProblem = "Sign in with Discord to see your profile."; return null; }
            ProfileLoading = true;
            try
            {
                var r = await Api.Get("/launcher/profile");
                if (r.Ok) { MyProfile = r.Data; ProfileProblem = null; }
                else ProfileProblem = r.Offline ? "Can't reach ParasiteGames right now." : r.Data?.Str("message") ?? "Couldn't load your profile.";
                return r.Ok ? r.Data : null;
            }
            catch (Exception e) { Log.Error("profile", e); ProfileProblem = "Couldn't load your profile."; return null; }
            finally { ProfileLoading = false; }
        }
    }

    /// <summary>One Blackthorn achievement, as listed in the embedded achievements.blackthorn.json.</summary>
    public class Achievement
    {
        /// <summary>Id (matches the ids the game writes into its save), display name, full description and a vaguer hint.</summary>
        public string Id, Name, Description, Hint;
        /// <summary>Secret achievements hide their description until earned.</summary>
        public bool Secret;
        /// <summary>Xbox-style points; all 17 add up to 1000.</summary>
        public int Gamerscore;
    }

    /// <summary>Blackthorn's progress from its save on this PC (the same file the game's menus read).</summary>
    public class BlackthornProgress
    {
        /// <summary>Where the save is (the self-test points it at a made-up one).</summary>
        public static string SavePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                                                     "AppData", "LocalLow", "Blackthorn", "Blackthorn", "profile.json");

        /// <summary>The game's chapters: the id used in the save, and the title shown on the page.</summary>
        public static readonly (string Id, string Name)[] Chapters =
            { ("chapter1", "The Arrival"), ("chapter2", "The Forgotten Ward"), ("chapter3", "Beneath Blackthorn") };

        /// <summary>Ids of earned achievements.</summary>
        public HashSet<string> Achieved = new HashSet<string>();
        /// <summary>When each achievement was earned (local time), where the save says.</summary>
        public Dictionary<string, DateTime> AchievedOn = new Dictionary<string, DateTime>();
        /// <summary>Chapter ids reached, finished, and finished on the hardcore difficulty.</summary>
        public HashSet<string> Reached = new HashSet<string>(), Completed = new HashSet<string>(), Hardcore = new HashSet<string>();
        /// <summary>Best run per chapter id: the raw record from the save (time, rank and so on).</summary>
        public Dictionary<string, Dictionary<string, object>> Best = new Dictionary<string, Dictionary<string, object>>();
        /// <summary>Total time played, in seconds.</summary>
        public double PlaySeconds;
        /// <summary>Times caught, runs finished, and collectibles found.</summary>
        public long Catches, Finishes, Found;
        /// <summary>When the save file was last written.</summary>
        public DateTime Saved;

        /// <summary>The save, or null when there's none (never played on this PC) or it can't be read.</summary>
        public static BlackthornProgress Read()
        {
            try
            {
                if (!File.Exists(SavePath)) return null;
                var d = Json.Parse(File.ReadAllText(SavePath));
                if (d == null) return null;
                var p = new BlackthornProgress { PlaySeconds = d.Num("playSeconds"), Catches = d.Long("catches"), Finishes = d.Long("finishes"), Saved = File.GetLastWriteTime(SavePath) };
                foreach (var s in Strings(d.Get("achievements"))) p.Achieved.Add(s);
                foreach (var s in Strings(d.Get("reached"))) p.Reached.Add(s);
                foreach (var s in Strings(d.Get("completed"))) p.Completed.Add(s);
                foreach (var s in Strings(d.Get("hardcoreDone"))) p.Hardcore.Add(s);
                foreach (var s in Strings(d.Get("achievedOn")))
                {   // "id=2026-12-07T21:04:11"
                    var i = s.IndexOf('=');
                    if (i > 0 && DateTime.TryParse(s.Substring(i + 1), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var t)) p.AchievedOn[s.Substring(0, i)] = t;
                }
                foreach (var b in d.Arr("best"))
                    if (b.Str("chapter") is string c) p.Best[c] = b;
                // "found" is a list in some save versions and a plain number in others, so accept both.
                p.Found = d.Get("found") is IEnumerable f && !(d.Get("found") is string) ? f.Cast<object>().Count() : d.Long("found");
                return p;
            }
            catch (Exception e) { Log.Error("Blackthorn save", e); return null; }   // a half-written or odd save just means "no progress shown"
        }

        /// <summary>The non-empty strings of a parsed JSON array (anything else gives nothing).</summary>
        static IEnumerable<string> Strings(object o)
        {
            if (o is IEnumerable e && !(o is string))
                foreach (var x in e)
                    if (x is string s && s.Length > 0) yield return s;
        }

        /// <summary>Cache of the achievement list, read once from the embedded resource.</summary>
        static List<Achievement> list;

        /// <summary>The game's 17 achievements (src/achievements.blackthorn.json, copied by tools/sync_achievements.py).
        /// Compiled into the exe as a resource. An unreadable resource gives an empty list, not an error.</summary>
        public static List<Achievement> Achievements()
        {
            if (list != null) return list;
            list = new List<Achievement>();
            try
            {
                using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("achievements.blackthorn.json"))
                using (var r = new StreamReader(s))
                    foreach (var a in Json.Parse(r.ReadToEnd()).Arr("list"))
                        list.Add(new Achievement { Id = a.Str("id"), Name = a.Str("name"), Description = a.Str("description"), Hint = a.Str("hint"),
                                                   Secret = a.Bool("secret"), Gamerscore = (int)a.Long("gamerscore") });
            }
            catch (Exception e) { Log.Error("achievement list", e); }
            return list;
        }

        /// <summary>Gamerscore earned so far.</summary>
        public int Score => Achievements().Where(a => Achieved.Contains(a.Id)).Sum(a => a.Gamerscore);
        /// <summary>Gamerscore if every achievement were earned (1000).</summary>
        public static int MaxScore => Achievements().Sum(a => a.Gamerscore);
    }
}
