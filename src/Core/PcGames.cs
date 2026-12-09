using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

// PcGames.cs: everything about PC games that ship as Inno Setup installers (the Blackthorn test builds): finding what's
// installed, comparing versions, starting the game, downloading an installer (resumable and checksummed), running the
// installer and uninstaller. The download code is shared by SelfUpdate (launcher updates) and Xbox.cs (packages).
// Nothing here talks to the bot except through the Func the caller gives for a fresh signed download link.

namespace ParasiteGames.Launcher.Core
{
    /// <summary>A game found on this PC, read from Windows' list of installed apps.</summary>
    public class Installed
    {
        /// <summary>The install folder, the full DisplayVersion text, its first word (e.g. "1.0.12.0"), and the uninstaller's path.</summary>
        public string Dir, DisplayVersion, Version, Uninstaller;
        /// <summary>True when it's installed for all users (Program Files, from HKLM), false for the current user only.</summary>
        public bool AllUsers;
        /// <summary>The game's exe inside <see cref="Dir"/>.</summary>
        public string ExePath(InstallSpec s) => Path.Combine(Dir, s.Exe);
    }

    /// <summary>One downloadable release as the bot describes it (a game build or a launcher update).</summary>
    public class BuildInfo
    {
        /// <summary>Version number, release title, release notes ("what's new"), installer file name, signed download link, SHA-256, publish date and git tag.</summary>
        public string Version, Title, Notes, File, Url, Sha256, Published, Tag;
        /// <summary>The installer's size in bytes (used for resume and the size check).</summary>
        public long Size;
        /// <summary>True for a pre-release from the nightly channel.</summary>
        public bool Nightly;

        /// <summary>Reads the bot's JSON for a release. Url is only filled in when a link was asked for, and expires after a few minutes.</summary>
        public static BuildInfo From(Dictionary<string, object> d) => d == null ? null : new BuildInfo
        {
            Version = d.Str("version"), Title = d.Str("title"), Notes = d.Str("notes"), File = d.Str("file"), Url = d.Str("url"),
            Sha256 = d.Str("sha256"), Published = d.Str("published"), Tag = d.Str("tag"), Size = d.Long("size"),
        };
    }

    /// <summary>A progress report for the UI's download bar.</summary>
    public class Progress
    {
        /// <summary>Bytes done and bytes in total for the current stage.</summary>
        public long Done, Total;
        /// <summary>Smoothed download speed.</summary>
        public double BytesPerSecond;
        /// <summary>What's happening now.</summary>
        public string Stage;   // "download", "verify", "install"
    }

    /// <summary>An error with a message that is safe and friendly to show to the player as it is.</summary>
    public class LauncherException : Exception
    {
        public LauncherException(string message) : base(message) { }
    }

    /// <summary>Installing, updating and starting PC games that ship as Inno Setup installers (the Blackthorn test builds).</summary>
    public static class PcGames
    {
        // ---- what's installed: Inno Setup writes it where Windows' "Installed apps" reads it ----
        /// <summary>Looks for the game in the registry (current user first, then all users; 64-bit then 32-bit view).</summary>
        /// <returns>What was found, or null if it isn't installed (or its exe is gone, e.g. deleted by hand).</returns>
        public static Installed Detect(InstallSpec spec)
        {
            if (spec?.AppId == null) return null;
            var key = $@"Software\Microsoft\Windows\CurrentVersion\Uninstall\{spec.AppId}_is1";
            foreach (var (hive, all) in new[] { (RegistryHive.CurrentUser, false), (RegistryHive.LocalMachine, true) })
                foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                {
                    try
                    {
                        using (var root = RegistryKey.OpenBaseKey(hive, view))
                        using (var k = root.OpenSubKey(key))
                        {
                            if (k == null) continue;
                            // The registry entry can outlive the files, so also check that the exe is really there.
                            var dir = k.GetValue("InstallLocation") as string;
                            if (string.IsNullOrEmpty(dir) || !File.Exists(Path.Combine(dir, spec.Exe))) continue;
                            var dv = k.GetValue("DisplayVersion") as string ?? "";
                            return new Installed
                            {
                                Dir = dir.TrimEnd('\\'), DisplayVersion = dv, Version = dv.Split(' ')[0], AllUsers = all,
                                Uninstaller = (k.GetValue("UninstallString") as string)?.Trim('"'),
                            };
                        }
                    }
                    catch (Exception e) { Log.Error("reading what's installed", e); }
                }
            return null;
        }

        /// <summary>Compares dotted version numbers part by part as numbers ("1.0.9.0" is older than "1.0.12.0").
        /// Missing parts count as 0 and non-numeric parts as 0.</summary>
        /// <returns>Negative if a is older, 0 if equal, positive if a is newer.</returns>
        public static int CompareVersions(string a, string b)
        {
            int[] P(string v) => (v ?? "0").Split('.', '-', '+').Select(x => int.TryParse(x, out var n) ? n : 0).ToArray();
            var x1 = P(a); var y1 = P(b);
            for (var i = 0; i < Math.Max(x1.Length, y1.Length); i++)
            {
                var c = (i < x1.Length ? x1[i] : 0).CompareTo(i < y1.Length ? y1[i] : 0);
                if (c != 0) return c;
            }
            return 0;
        }

        // ---- running ----
        /// <summary>The game's processes that were started from this install folder (not some other copy).</summary>
        public static Process[] Running(Installed inst, InstallSpec spec)
        {
            if (inst == null) return new Process[0];
            var exe = Path.Combine(inst.Dir, spec.Exe);
            var mine = new List<Process>();
            foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(spec.Exe)))
            {
                try
                {
                    if (string.Equals(p.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase)) mine.Add(p);
                }
                catch (Exception) { mine.Add(p); }   // (can't read its path: assume it's ours)
            }
            return mine.ToArray();
        }

        /// <summary>Starts the game from its own folder. Throws <see cref="LauncherException"/> if the exe is missing.</summary>
        /// <param name="extraArgs">Extra command-line arguments for the game, or null.</param>
        /// <param name="ticket">the launch ticket (a test build checks it), handed over in an environment variable</param>
        public static Process Launch(Installed inst, InstallSpec spec, string extraArgs = null, string ticket = null)
        {
            var exe = inst.ExePath(spec);
            if (!File.Exists(exe)) throw new LauncherException("The game's files are missing. Use Repair to install it again.");
            Log.Write($"launch {spec.Exe} {inst.Version}" + (ticket != null ? " with a launch ticket" : ""));
            var psi = new ProcessStartInfo(exe) { WorkingDirectory = inst.Dir, UseShellExecute = false, Arguments = extraArgs ?? "" };
            psi.EnvironmentVariables[LauncherState.LauncherVariable] = "1";   // (so a build without a ticket says why, and doesn't hand back to the launcher)
            if (ticket != null) psi.EnvironmentVariables[LauncherState.TicketVariable] = ticket;
            return Process.Start(psi);
        }

        // ---- download: resumes after a drop, asks for a fresh link when one runs out, checks size and SHA-256 ----
        /// <summary>Downloads a build's installer. Data goes to "name.part" and is renamed only after the size and SHA-256 check,
        /// so a file with the final name is always complete and good. Safe to call again after a failure or a restart: it resumes.</summary>
        /// <param name="build">What to download (File, Size, Url and Sha256 matter).</param>
        /// <param name="freshLink">Asks the bot for a new signed link; called when there's no link yet or the old one has expired.</param>
        /// <returns>The path of the finished, verified file.</returns>
        /// <param name="folder">where to (the Xbox packages have their own folder); the default keeps only the one installer</param>
        public static async Task<string> Download(BuildInfo build, Func<Task<BuildInfo>> freshLink, IProgress<Progress> progress, CancellationToken ct, string folder = null)
        {
            var into = folder ?? Paths.Downloads;
            Directory.CreateDirectory(into);
            // The file name comes from the bot: strip anything that isn't allowed in a file name (no path tricks).
            var safe = string.Concat(build.File.Split(Path.GetInvalidFileNameChars()));
            var final = Path.Combine(into, safe);
            var part = final + ".part";
            if (folder == null)
                foreach (var old in Directory.GetFiles(Paths.Downloads))   // other builds' leftovers
                    if (!old.StartsWith(final, StringComparison.OrdinalIgnoreCase)) TryDelete(old);

            // Already fully downloaded (for example by a background download): just check it and hand it back.
            if (File.Exists(final) && new FileInfo(final).Length == build.Size && await Verify(final, build, progress, ct).ConfigureAwait(false))
                return final;
            TryDelete(final);

            var url = build.Url;
            var tries = 0;   // failures in a row (reset after each good pass), so a flaky link gives up but a slow one doesn't
            var sw = Stopwatch.StartNew();
            long speedMark = 0; var speedAt = sw.Elapsed;
            double speed = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var have = File.Exists(part) ? new FileInfo(part).Length : 0;
                if (have > build.Size) { TryDelete(part); have = 0; }   // a bigger partial file is junk: start over
                if (have == build.Size) break;
                if (url == null)
                {
                    var fresh = await freshLink().ConfigureAwait(false);
                    url = fresh?.Url ?? throw new LauncherException("Couldn't get a download link. Try again in a minute.");
                }
                try
                {
                    var req = new HttpRequestMessage(HttpMethod.Get, url);
                    // HTTP range request: "Range: bytes=<have>-" asks the server to send only what's missing.
                    if (have > 0) req.Headers.Range = new RangeHeaderValue(have, null);
                    using (var r = await Api.Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                    {
                        var code = (int)r.StatusCode;
                        if (code == 401 || code == 403 || code == 404 || code == 410)   // the signed link ran out: ask the bot for a new one
                        {
                            Log.Write($"download link answered {code}: asking for a fresh one");
                            url = null;
                            if (++tries > 4) throw new LauncherException("The download link kept failing. Try again later.");
                            continue;
                        }
                        if (code == 416) { TryDelete(part); continue; }   // "range not satisfiable": the partial file doesn't fit this file, start over
                        r.EnsureSuccessStatusCode();
                        // 206 Partial Content means the server honoured the range. A plain 200 sends the whole file again.
                        var append = have > 0 && code == 206;
                        if (have > 0) Log.Write(append ? $"download resumes at {have:N0} bytes" : "download starts again (the server didn't resume)");
                        if (!append) have = 0;
                        using (var src = await r.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var dst = new FileStream(part, append ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
                        {
                            var buf = new byte[1 << 16];
                            var lastReport = TimeSpan.Zero;
                            var windowStart = sw.Elapsed;
                            long windowBytes = 0;
                            int n;
                            while ((n = await src.ReadAsync(buf, 0, buf.Length, ct).ConfigureAwait(false)) > 0)
                            {
                                await dst.WriteAsync(buf, 0, n, ct).ConfigureAwait(false);
                                have += n;
                                if (SpeedLimitBytes > 0)   // Settings > Downloads > speed limit
                                {   // sleeps whenever the bytes so far are ahead of what the limit allows for the time elapsed (a 4-second sliding window)
                                    windowBytes += n;
                                    var ahead = windowBytes / (double)SpeedLimitBytes - (sw.Elapsed - windowStart).TotalSeconds;
                                    if (ahead > 0.02) await Task.Delay(TimeSpan.FromSeconds(ahead), ct).ConfigureAwait(false);
                                    if ((sw.Elapsed - windowStart).TotalSeconds > 4) { windowStart = sw.Elapsed; windowBytes = 0; }
                                }
                                if (sw.Elapsed - lastReport > TimeSpan.FromMilliseconds(150))
                                {
                                    lastReport = sw.Elapsed;
                                    var dt = (sw.Elapsed - speedAt).TotalSeconds;
                                    // speed is smoothed (60% old, 40% new) and refreshed about once a second so the number doesn't jitter
                                    if (dt > 1) { speed = speed == 0 ? (have - speedMark) / dt : speed * 0.6 + 0.4 * (have - speedMark) / dt; speedMark = have; speedAt = sw.Elapsed; }
                                    progress?.Report(new Progress { Stage = "download", Done = have, Total = build.Size, BytesPerSecond = speed });
                                }
                            }
                        }
                        tries = 0;
                    }
                }
                catch (Exception e) when (!(e is OperationCanceledException) && !(e is LauncherException))
                {   // a network drop: keep the .part file, wait a little longer each time, and resume (cancel and our own errors pass through)
                    Log.Error("download", e);
                    if (++tries > 6) throw new LauncherException("The download keeps stopping. Check your connection and try again: it carries on where it stopped.");
                    await Task.Delay(TimeSpan.FromSeconds(Math.Min(30, 2 * tries)), ct).ConfigureAwait(false);
                }
            }
            if (!await Verify(part, build, progress, ct).ConfigureAwait(false))
            {   // damaged: delete it so the next try starts clean rather than resuming a bad file
                TryDelete(part);
                throw new LauncherException("The download was damaged (its checksum didn't match), so it was deleted. Try again.");
            }
            File.Move(part, final);
            Log.Write($"downloaded {build.File} ({build.Size:N0} bytes), checksum ok");
            return final;
        }

        /// <summary>The build's installer, if it's already downloaded in full (by a background download).</summary>
        public static string Downloaded(BuildInfo b)
        {
            if (b?.File == null) return null;
            var final = Path.Combine(Paths.Downloads, string.Concat(b.File.Split(Path.GetInvalidFileNameChars())));
            return File.Exists(final) && new FileInfo(final).Length == b.Size ? final : null;
        }

        /// <summary>Checks a file's size and, when the build has one, its SHA-256 (GitHub's own checksum of the release file).
        /// Reads in 1 MB blocks so a 250 MB installer doesn't sit in memory.</summary>
        /// <returns>True if the file is the one the bot described.</returns>
        public static async Task<bool> Verify(string path, BuildInfo build, IProgress<Progress> progress, CancellationToken ct)
        {
            var size = new FileInfo(path).Length;
            if (build.Size > 0 && size != build.Size) return false;
            if (string.IsNullOrEmpty(build.Sha256)) return true;   // (the repo didn't give a checksum: the size has to do)
            using (var sha = SHA256.Create())
            using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, true))
            {
                var buf = new byte[1 << 20];
                long done = 0;
                int n;
                while ((n = await f.ReadAsync(buf, 0, buf.Length, ct).ConfigureAwait(false)) > 0)
                {
                    sha.TransformBlock(buf, 0, n, null, 0);
                    done += n;
                    progress?.Report(new Progress { Stage = "verify", Done = done, Total = size });
                }
                sha.TransformFinalBlock(new byte[0], 0, 0);
                var hex = BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
                var good = string.Equals(hex, build.Sha256.Trim(), StringComparison.OrdinalIgnoreCase);
                if (!good) Log.Write($"checksum mismatch for {Path.GetFileName(path)}");
                return good;
            }
        }

        // ---- install / uninstall ----
        /// <summary>Downloads go no faster than this (bytes per second; 0 = no limit).</summary>
        public static long SpeedLimitBytes;

        /// <summary>Runs the installer silently (spec.Args, plus a log file) and waits for it to finish. Deletes the installer afterwards.
        /// Throws <see cref="LauncherException"/> with a friendly message when it fails.</summary>
        /// <param name="installer">The downloaded, already verified installer.</param>
        /// <param name="dir">a folder for a first install (Settings > Games folder); an update stays where the game is</param>
        public static async Task Install(string installer, InstallSpec spec, IProgress<Progress> progress, CancellationToken ct, string dir = null)
        {
            progress?.Report(new Progress { Stage = "install" });
            var log = Path.Combine(Paths.Data, "install.log");
            var args = $"{spec.Args} /LOG=\"{log}\"";
            // /DIR only for a first install: an update must go where the game already is.
            if (!string.IsNullOrEmpty(dir) && Detect(spec) == null) args += $" /DIR=\"{dir.TrimEnd('\\')}\"";
            Log.Write($"install {Path.GetFileName(installer)} {spec.Args}");
            var p = Process.Start(new ProcessStartInfo(installer, args) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(installer) });
            if (p == null) throw new LauncherException("The installer didn't start.");
            await Task.Run(() => p.WaitForExit(), ct).ConfigureAwait(false);
            Log.Write($"installer exit code {p.ExitCode}");
            switch (p.ExitCode)   // Inno Setup's exit codes: 0 done, 2 the user cancelled, 5 the user (or a file in use) stopped it
            {
                case 0: break;
                case 2: throw new LauncherException("The install was cancelled.");
                case 5: throw new LauncherException("The installer couldn't go on: is the game still running? Close it and try again.");
                default: throw new LauncherException($"The installer failed (code {p.ExitCode}). Details: {log}");
            }
            TryDelete(installer);   // (installed: no need to keep 250 MB around)
        }

        /// <summary>Runs the game's own uninstaller silently and waits. Throws <see cref="LauncherException"/> if it can't be found or fails.</summary>
        public static async Task Uninstall(Installed inst)
        {
            if (inst?.Uninstaller == null || !File.Exists(inst.Uninstaller)) throw new LauncherException("Couldn't find the game's uninstaller.");
            Log.Write($"uninstall {inst.Dir}");
            var p = Process.Start(new ProcessStartInfo(inst.Uninstaller, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART") { UseShellExecute = false });
            await Task.Run(() => p.WaitForExit()).ConfigureAwait(false);
            if (p.ExitCode != 0) throw new LauncherException($"The uninstaller failed (code {p.ExitCode}).");
        }

        /// <summary>Deletes a file if it exists; any failure (in use, no rights) is ignored on purpose.</summary>
        static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch (Exception) { }
        }

        /// <summary>A byte count as "1.2 GB", "250 MB" or "40 KB" for the UI.</summary>
        public static string Size(long bytes) =>
            bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.0} GB" : bytes >= 1L << 20 ? $"{bytes / (double)(1L << 20):0} MB" : $"{Math.Max(1, bytes / 1024)} KB";
    }
}
