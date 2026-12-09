using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

// SelfUpdate.cs: how the launcher replaces itself with a newer version. It reuses the game download code in PcGames.cs,
// so a launcher update gets the same resume, size check and SHA-256 check as a game build.

namespace ParasiteGames.Launcher.Core
{
    /// <summary>
    /// The launcher updates itself from the releases repo: the bot says which launcher release is newest (tag "launcher-v1.2.0")
    /// and gives a short-lived link to its installer. The installer replaces the launcher and starts it again.
    /// </summary>
    public static class SelfUpdate
    {
        /// <summary>Asks the bot for the newest launcher release.</summary>
        /// <returns>The release if it is newer than the running version, else null (also null when the bot can't be reached).</returns>
        public static async Task<BuildInfo> Check(Api api, CancellationToken ct = default)
        {
            // This call carries no download link; the signed link is only requested once the player agrees to update.
            var r = await api.Get("/launcher/update", ct).ConfigureAwait(false);
            if (!r.Ok || r.Data.Str("version") == null) return null;
            var b = BuildInfo.From(r.Data);
            return PcGames.CompareVersions(b.Version, App.Version) > 0 ? b : null;
        }

        /// <summary>Downloads the launcher's installer and starts it silently. The installer closes this launcher,
        /// replaces it and starts the new one, so this method returns just before the launcher exits.</summary>
        /// <param name="latest">The release found by <see cref="Check"/> (not used directly: a fresh signed link is fetched).</param>
        /// <param name="progress">Download progress for the UI.</param>
        public static async Task Run(Api api, BuildInfo latest, IProgress<Progress> progress, CancellationToken ct)
        {
            // GitHub's signed links only last a few minutes, so ask the bot for a new one now, and again
            // if a resumed download finds the old one has run out.
            async Task<BuildInfo> Fresh()
            {
                var r = await api.Get("/launcher/update?link=1", ct).ConfigureAwait(false);
                return r.Ok ? BuildInfo.From(r.Data) : null;
            }
            var withLink = await Fresh().ConfigureAwait(false) ?? throw new LauncherException("Couldn't get the update. Try again later.");
            var dir = Path.Combine(Paths.Downloads, "launcher");
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, withLink.File);
            // (the same download code as the games: resumes, checks the checksum)
            var saved = await DownloadTo(withLink, Fresh, file, progress, ct).ConfigureAwait(false);
            Log.Write($"launcher update {withLink.Version}: starting its installer");
            // Inno Setup switches: no UI, no message boxes, no reboot, close the running launcher so its files can be replaced.
            // /UPDATE=1 is the installer's own flag for "this is an update" (it reopens the launcher afterwards).
            Process.Start(new ProcessStartInfo(saved, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /CLOSEAPPLICATIONS /UPDATE=1") { UseShellExecute = false });
        }

        /// <summary>Downloads the release through <see cref="PcGames.Download"/> and moves the finished file to <paramref name="file"/>.</summary>
        /// <param name="fresh">Gets a new signed link when the old one has expired.</param>
        /// <returns>The path of the installer.</returns>
        static async Task<string> DownloadTo(BuildInfo b, Func<Task<BuildInfo>> fresh, string file, IProgress<Progress> progress, CancellationToken ct)
        {
            // PcGames.Download keeps its files in Downloads\; the launcher's own go one folder down so a game download never sweeps them away
            var tmp = await PcGames.Download(b, fresh, progress, ct).ConfigureAwait(false);
            if (File.Exists(file)) File.Delete(file);
            File.Move(tmp, file);
            return file;
        }
    }
}
