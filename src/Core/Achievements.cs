// Blackthorn achievements on Discord (1.6). The game keeps achievements in its save on this PC (BlackthornProgress);
// the launcher sends the earned ones to the bot (POST /launcher/achievements, launcher_achievements.py), so /achievements
// in the Discord and the website can show them, with how rare each one is. Milestone roles, if the server has them,
// come with it. It syncs when the launcher starts, after a Blackthorn session, and from the profile page; only when the
// earned list changed (or once a day). Settings > "Show my Blackthorn achievements on Discord" turns it off, and the bot
// then forgets them.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace ParasiteGames.Launcher.Core
{
    public partial class LauncherState
    {
        /// <summary>How many synced players have each achievement, in percent (null until loaded), and how many synced.</summary>
        public Dictionary<string, double> AchievementRarity;
        public long AchievementPlayers;
        bool syncingAchievements;

        /// <summary>Sends the save's earned achievements when they changed since the last sync (or force). Never throws.</summary>
        public async Task SyncAchievements(bool force = false)
        {
            if (syncingAchievements || Api.Token == null || !Settings.ShareAchievements) return;
            var save = BlackthornProgress.Read();
            if (save == null) return;
            var earned = save.Achieved.ToDictionary(id => id, id => (object)(save.AchievedOn.TryGetValue(id, out var t) ? new DateTimeOffset(t).ToUnixTimeSeconds() : 0L));
            var sig = string.Join(",", earned.Keys.OrderBy(x => x, StringComparer.Ordinal));
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (!force && sig == Settings.AchievementsSig && now - Settings.AchievementsAt < 86400) return;
            syncingAchievements = true;
            try
            {
                var r = await Api.Post("/launcher/achievements", new Dictionary<string, object> { ["game"] = "blackthorn", ["earned"] = earned });
                if (!r.Ok) return;
                var first = Settings.AchievementsSig == null;
                Settings.AchievementsSig = sig;
                Settings.AchievementsAt = now;
                Settings.Save();
                var names = BlackthornProgress.Achievements().ToDictionary(a => a.Id, a => a.Name);
                var fresh = (r.Data.Get("new") as System.Collections.IEnumerable)?.OfType<string>().ToList() ?? new List<string>();
                if (first && earned.Count > 0)
                    AddInbox("achievement", "Your Blackthorn achievements are on Discord",
                             $"{r.Data.Long("earned")} of {r.Data.Long("of")}, {r.Data.Long("gamerscore")}G. /achievements in the Discord shows them.", "profile", "ach:first");
                else
                    foreach (var id in fresh)
                        AddInbox("achievement", $"{(names.TryGetValue(id, out var n) ? n : id)} is on Discord",
                                 "A new Blackthorn achievement, synced: /achievements in the Discord shows it.", "profile", "ach:" + id);
                foreach (var role in (r.Data.Get("roles") as System.Collections.IEnumerable)?.OfType<string>() ?? Enumerable.Empty<string>())
                {
                    AddInbox("achievement", $"You got the {role} role", "For your Blackthorn achievements, in the ParasiteGames Discord.", "profile", "role:" + role);
                    Toast($"Blackthorn achievements: you got the {role} role in the Discord.");
                }
                Log.Write($"achievements synced: {earned.Count} earned, {fresh.Count} new");
            }
            catch (Exception e) { Log.Error("achievement sync", e); }
            finally { syncingAchievements = false; }
        }

        /// <summary>Turned off in Settings: the bot forgets them (they stop showing in /achievements and on the website).</summary>
        public async Task HideAchievements()
        {
            Settings.AchievementsSig = null;
            Settings.AchievementsAt = 0;
            Settings.Save();
            if (Api.Token == null) return;
            var r = await Api.Post("/launcher/achievements", new Dictionary<string, object> { ["game"] = "blackthorn", ["hide"] = true });
            Toast(r.Ok ? "Your Blackthorn achievements are off Discord." : r.Message);
        }

        /// <summary>How rare each achievement is among players who synced (for the profile page). Never throws.</summary>
        public async Task LoadAchievementRarity()
        {
            var r = await Api.Get("/launcher/achievements/stats");
            if (!r.Ok) return;
            AchievementPlayers = r.Data.Long("players");
            AchievementRarity = (r.Data.Obj("rarity") ?? new Dictionary<string, object>()).ToDictionary(kv => kv.Key, kv => Convert.ToDouble(kv.Value ?? 0));
        }
    }
}
