using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

// Settings.cs: where the launcher keeps its files (Paths) and what it remembers between runs (Settings, saved as
// settings.json). The Discord session token and the optional Xbox password are the only secrets stored, and both are
// encrypted with Windows DPAPI for the current Windows user, so another user or another PC can't read them.

namespace ParasiteGames.Launcher.Core
{
    /// <summary>Folders and files the launcher uses, all under one data folder.</summary>
    public static class Paths
    {
        /// <summary>The data folder: %LOCALAPPDATA%\ParasiteGames\Launcher, or the PG_LAUNCHER_DATA folder when set (the self-test uses this to stay out of the real data).</summary>
        public static readonly string Data = Environment.GetEnvironmentVariable("PG_LAUNCHER_DATA") is string d && d.Length > 0
            ? d : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ParasiteGames", "Launcher");
        /// <summary>Downloaded pictures and other cached web data.</summary>
        public static string Cache => Path.Combine(Data, "cache");
        /// <summary>Partly or fully downloaded installers and packs.</summary>
        public static string Downloads => Path.Combine(Data, "downloads");
        /// <summary>The launcher's log (it never holds tokens or signed links).</summary>
        public static string LogFile => Path.Combine(Data, "launcher.log");
        /// <summary>The settings file, see <see cref="Settings"/>.</summary>
        public static string SettingsFile => Path.Combine(Data, "settings.json");
        /// <summary>The folder the launcher's exe lives in (where launcher.json sits).</summary>
        public static string AppDir => Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
    }

    /// <summary>The launcher's own settings. The session token is kept encrypted for this Windows user only (DPAPI).</summary>
    public class Settings
    {
        /// <summary>The bot's address (launcher.json next to the program, or --api)</summary>
        public string Api;
        /// <summary>The catalog key of the game page last opened.</summary>
        public string SelectedGame = "rngquest";
        /// <summary>When the bot last said who they are (unix seconds)</summary>
        public long LastCheck;
        /// <summary>...and whether they were a tester then</summary>
        public bool LastTester;
        /// <summary>How long a tester can still play installed builds while the bot can't be reached</summary>
        public double OfflineHours = 12;
        /// <summary>Shown while offline</summary>
        public Dictionary<string, object> LastMe;
        /// <summary>Game key -> terms hash accepted</summary>
        public Dictionary<string, object> Accepted = new Dictionary<string, object>();
        /// <summary>Game family -> the edition last looked at</summary>
        public Dictionary<string, object> Editions = new Dictionary<string, object>();
        /// <summary>1.8: other testers see your name under "playing now" while you play a test build (the count always includes you)</summary>
        public bool SharePlaying = true;
        /// <summary>1.8: edition key -> the newest build seen on its TESTING tab (newer ones are marked NEW there)</summary>
        public Dictionary<string, object> SeenBuilds = new Dictionary<string, object>();
        /// <summary>Game key -> its last launch ticket {ticket, expires}</summary>
        public Dictionary<string, object> Tickets = new Dictionary<string, object>();
        /// <summary>A launcher version the player chose to skip, so the update banner stays away until a newer one.</summary>
        public string SkippedLauncherVersion;
        /// <summary>The X hides it to the tray (downloads carry on); Quit from the tray menu</summary>
        public bool CloseToTray = true;
        /// <summary>With Windows: straight to the tray</summary>
        public bool StartMinimised;
        /// <summary>No moving smoke, veins, zooms or the start-up reveal</summary>
        public bool ReduceMotion;
        /// <summary>Tray balloons: a new build, a finished download</summary>
        public bool Notifications = true;
        /// <summary>Where new PC games install (null: the installer's own default)</summary>
        public string GamesFolder;
        /// <summary>Downloads, KB/s (0: no limit)</summary>
        public int SpeedLimitKB;
        /// <summary>The newest news item seen, for the NEWS badge</summary>
        public string LastNewsSeen;
        /// <summary>A new build downloads by itself, so Update just installs</summary>
        public bool BackgroundDownloads = true;
        /// <summary>The Dev Mode Xbox (its Device Portal), and its certificate as first seen</summary>
        public string XboxHost, XboxUser, XboxCert;
        /// <summary>1.7: the current Xbox's name ("Living room"), and every Xbox set up on this PC (the current one too):
        /// each {"name", "host", "user", "cert", "pass"}, the password DPAPI-encrypted as XboxPass is.</summary>
        public string XboxName;
        public List<Dictionary<string, object>> XboxConsoles = new List<Dictionary<string, object>>();
        /// <summary>1.7: download a new Xbox build as soon as it's out (default on), and install it on the Xbox by itself (off).</summary>
        public bool XboxAhead = true, XboxAutoUpdate;
        /// <summary>Its password, encrypted for this Windows user (only when they chose to remember it)</summary>
        public string XboxPass;
        /// <summary>Updates download only what changed (a release's file list), when they can</summary>
        public bool SmallerUpdates = true;
        /// <summary>The nightly channel (GitHub pre-releases), for members allowed it</summary>
        public bool Nightly;
        /// <summary>"Playing ParasiteGames" on their Discord profile</summary>
        public bool DiscordStatus = true;
        /// <summary>The feedback form after a long enough play session</summary>
        public bool AskFeedback = true;
        /// <summary>The games' music, 0..100 (0: off)</summary>
        public int MusicVolume = 30;
        /// <summary>Clicks, hovers, page turns</summary>
        public bool UiSounds = true;
        /// <summary>The speaker in the top bar</summary>
        public bool Muted;
        /// <summary>A note before RNG Quest's world boss</summary>
        public bool AlertBoss = true;
        /// <summary>Discord events about to start / starting</summary>
        public bool AlertEvents = true;
        /// <summary>A new RNG Quest code</summary>
        public bool AlertCodes = true;
        /// <summary>Codes already alerted (or there before the first look)</summary>
        public List<string> SeenCodes = new List<string>();
        /// <summary>The launcher has looked at RNG Quest's codes once (from then on, every new code alerts).</summary>
        public bool CodesPrimed;
        /// <summary>Quiet hours: no pop-ups (tray notes, alerts) from QuietFrom to QuietTo o'clock; the inbox still gets everything.</summary>
        public bool QuietHours;
        public int QuietFrom = 22, QuietTo = 8;
        /// <summary>Blackthorn achievements go to the bot (/achievements, the website). AchievementsSig/At: the last sync.</summary>
        public bool ShareAchievements = true;
        /// <summary>Controller mode: a gamepad drives the launcher; BigScreenAuto goes big screen as soon as it's used.</summary>
        public bool ControllerOn = true, BigScreenAuto;
        public string AchievementsSig;
        public long AchievementsAt;
        /// <summary>Sessions to send when the bot can be reached again</summary>
        public List<object> PendingPlaytime = new List<object>();
        /// <summary>The session token as stored: DPAPI-encrypted, then base64. Never holds plain text.</summary>
        string tokenBlob;

        /// <summary>Extra secret bytes mixed into DPAPI, so another program running as the same user can't decrypt the blob by accident.</summary>
        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("ParasiteGames.Launcher.session.v1");

        /// <summary>The launcher session token (plain text in memory only). Null when signed out, or when the stored blob can't
        /// be decrypted (copied from another Windows user or PC), which simply means "signed out".</summary>
        public string Token
        {
            get
            {
                if (string.IsNullOrEmpty(tokenBlob)) return null;
                try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(tokenBlob), Entropy, DataProtectionScope.CurrentUser)); }
                catch (Exception) { return null; }
            }
            set
            {
                tokenBlob = string.IsNullOrEmpty(value) ? null
                    : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value), Entropy, DataProtectionScope.CurrentUser));
            }
        }

        /// <summary>Reads settings.json. A missing, unreadable or half-written file gives the defaults, never an error.
        /// Each key falls back to its default, so old files keep working when new settings are added.</summary>
        public static Settings Load()
        {
            var s = new Settings();
            var d = File.Exists(Paths.SettingsFile) ? Json.Parse(SafeRead(Paths.SettingsFile)) : null;
            if (d != null)
            {
                s.SelectedGame = d.Str("selected", s.SelectedGame);
                s.LastCheck = d.Long("last_check");
                s.LastTester = d.Bool("last_tester");
                s.OfflineHours = d.Num("offline_hours", 12);
                s.LastMe = d.Obj("last_me");
                s.Accepted = d.Obj("accepted") ?? new Dictionary<string, object>();
                s.Editions = d.Obj("editions") ?? new Dictionary<string, object>();
                s.SeenBuilds = d.Obj("seen_builds") ?? new Dictionary<string, object>();
                s.SharePlaying = d.Bool("share_playing", true);
                s.Tickets = d.Obj("tickets") ?? new Dictionary<string, object>();
                s.tokenBlob = d.Str("session");
                s.SkippedLauncherVersion = d.Str("skipped_launcher");
                s.CloseToTray = d.Bool("close_to_tray", true);
                s.StartMinimised = d.Bool("start_minimised");
                s.ReduceMotion = d.Bool("reduce_motion");
                s.Notifications = d.Bool("notifications", true);
                s.GamesFolder = d.Str("games_folder");
                s.SpeedLimitKB = (int)d.Long("speed_limit_kb");
                s.LastNewsSeen = d.Str("last_news");
                s.BackgroundDownloads = d.Bool("background_downloads", true);
            s.SmallerUpdates = d.Bool("smaller_updates", true);
            s.XboxHost = d.Str("xbox_host"); s.XboxUser = d.Str("xbox_user"); s.XboxCert = d.Str("xbox_cert"); s.XboxPass = d.Str("xbox_pass");
            s.XboxName = d.Str("xbox_name"); s.XboxConsoles = d.Arr("xbox_consoles"); s.XboxAhead = d.Bool("xbox_ahead", true); s.XboxAutoUpdate = d.Bool("xbox_auto_update");
                s.Nightly = d.Bool("nightly");
                s.DiscordStatus = d.Bool("discord_status", true);
                s.AskFeedback = d.Bool("ask_feedback", true);
                s.MusicVolume = (int)d.Long("music_volume", 30);
                s.UiSounds = d.Bool("ui_sounds", true);
                s.Muted = d.Bool("muted");
                s.AlertBoss = d.Bool("alert_boss", true);
                s.AlertEvents = d.Bool("alert_events", true);
                s.AlertCodes = d.Bool("alert_codes", true);
                if (d.Get("seen_codes") is System.Collections.IEnumerable sc && !(d.Get("seen_codes") is string)) foreach (var x in sc) if (x is string code) s.SeenCodes.Add(code);
                s.CodesPrimed = d.Bool("codes_primed", s.SeenCodes.Count > 0);
                s.QuietHours = d.Bool("quiet_hours"); s.QuietFrom = (int)d.Long("quiet_from", 22); s.QuietTo = (int)d.Long("quiet_to", 8);
                s.ShareAchievements = d.Bool("share_achievements", true); s.ControllerOn = d.Bool("controller", true); s.BigScreenAuto = d.Bool("big_screen_auto"); s.AchievementsSig = d.Str("achievements_sig"); s.AchievementsAt = d.Long("achievements_at");   // (older settings: primed if it had seen codes)
                if (d.Get("pending_playtime") is System.Collections.IEnumerable pp) foreach (var x in pp) s.PendingPlaytime.Add(x);
                s.Api = d.Str("api");   // (an override someone set by hand; normally empty)
            }
            return s;
        }

        /// <summary>Reads a file, or returns null if it's locked or unreadable (Json.Parse treats null as "nothing").</summary>
        static string SafeRead(string path)
        {
            try { return File.ReadAllText(path); } catch (Exception) { return null; }
        }

        /// <summary>Writes settings.json. Writes to a .tmp file first and then swaps it in, so a crash or power cut mid-write
        /// can't leave a broken settings file. Failure is logged, not thrown (losing a setting must not crash the launcher).</summary>
        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Paths.Data);
                var d = new Dictionary<string, object>
                {
                    ["selected"] = SelectedGame, ["last_check"] = LastCheck, ["last_tester"] = LastTester,
                    ["offline_hours"] = OfflineHours, ["last_me"] = LastMe, ["accepted"] = Accepted,
                    ["session"] = tokenBlob, ["skipped_launcher"] = SkippedLauncherVersion,
                    ["close_to_tray"] = CloseToTray, ["start_minimised"] = StartMinimised, ["reduce_motion"] = ReduceMotion,
                    ["notifications"] = Notifications, ["games_folder"] = GamesFolder, ["speed_limit_kb"] = SpeedLimitKB,
                    ["last_news"] = LastNewsSeen, ["background_downloads"] = BackgroundDownloads, ["smaller_updates"] = SmallerUpdates, ["xbox_host"] = XboxHost, ["xbox_user"] = XboxUser, ["xbox_cert"] = XboxCert, ["xbox_pass"] = XboxPass, ["xbox_name"] = XboxName, ["xbox_consoles"] = XboxConsoles, ["xbox_ahead"] = XboxAhead, ["xbox_auto_update"] = XboxAutoUpdate, ["nightly"] = Nightly,
                    ["discord_status"] = DiscordStatus, ["ask_feedback"] = AskFeedback, ["pending_playtime"] = PendingPlaytime,
                    ["music_volume"] = MusicVolume, ["ui_sounds"] = UiSounds, ["muted"] = Muted, ["editions"] = Editions, ["seen_builds"] = SeenBuilds, ["share_playing"] = SharePlaying, ["tickets"] = Tickets,
                    ["alert_boss"] = AlertBoss, ["alert_events"] = AlertEvents, ["alert_codes"] = AlertCodes, ["seen_codes"] = SeenCodes, ["codes_primed"] = CodesPrimed, ["quiet_hours"] = QuietHours, ["quiet_from"] = QuietFrom, ["quiet_to"] = QuietTo,
                    ["share_achievements"] = ShareAchievements, ["controller"] = ControllerOn, ["big_screen_auto"] = BigScreenAuto, ["achievements_sig"] = AchievementsSig, ["achievements_at"] = AchievementsAt,
                };
                var tmp = Paths.SettingsFile + ".tmp";
                File.WriteAllText(tmp, Json.Write(d));
                for (var attempt = 0; ; attempt++)
                {
                    try
                    {
                        // File.Replace is an atomic swap (no backup file is kept: the last argument is null).
                        if (File.Exists(Paths.SettingsFile)) File.Replace(tmp, Paths.SettingsFile, null);
                        else File.Move(tmp, Paths.SettingsFile);
                        break;
                    }
                    catch (IOException) when (attempt < 4)
                    {   // the file held open for a moment (an antivirus scan, a backup tool): try again shortly
                        System.Threading.Thread.Sleep(60 * (attempt + 1));
                    }
                    catch (IOException)
                    {   // still locked: overwrite in place rather than lose the change
                        File.Copy(tmp, Paths.SettingsFile, true);
                        File.Delete(tmp);
                        break;
                    }
                }
            }
            catch (Exception e) { Log.Error("saving settings", e); }
        }

        /// <summary>The bot's address: --api, then settings.json, then launcher.json next to the program.
        /// Falls back to the bot on this PC (port 8792) so a development build still works with no config.</summary>
        /// <param name="fromArgs">The --api command-line value, or null.</param>
        public static string ResolveApi(string fromArgs, Settings s)
        {
            if (!string.IsNullOrEmpty(fromArgs)) return fromArgs.TrimEnd('/');
            if (!string.IsNullOrEmpty(s.Api)) return s.Api.TrimEnd('/');
            try
            {
                var cfg = Json.Parse(File.ReadAllText(Path.Combine(Paths.AppDir, "launcher.json")));
                var api = cfg.Str("api");
                if (!string.IsNullOrEmpty(api)) return api.TrimEnd('/');
            }
            catch (Exception e) { Log.Error("reading launcher.json", e); }
            return "http://localhost:8792";
        }
    }
}
