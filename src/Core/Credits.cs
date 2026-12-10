// The credits for other creators' work in our games (Settings > About > Credits, launcher 1.7.2). The list is the same one
// the website's /credits/ page is built from (website/data/credits.json): the bot serves it at /launcher/credits. If the bot
// can't be reached, the last copy seen, then a copy built into the exe, is shown, so the credits never go missing.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;

namespace ParasiteGames.Launcher.Core
{
    /// <summary>The credits list: the bot's, else the last one seen, else the one built in.</summary>
    public static class Credits
    {
        static string CacheFile => Path.Combine(Paths.Cache, "credits.json");

        /// <summary>The credits, fresh from the bot when it answers (and saved for next time).</summary>
        public static async Task<Dictionary<string, object>> Load(Api api)
        {
            var r = await api.Get("/launcher/credits");
            if (r.Ok && r.Data.Arr("games").Count > 0)
            {
                try
                {
                    Directory.CreateDirectory(Paths.Cache);
                    File.WriteAllText(CacheFile, Json.Write(r.Data));
                }
                catch (Exception e) { Log.Error("caching the credits", e); }
                return r.Data;
            }
            return Offline();
        }

        /// <summary>The cached credits if there are any, else the copy built into the exe (an empty list if even that is missing).</summary>
        public static Dictionary<string, object> Offline()
        {
            try
            {
                if (File.Exists(CacheFile))
                {
                    var cached = Json.Parse(File.ReadAllText(CacheFile));
                    if (cached.Arr("games").Count > 0) return cached;
                }
            }
            catch (Exception e) { Log.Error("reading the cached credits", e); }
            return BuiltIn();
        }

        /// <summary>credits.default.json, compiled into the exe.</summary>
        public static Dictionary<string, object> BuiltIn()
        {
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("credits.default.json"))
            {
                if (s == null) { Log.Write("the built-in credits are missing from the exe"); return new Dictionary<string, object>(); }
                using (var r = new StreamReader(s))
                    return Json.Parse(r.ReadToEnd());
            }
        }

        /// <summary>The list as Discord-style text for Ui.Rich: a heading per game and section, a line per pack with links to
        /// its creator's Roblox profile and its Creator Store page.</summary>
        public static string Text(Dictionary<string, object> d)
        {
            var sb = new StringBuilder();
            foreach (var g in d.Arr("games"))
            {
                sb.Append("## ").Append(g.Str("name")).Append('\n');
                if (!string.IsNullOrEmpty(g.Str("note"))) sb.Append(g.Str("note")).Append("\n\n");
                foreach (var sec in g.Arr("sections"))
                {
                    sb.Append("### ").Append(sec.Str("name")).Append('\n');
                    foreach (var e in sec.Arr("entries"))
                    {
                        var who = e.Long("groupId") > 0
                            ? $"[{e.Str("creator")}](https://www.roblox.com/communities/{e.Long("groupId")})"
                            : $"[{e.Str("creator")}](https://www.roblox.com/users/{e.Long("userId")}/profile)";
                        var pack = e.Str("pack");
                        var price = e.Str("price") == "free" ? " (free)" : e.Str("price") == "paid" ? " (paid)" : "";
                        if (string.IsNullOrEmpty(pack)) sb.Append("- ").Append(who).Append(price);   // (a creator credited without a pack)
                        else
                        {
                            var what = e.Long("assetId") > 0 ? $"**[{pack}](https://create.roblox.com/store/asset/{e.Long("assetId")})**" : $"**{pack}**";
                            sb.Append("- ").Append(what).Append(price).Append(" by ").Append(who);
                        }
                        if (!string.IsNullOrEmpty(e.Str("usedFor"))) sb.Append(": ").Append(e.Str("usedFor"));
                        sb.Append('\n');
                    }
                    var also = sec.Obj("also");
                    if (also != null && also.Arr("people").Count > 0)
                    {
                        sb.Append(also.Str("label", "Also by")).Append(": ");
                        var first = true;
                        foreach (var p in also.Arr("people"))
                        {
                            if (!first) sb.Append(" · ");
                            sb.Append($"[{p.Str("name")}](https://www.roblox.com/users/{p.Long("userId")}/profile)");
                            first = false;
                        }
                        sb.Append('\n');
                    }
                    sb.Append('\n');
                }
            }
            if (!string.IsNullOrEmpty(d.Str("contact"))) sb.Append(d.Str("contact"));
            return sb.ToString().TrimEnd();
        }
    }
}
