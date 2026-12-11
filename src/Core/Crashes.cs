// Crash catching for the PC test builds. When a game ends badly, the launcher can offer to send the bot a report (the
// game's log, the error, the PC's basics) so the studio can fix it. Personal names are stripped before anything leaves the PC.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ParasiteGames.Launcher.Core
{
    /// <summary>What the crash catcher sends: the game's log and error (user and PC names taken out) and the PC's basics.</summary>
    public class CrashReport
    {
        /// <summary>The game's build version.</summary>
        public string Version;
        /// <summary>The end of Player.log and the crash error text, both already scrubbed of names (see PlaySession.Scrub).</summary>
        public string Log, Error;
        /// <summary>The game's exit code and how long the session ran.</summary>
        public int ExitCode, Minutes;
        /// <summary>Windows, CPU, GPU and RAM (from PcInfo). No names, no serial numbers.</summary>
        public Dictionary<string, object> Pc;
    }

    /// <summary>
    /// Watches a play session of a Unity game: how long it ran, and whether it crashed. Unity writes a crash folder
    /// (%TEMP%\&lt;company&gt;\&lt;product&gt;\Crashes\Crash_…, with error.log) when the game dies, and the game's own log is
    /// Player.log in AppData\LocalLow\&lt;company&gt;\&lt;product&gt;. For Blackthorn both names are "Blackthorn".
    /// </summary>
    public class PlaySession
    {
        /// <summary>The game being played and the build version that was started.</summary>
        public readonly Game Game;
        public readonly string Version;
        public readonly DateTime Started = DateTime.Now;
        public bool StoppedByLauncher;   // (the self-test stops the game itself: not a crash)
        readonly HashSet<string> crashDirsBefore;   // crash folders that already existed, so only a new one counts as this session's
        readonly string company, product;

        /// <param name="company">Unity's company and product names (they decide the crash and log folders).</param>
        public PlaySession(Game game, string version, string company = "Blackthorn", string product = "Blackthorn")
        {
            Game = game;
            Version = version;
            this.company = company;
            this.product = product;
            crashDirsBefore = new HashSet<string>(CrashDirs(), StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>How long the session has run, in whole minutes.</summary>
        public int Minutes => (int)Math.Round((DateTime.Now - Started).TotalMinutes);

        /// <summary>1.8: the stutters the game logged this session ("[Hitch] 83 ms ..." lines in Player.log; the game logs at most one
        /// a second after a burst of five) and the worst one in milliseconds. Read right after the game ends; (0, 0) if there's no log.</summary>
        public (int count, int worstMs) Stutters()
        {
            try
            {
                if (!File.Exists(PlayerLog)) return (0, 0);
                int n = 0, worst = 0;
                foreach (var line in File.ReadLines(PlayerLog))
                {
                    if (!line.StartsWith("[Hitch] ")) continue;
                    n++;
                    var end = line.IndexOf(" ms", 8, StringComparison.Ordinal);
                    if (end > 8 && int.TryParse(line.Substring(8, end - 8), out var ms) && ms > worst) worst = ms;
                }
                return (n, worst);
            }
            catch (Exception) { return (0, 0); }
        }

        string CrashRoot => Path.Combine(Path.GetTempPath(), company, product, "Crashes");
        /// <summary>Unity's own log of the last run (it is overwritten at every start, so it must be read right after the game ends).</summary>
        public string PlayerLog => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow", company, product, "Player.log");

        // Never throws: a missing or locked folder simply means "no crashes".
        IEnumerable<string> CrashDirs()
        {
            try { return Directory.Exists(CrashRoot) ? Directory.GetDirectories(CrashRoot) : new string[0]; }
            catch (Exception) { return new string[0]; }
        }

        /// <summary>The end of the game's last log (the last ~400 KB), names taken out, for a bug report. Null when there's none.</summary>
        public static string LastLog(string company = "Blackthorn", string product = "Blackthorn")
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow", company, product, "Player.log");
            return File.Exists(path) ? Scrub(Tail(path, 400_000)) : null;
        }

        /// <summary>A crash report, if this session ended in one (else null). Call it once, right after the game process exits.</summary>
        /// <param name="exitCode">The game's exit code. A normal quit is 0, so only a new crash folder or a non-zero code counts.</param>
        public CrashReport Check(int exitCode)
        {
            if (StoppedByLauncher) return null;
            // The newest crash folder that wasn't there when the session started.
            var fresh = CrashDirs().Where(d => !crashDirsBefore.Contains(d)).OrderByDescending(Directory.GetLastWriteTime).FirstOrDefault();
            if (fresh == null && exitCode == 0) return null;
            string error = null;
            if (fresh != null)
            {
                var err = Path.Combine(fresh, "error.log");
                if (File.Exists(err)) error = Tail(err, 2000);
            }
            var log = File.Exists(PlayerLog) ? Tail(PlayerLog, 400_000) : null;   // the last ~400 KB: the end is where the trouble is
            if (error == null && log != null)
            {   // no crash folder: the last exception in the log says most
                var i = log.LastIndexOf("Exception", StringComparison.Ordinal);
                if (i >= 0) error = log.Substring(Math.Max(0, i - 300), Math.Min(900, log.Length - Math.Max(0, i - 300)));
            }
            Log.Write($"crash caught: {Game.Key} {Version}, exit {exitCode}, crash folder {(fresh != null ? "yes" : "no")}");
            return new CrashReport { Version = Version, ExitCode = exitCode, Minutes = Minutes, Log = Scrub(log), Error = Scrub(error), Pc = PcInfo() };
        }

        // The last "chars" bytes of a file, read with sharing allowed because the game may still be closing it. Null on failure.
        static string Tail(string path, int chars)
        {
            try
            {
                using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    var take = (int)Math.Min(f.Length, chars);
                    f.Seek(-take, SeekOrigin.End);
                    var buf = new byte[take];
                    var n = f.Read(buf, 0, take);
                    // Cut from the middle of the file, the first bytes can be the end of a UTF-8 character (10xxxxxx):
                    // skip them, so the text starts at a whole character instead of a "?".
                    var start = 0;
                    if (take < f.Length) while (start < n && (buf[start] & 0xC0) == 0x80) start++;
                    return Encoding.UTF8.GetString(buf, start, n - start);
                }
            }
            catch (Exception e) { Log.Error("reading " + Path.GetFileName(path), e); return null; }
        }

        /// <summary>Takes the Windows user name, PC name and profile folder out of a log before it leaves the PC.
        /// Paths in logs often contain the player's name (C:\Users\name\...), and the report goes to the studio's bot.</summary>
        public static string Scrub(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var user = Environment.UserName;
            var pc = Environment.MachineName;
            // "(?!\w)": a whole name only, never the start of a longer one (C:\Users\sam is not C:\Users\samantha).
            string Replace(string t, string pattern, string with) => Regex.Replace(t, pattern + @"(?!\w)", with.Replace("$", "$$"), RegexOptions.IgnoreCase);
            // Most specific first: the whole profile path, in both slash styles.
            if (!string.IsNullOrEmpty(profile))
            {
                text = Replace(text, Regex.Escape(profile), @"C:\Users\<user>");
                text = Replace(text, Regex.Escape(profile.Replace('\\', '/')), "C:/Users/<user>");
            }
            // Then the user name, but only where it is a folder in a Users folder (another drive, the other slash, doubled
            // \\ in JSON): anywhere else it could be an ordinary word of the log, and a short name would mangle it.
            if (!string.IsNullOrEmpty(user)) text = Replace(text, @"(?<=[\\/]Users[\\/]+)" + Regex.Escape(user), "<user>");
            // Then the PC name. Very short names (1-2 characters) are skipped, since replacing them would mangle the log.
            if (pc?.Length > 2) text = Regex.Replace(text, Regex.Escape(pc), "<pc>", RegexOptions.IgnoreCase);
            return text;
        }

        // Windows' MEMORYSTATUSEX, for GlobalMemoryStatusEx (the field order matters).
        [StructLayout(LayoutKind.Sequential)]
        struct MemoryStatus
        {
            public uint Length, Load;
            public ulong Total, Avail, TotalPage, AvailPage, TotalVirtual, AvailVirtual, AvailExtended;
        }

        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MemoryStatus s);

        /// <summary>The PC's basics for a report: Windows version, CPU, graphics card(s) and RAM. Read from the registry; "?" when unknown.</summary>
        public static Dictionary<string, object> PcInfo()
        {
            string Reg(string key, string name)
            {
                try { using (var k = Registry.LocalMachine.OpenSubKey(key)) return (k?.GetValue(name) as string)?.Trim(); }
                catch (Exception) { return null; }
            }
            var os = $"{Reg(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "ProductName")} {Reg(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "DisplayVersion")}".Trim();
            var cpu = Reg(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString");
            var gpus = new List<string>();
            // Graphics adapters are the numbered subkeys (0000, 0001...) of the display device class; "Basic" is Windows' fallback driver.
            try
            {
                using (var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}"))
                    foreach (var sub in cls?.GetSubKeyNames() ?? new string[0])
                        if (sub.Length == 4 && int.TryParse(sub, out _))
                            using (var k = cls.OpenSubKey(sub))
                                if (k?.GetValue("DriverDesc") is string d && !gpus.Contains(d) && !d.Contains("Basic")) gpus.Add(d);
            }
            catch (Exception) { }
            var m = new MemoryStatus { Length = (uint)Marshal.SizeOf(typeof(MemoryStatus)) };
            var ram = GlobalMemoryStatusEx(ref m) ? $"{Math.Round(m.Total / 1073741824.0)} GB" : "?";
            return new Dictionary<string, object> { ["os"] = os, ["cpu"] = cpu ?? "?", ["gpu"] = gpus.Count > 0 ? string.Join(" + ", gpus) : "?", ["ram"] = ram };
        }
    }
}
