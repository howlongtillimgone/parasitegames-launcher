// Picture loading and caching for the UI: pictures that ship inside the exe, and pictures from the web (saved to disk so
// the launcher still looks right offline). Every returned BitmapImage is frozen, so it can be made on a background
// thread and then handed to the UI thread.
using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace ParasiteGames.Launcher.Core
{
    /// <summary>Pictures from the web (Roblox thumbnails, avatars, gallery pictures), kept on disk so the launcher looks right offline too.</summary>
    public static class Images
    {
        static string Dir => Path.Combine(Paths.Cache, "img");
        // In-progress downloads by cache file, so the same picture asked for twice at once is fetched once.
        static readonly Dictionary<string, Task<bool>> Fetching = new Dictionary<string, Task<bool>>();

        /// <summary>A picture compiled into the exe (the Assets folder). decodeWidth > 0 decodes it smaller to save memory. Null if missing.</summary>
        public static BitmapImage Bundled(string name, int decodeWidth = 0)
        {
            try
            {
                var b = new BitmapImage();
                b.BeginInit();
                b.UriSource = new Uri($"pack://application:,,,/Assets/{name}");
                b.CacheOption = BitmapCacheOption.OnLoad;
                if (decodeWidth > 0) b.DecodePixelWidth = decodeWidth;
                b.EndInit();
                b.Freeze();
                return b;
            }
            catch (Exception e) { Log.Error("bundled picture " + name, e); return null; }
        }

        // The cache file for an address: a hash of the URL, so odd characters in it never matter. SHA-1 is fine here (it is a
        // file name, not security); 24 hex characters keep collisions out of the question for a few hundred pictures.
        static string FileFor(string url)
        {
            using (var sha = SHA1.Create())
                return Path.Combine(Dir, BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(url))).Replace("-", "").Substring(0, 24) + ".img");
        }

        /// <summary>The picture only if it is already on disk (no network), else null. For first paint without waiting.</summary>
        public static BitmapImage CachedOnly(string url, int decodeWidth = 0)
        {
            if (string.IsNullOrEmpty(url)) return null;
            var f = FileFor(url);
            return File.Exists(f) ? Load(f, decodeWidth) : null;
        }

        /// <summary>The picture for an address: from disk if cached, else downloaded and saved. Null on failure.</summary>
        /// <param name="url">The address.</param>
        /// <param name="decodeWidth">If above zero, decode no wider than this many pixels.</param>
        /// <param name="token">the launcher session, for pictures the bot only gives to testers</param>
        public static async Task<BitmapImage> Get(string url, int decodeWidth = 0, string token = null)
        {
            if (string.IsNullOrEmpty(url)) return null;
            var f = FileFor(url);
            if (!File.Exists(f))
            {
                Task<bool> fetch;
                lock (Fetching)   // the same picture asked for twice at once: one download, both wait for it
                {
                    if (!Fetching.TryGetValue(f, out fetch)) Fetching[f] = fetch = Download(url, f, token);
                }
                try { if (!await fetch.ConfigureAwait(false)) return null; }
                finally { lock (Fetching) Fetching.Remove(f); }
            }
            return Load(f, decodeWidth);
        }

        // Downloads to a temporary file and then moves it into place, so a half-written picture is never mistaken for a real one.
        // Returns true when the file exists afterwards (also when another download finished it first, or it was cached).
        static async Task<bool> Download(string url, string file, string token)
        {
            try
            {
                var req = new HttpRequestMessage(HttpMethod.Get, url);
                // The session goes only on requests the caller marked as needing it (the bot's testers-only pictures), never on Roblox's.
                if (token != null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                byte[] bytes;
                using (var r = await Api.Http.SendAsync(req).ConfigureAwait(false))
                {
                    if (!r.IsSuccessStatusCode) { Log.Write($"picture {new Uri(url).Host}: {(int)r.StatusCode}"); return false; }
                    bytes = await r.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                }
                Directory.CreateDirectory(Dir);
                var tmp = file + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
                File.WriteAllBytes(tmp, bytes);
                if (File.Exists(file)) File.Delete(tmp); else File.Move(tmp, file);
                return true;
            }
            catch (Exception e) { Log.Write($"picture {new Uri(url).Host}: {e.GetType().Name}: {e.Message}"); return File.Exists(file); }
        }

        // Reads from memory rather than the file so the file isn't locked. A file that won't decode is deleted, so it is fetched again next time.
        static BitmapImage Load(string file, int decodeWidth = 0)
        {
            try
            {
                var b = new BitmapImage();
                using (var s = new MemoryStream(File.ReadAllBytes(file)))
                {
                    b.BeginInit();
                    b.CacheOption = BitmapCacheOption.OnLoad;
                    if (decodeWidth > 0) b.DecodePixelWidth = decodeWidth;
                    b.StreamSource = s;
                    b.EndInit();
                }
                b.Freeze();
                return b;
            }
            catch (Exception) { try { File.Delete(file); } catch (Exception) { } return null; }
        }

        /// <summary>Deletes every saved picture (Settings > CLEAR PICTURE CACHE). They come back as needed.</summary>
        public static void ClearCache()
        {
            try { if (Directory.Exists(Dir)) Directory.Delete(Dir, true); } catch (Exception e) { Log.Error("clearing pictures", e); }
        }
    }
}
