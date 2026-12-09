using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Win32;

// Tickets.cs: launch tickets (1.4). A test build starts only with a ticket the bot signed for this tester and this PC (the
// bot's launcher_tickets.py; the game checks it in LaunchTicket.cs and puts their name on its watermark). PLAY gets a
// fresh one; the last one is kept, so a tester can still play offline while it lasts (12 hours, like the offline
// grace), and one is fetched ahead of time whenever the saved one has under 6 hours left. This file has the ticket
// half of LauncherState plus PlayRequest, the hand-over from a game's own shortcut. It is a deterrent, not DRM.

namespace ParasiteGames.Launcher.Core
{
    /// <summary>
    /// "ParasiteGamesLauncher.exe --play blackthorn-pc": a test build started some other way (its desktop shortcut) hands
    /// over to the launcher, which checks the role and starts it with a ticket. The request waits in a small file, so a
    /// launcher that's already open (a second start only wakes it) picks it up too.
    /// </summary>
    public static class PlayRequest
    {
        /// <summary>The request file, in the launcher's data folder. (System.IO.File is spelled out below because this property is named File.)</summary>
        static string File => System.IO.Path.Combine(Paths.Data, "play.request");

        /// <summary>Records "play this game" as "key|unix-seconds". Best effort: a failure is only logged.</summary>
        /// <param name="key">The catalog key of the game, e.g. "blackthorn-pc".</param>
        public static void Put(string key)
        {
            try
            {
                System.IO.Directory.CreateDirectory(Paths.Data);
                System.IO.File.WriteAllText(File, key + "|" + DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            }
            catch (Exception e) { Log.Error("play request", e); }
        }

        /// <summary>The game asked for in the last 2 minutes (and forgets it), or null.</summary>
        public static string Take()
        {
            try
            {
                if (!System.IO.File.Exists(File)) return null;
                var parts = System.IO.File.ReadAllText(File).Split('|');
                System.IO.File.Delete(File);   // one-shot: delete first, so a stale request can never replay
                // Older than 2 minutes means the launcher was started much later by hand: ignore it.
                return parts.Length == 2 && long.TryParse(parts[1], out var at) && DateTimeOffset.UtcNow.ToUnixTimeSeconds() - at < 120 ? parts[0].Trim() : null;
            }
            catch (Exception e) { Log.Error("play request", e); return null; }
        }
    }

    public partial class LauncherState
    {
        /// <summary>Name of the environment variable that carries the ticket to the game (never written to disk by the game or logged here).</summary>
        public const string TicketVariable = "PG_LAUNCH_TICKET";   // how the game gets it (an environment variable)
        /// <summary>Environment variable set to "1" when the launcher started the game (with a ticket or not).</summary>
        public const string LauncherVariable = "PG_LAUNCHER";      // "1": the launcher started it (with a ticket or not)
        /// <summary>Cached <see cref="MachineId"/>.</summary>
        static string machineId;
        /// <summary>Guards <see cref="KeepTicketsFresh"/> against overlapping runs.</summary>
        bool fetchingTickets;

        /// <summary>This PC, for tickets: SHA-256 of "ParasiteGames|" + Windows' MachineGuid, the first 32 hex digits.
        /// The game works it out the same way, so a ticket only works on the PC it was made for.</summary>
        public static string MachineId => machineId ?? (machineId = MakeMachineId());

        /// <summary>Works out the machine id. Only a hash of the MachineGuid leaves the PC, never the GUID itself.</summary>
        static string MakeMachineId()
        {
            var guid = "";
            try
            {
                // Registry64 so a 32-bit process still reads the real value, not the WOW6432 copy.
                using (var k = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey(@"SOFTWARE\Microsoft\Cryptography"))
                    guid = k?.GetValue("MachineGuid") as string ?? "";
            }
            catch (Exception e) { Log.Error("reading the machine id", e); }   // falls back to hashing an empty GUID; the bot and game must agree on the same formula
            using (var sha = SHA256.Create())
            {
                var h = sha.ComputeHash(Encoding.UTF8.GetBytes("ParasiteGames|" + guid.Trim().ToLowerInvariant()));
                return BitConverter.ToString(h).Replace("-", "").ToLowerInvariant().Substring(0, 32);
            }
        }

        /// <summary>A ticket to start a test build: a fresh one from the bot, else (can't reach it) the saved one while it lasts.</summary>
        /// <returns>The signed ticket text, or null if they aren't (or are no longer) a tester or no valid ticket exists.</returns>
        public async Task<string> TicketFor(Game g)
        {
            // The bot checks the tester role live before signing, so a ticket proves the role was held a moment ago.
            var r = await Api.Post("/launcher/ticket", new Dictionary<string, object> { ["game"] = g.Key, ["pc"] = MachineId });
            if (r.Ok && r.Data.Str("ticket") is string t)
            {
                Settings.Tickets[g.Key] = new Dictionary<string, object> { ["ticket"] = t, ["expires"] = r.Data.Long("expires") };
                Settings.Save();
                Log.Write($"launch ticket for {g.Key} until {DateTimeOffset.FromUnixTimeSeconds(r.Data.Long("expires")).LocalDateTime:g}");
                return t;
            }
            if (r.Status == 401 || r.Status == 403)
            {   // not a tester (any more): the saved one goes too
                if (Settings.Tickets.Remove(g.Key)) Settings.Save();
                Log.Write($"launch ticket refused: {r.Error}");
                return null;
            }
            // Any other failure (offline, bot restarting): fall back to the saved ticket if it has more than a minute left.
            var saved = Settings.Tickets.Obj(g.Key);
            if (saved != null && saved.Long("expires") > Now + 60)
            {
                Log.Write($"launch ticket: the saved one (the bot said {r.Status} {r.Error})");
                return saved.Str("ticket");
            }
            Log.Write($"launch ticket: none ({r.Status} {r.Error})");
            return null;
        }

        /// <summary>After a check that says they're a tester: a ticket ahead of time for each installed test build whose
        /// saved one has under 6 hours left, so going offline later doesn't stop them playing.</summary>
        async Task KeepTicketsFresh()
        {
            if (fetchingTickets || Access() != AccessLevel.Tester) return;
            fetchingTickets = true;
            try
            {
                foreach (var g in Games.Where(x => x.Entry.IsPc && x.Entry.TestersOnly && PcGames.Detect(x.Entry.Install) != null).ToList())
                {
                    var saved = Settings.Tickets.Obj(g.Key);
                    if (saved == null || saved.Long("expires") < Now + 6 * 3600) await TicketFor(g);
                }
            }
            catch (Exception e) { Log.Error("tickets", e); }
            finally { fetchingTickets = false; }
        }
    }
}
