using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;

// Alerts.cs: part of LauncherState. A 30-second timer looks at data the launcher has already loaded (the community
// page's boss clock and events) and raises the Alerted event; the UI turns that into a tray/window note.

namespace ParasiteGames.Launcher.Core
{
    /// <summary>
    /// Live alerts (1.5): a note by the clock (or in the window, when it's open) a few minutes before RNG Quest's world
    /// boss, when a Discord event is about to start or starts, and when a new RNG Quest code goes live. Each has its own
    /// switch in Settings; new builds and finished downloads keep the Notifications switch. Clicking a note opens the page
    /// it's about. Checked every 30 seconds from what the launcher already loads (codes every 5 minutes).
    /// </summary>
    public partial class LauncherState
    {
        /// <summary>How many minutes before a world boss / a Discord event the "coming up" note appears.</summary>
        public const int BossLeadMinutes = 5, EventLeadMinutes = 10;
        /// <summary>Ticks every 30 seconds on the UI thread.</summary>
        DispatcherTimer alertTimer;
        /// <summary>Keys of alerts already raised this session, so each one fires once (the key includes the start time).</summary>
        readonly HashSet<string> alerted = new HashSet<string>();
        /// <summary>When the RNG Quest codes were last fetched (they are only polled every 5 minutes).</summary>
        DateTime lastCodeCheck = DateTime.MinValue;

        /// <summary>An alert: its title, text, and the page it's about ("rngquest", "codes", "community").</summary>
        public event Action<string, string, string> Alerted;
        /// <summary>What was alerted (the self-test reads it).</summary>
        public readonly List<string> AlertLog = new List<string>();
        /// <summary>The time the alerts go by (the self-test moves it).</summary>
        public Func<DateTime> Clock = () => DateTime.Now;

        /// <summary>Starts the 30-second alert timer (call once, on the UI thread) and does a first check straight away.</summary>
        public void StartAlerts()
        {
            alertTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
            alertTimer.Tick += async (s, e) => await CheckAlerts();
            alertTimer.Start();
            _ = CheckAlerts();
        }

        /// <summary>One pass over all the alert types, each gated by its own Settings switch. Never throws: a failure is logged.</summary>
        /// <param name="codesNow">True to fetch the RNG Quest codes now instead of waiting for the 5-minute gap (the self-test uses it).</param>
        public async Task CheckAlerts(bool codesNow = false)
        {
            try
            {
                var now = Clock();
                // (1.8: RNG Quest's world boss and codes stopped while it's being rebuilt; the catalog's "paused" turns these off.)
                if (Settings.AlertBoss && !RngQuestPaused)
                {
                    // Prefer the community page's list; if it hasn't loaded, work the next boss out from the clock alone.
                    var next = Community?.Boss?.FirstOrDefault(b => b.At > now) ?? CommunityInfo.BossFrom(now.ToUniversalTime(), 1)[0];
                    if (next.At > now && next.At - now <= TimeSpan.FromMinutes(BossLeadMinutes))
                    {
                        var mins = Math.Max(1, (int)Math.Round((next.At - now).TotalMinutes));
                        Alert("boss:" + next.At.Ticks, next.Duo ? $"Two world bosses in {mins} min" : $"World boss in {mins} min",
                              $"RNG Quest, {next.At:t}." + (next.Duo ? " It's a duo hour." : "") + " Jump in and team up.", "rngquest");
                    }
                }
                if (Settings.AlertEvents && Community != null)
                    foreach (var e in Community.Events)
                    {
                        var where = string.IsNullOrEmpty(e.Where) ? "In the ParasiteGames Discord." : e.Where + ".";
                        // "Started" only counts for 30 minutes, so opening the launcher hours into an event doesn't announce it.
                        if (e.Start <= now && (e.End == null || e.End > now) && now - e.Start < TimeSpan.FromMinutes(30))
                            Alert("event:" + e.Name + e.Start.Ticks, $"{e.Name} has started", where, "community");
                        else if (e.Start > now && e.Start - now <= TimeSpan.FromMinutes(EventLeadMinutes))
                            Alert("event-soon:" + e.Name + e.Start.Ticks, $"{e.Name} starts in {Math.Max(1, (int)Math.Round((e.Start - now).TotalMinutes))} min", where, "community");
                    }
                if (Settings.AlertCodes && !RngQuestPaused && (codesNow || DateTime.Now - lastCodeCheck > TimeSpan.FromMinutes(5)))
                {
                    lastCodeCheck = DateTime.Now;
                    var d = await RngQuestCodes();
                    if (d != null)
                    {
                        var first = !Settings.CodesPrimed;   // (the very first look only learns what's there, even if that's no codes at all)
                        foreach (var c in d.Arr("codes"))
                        {
                            var code = c.Str("code");
                            if (string.IsNullOrEmpty(code) || Settings.SeenCodes.Contains(code)) continue;
                            Settings.SeenCodes.Add(code);   // remembered across launches, so a code is announced once ever
                            if (!first)
                                Alert("code:" + code, $"New RNG Quest code: {code}", (c.Str("reward") ?? "A free reward") + (c.Bool("new_only") ? " (new players)" : "") + ". Copy it from the launcher.", "codes");
                        }
                        Settings.CodesPrimed = true;
                        Settings.Save();
                    }
                }
            }
            catch (Exception e) { Log.Error("alerts", e); }
        }

        /// <summary>Raises <see cref="Alerted"/> unless an alert with this key already fired this session.</summary>
        /// <param name="key">Unique per occurrence (kind plus start time or code), used to de-duplicate.</param>
        /// <param name="page">The page to open when the note is clicked.</param>
        void Alert(string key, string title, string text, string page)
        {
            if (!alerted.Add(key)) return;
            AlertLog.Add(title);
            Log.Write("alert: " + title);
            AddInbox("alert", title, text, page, key);
            if (!QuietNow) Alerted?.Invoke(title, text, page);   // (quiet hours: only the inbox)
        }
    }
}
