using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

// Delta.cs: "smaller updates" (1.5). Instead of downloading a whole 250 MB installer for every new build, the launcher
// downloads only the pieces of the game that changed.
//
// How it works:
//  * Every file of a build is cut into chunks by its CONTENT (content-defined chunking, FastCDC style: a rolling "gear"
//    hash decides where a chunk ends). Because cut points depend on the bytes and not on their position, inserting or
//    changing data in a file only changes the chunks around it; the rest keep the same hash.
//  * Each chunk is named by the first 16 bytes of its SHA-256. A release's "file list" (.files.gz) says which chunks make
//    up each file and where every chunk lives; its "pack" (.pack) holds only the chunks no earlier release already has.
//  * Publishing (Make / Tool, run as "ParasiteGamesLauncher.exe --make-delta") builds the list and pack from a build folder.
//  * Updating (Update) cuts the installed files the same way, works out which chunks are missing, fetches just those with
//    HTTP range requests into the packs, rebuilds the changed files in a staging folder, verifies each with a whole-file
//    SHA-256, and only then swaps them in. If anything fails the old files are put back, and the caller falls back to
//    the normal installer.
// The same code does VERIFY FILES (repair): compare the installed files with the newest list and fetch what's damaged.

namespace ParasiteGames.Launcher.Core
{
    /// <summary>One chunk of a file: identified by hash, and located inside one release's pack.</summary>
    public class DeltaChunk
    {
        public string Hash;      // the first 16 bytes of its SHA-256, in hex
        public int Pack;         // which release's pack holds it (DeltaManifest.Packs)
        public long Offset;      // where, in that pack
        public int Stored;       // its deflated length there, or 0 when it's kept as it is (Raw bytes)
        public int Raw;          // its length in the file
        /// <summary>How many bytes the chunk takes in the pack (what a range request has to fetch).</summary>
        public int InPack => Stored > 0 ? Stored : Raw;
    }

    /// <summary>One file of a build: its path, size, whole-file checksum and the chunks that make it up, in order.</summary>
    public class DeltaFile
    {
        public string Path;      // relative, with "/"
        public long Size;
        public string Sha;       // the whole file's SHA-256, checked after it's put together
        /// <summary>Indexes into <see cref="DeltaManifest.Chunks"/>.</summary>
        public int[] Chunks;
    }

    /// <summary>A build's file list: every file cut into chunks by content, and where each chunk can be downloaded.</summary>
    public class DeltaManifest
    {
        /// <summary>Catalog key, version and release tag of the build; and the text the installer puts in Windows' Installed apps.</summary>
        public string Game, Version, Tag, DisplayVersion, DisplayName;
        public List<string> Packs = new List<string>();   // release tags; each release has one .pack
        /// <summary>Every distinct chunk of the build.</summary>
        public List<DeltaChunk> Chunks = new List<DeltaChunk>();
        /// <summary>Every file of the build.</summary>
        public List<DeltaFile> Files = new List<DeltaFile>();

        /// <summary>A JSON number (any numeric type) as a long; null counts as 0.</summary>
        static long L(object o) => o == null ? 0 : Convert.ToInt64(o);

        /// <summary>Reads a gzip-compressed file list. The file list comes from the network, so it is checked hard: a path
        /// that climbs out of the game folder (".."), is rooted, or a chunk or pack index out of range is refused
        /// (<see cref="InvalidDataException"/>) before anything is written to disk.</summary>
        public static DeltaManifest Parse(byte[] gz)
        {
            string text;
            using (var z = new GZipStream(new MemoryStream(gz), CompressionMode.Decompress))
            using (var r = new StreamReader(z, Encoding.UTF8)) text = r.ReadToEnd();
            var d = Json.Parse(text) ?? throw new InvalidDataException("the file list isn't JSON");
            // Compact on purpose: chunks and files are JSON arrays, not objects (a build has tens of thousands of chunks).
            if (d.Long("v") != 1) throw new InvalidDataException("a file list from a newer launcher");
            var m = new DeltaManifest
            {
                Game = d.Str("game"), Version = d.Str("version"), Tag = d.Str("tag"), DisplayVersion = d.Str("display_version"), DisplayName = d.Str("display_name"),
            };
            foreach (var t in (IEnumerable)d.Get("packs")) m.Packs.Add((string)t);
            foreach (IList c in (IEnumerable)d.Get("chunks"))
                m.Chunks.Add(new DeltaChunk { Hash = (string)c[0], Pack = (int)L(c[1]), Offset = L(c[2]), Stored = (int)L(c[3]), Raw = (int)L(c[4]) });
            foreach (IList f in (IEnumerable)d.Get("files"))
                m.Files.Add(new DeltaFile { Path = (string)f[0], Size = L(f[1]), Sha = (string)f[2], Chunks = ((IEnumerable)f[3]).Cast<object>().Select(x => (int)L(x)).ToArray() });
            foreach (var c in m.Chunks)
                if (c.Pack < 0 || c.Pack >= m.Packs.Count || c.Raw <= 0) throw new InvalidDataException("a broken file list");
            foreach (var f in m.Files)
                if (f.Path.Contains("..") || Path.IsPathRooted(f.Path) || f.Chunks.Any(i => i < 0 || i >= m.Chunks.Count)) throw new InvalidDataException("a broken file list");
            return m;
        }

        /// <summary>The file list in the same gzip+JSON form <see cref="Parse"/> reads.</summary>
        public byte[] Write()
        {
            var d = new Dictionary<string, object>
            {
                ["v"] = 1, ["game"] = Game, ["version"] = Version, ["tag"] = Tag, ["display_version"] = DisplayVersion, ["display_name"] = DisplayName,
                ["made"] = DateTime.UtcNow.ToString("s") + "Z", ["packs"] = Packs,
                ["chunks"] = Chunks.Select(c => new object[] { c.Hash, c.Pack, c.Offset, c.Stored, c.Raw }).ToList(),
                ["files"] = Files.Select(f => new object[] { f.Path, f.Size, f.Sha, f.Chunks }).ToList(),
            };
            using (var ms = new MemoryStream())
            {
                using (var z = new GZipStream(ms, CompressionLevel.Optimal, true))
                {
                    var b = Encoding.UTF8.GetBytes(Json.Write(d));
                    z.Write(b, 0, b.Length);
                }
                return ms.ToArray();
            }
        }
    }

    /// <summary>What an update or repair did (shown in the toast; the self-test checks it).</summary>
    public class DeltaResult
    {
        public long Downloaded;   // bytes fetched from the packs for this update (earlier tries and the background too)
        public long Total;        // the build's size on disk
        /// <summary>Files rebuilt (changed or missing), files deleted (the old build's, not in the new one), and files left alone.</summary>
        public int Rebuilt, Removed, Unchanged;
        public bool Prepared;     // only downloaded (a background download): Update puts it together
    }

    /// <summary>
    /// Smaller updates (1.5). A release can carry a file list and a pack next to its installer (tools/publish.ps1 makes
    /// them with --make-delta). Updating, the launcher cuts the installed files into chunks the same way, downloads only
    /// the chunks it doesn't have (HTTP range requests into the packs), puts the changed files together next to the
    /// game, checks each one's SHA-256, then swaps them in (putting the old ones back if anything fails) and deletes
    /// the old build's files the new build doesn't have. Repair ("Verify files") is the same against the installed build. When a
    /// release has no file list, the game is installed for all users (Program Files), most of the build changed, or
    /// anything goes wrong, the installer is downloaded instead, as before.
    /// </summary>
    public static class Delta
    {
        // ===================================================================================== cutting files into chunks
        /// <summary>Chunk size limits in bytes: never shorter than 16 KB, about 64 KB on average, never longer than 256 KB.
        /// These (and the masks and Gear table) must never change: they define where chunks end, and a published file list
        /// only matches when the launcher cuts files in exactly the same places.</summary>
        public const int MinChunk = 16 << 10, AvgChunk = 64 << 10, MaxChunk = 256 << 10;
        /// <summary>"Normalised chunking": a stricter mask (more bits must be zero) before the average size and a looser one after,
        /// which pulls chunk sizes towards the average without a hard cut-off.</summary>
        const ulong MaskS = ((1UL << 18) - 1) << 46, MaskL = ((1UL << 14) - 1) << 50;   // harder before the average size, easier after
        /// <summary>256 pseudo-random 64-bit numbers, one per byte value, mixed into the rolling hash.</summary>
        static readonly ulong[] Gear = MakeGear();

        /// <summary>Builds the gear table.</summary>
        static ulong[] MakeGear()
        {   // a fixed table (splitmix64 from "Parasite"): the launcher and --make-delta must cut every file the same way
            var g = new ulong[256];
            var x = 0x5061726173697465UL;
            for (var i = 0; i < 256; i++)
            {
                x += 0x9E3779B97F4A7C15UL;
                var z = x;
                z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
                g[i] = z ^ (z >> 31);
            }
            return g;
        }

        /// <summary>Where the next chunk ends (FastCDC): decided by the bytes, so an insertion only changes the chunks around it.</summary>
        /// <param name="b">Buffer holding the data.</param>
        /// <param name="start">Where the chunk begins in the buffer.</param>
        /// <param name="n">How many bytes are available from start.</param>
        /// <returns>The chunk's length.</returns>
        static int Cut(byte[] b, int start, int n)
        {
            if (n <= MinChunk) return n;   // the tail of a file: whatever is left is one chunk
            // The first MinChunk bytes can never hold a cut, so the hash starts at MinChunk. The rolling hash h shifts left each
            // byte, so old bytes fall off the top: a cut depends only on the last ~64 bytes (that's what makes it local).
            int end = Math.Min(n, MaxChunk), normal = Math.Min(end, AvgChunk), i = MinChunk;
            ulong h = 0;
            for (; i < normal; i++) { h = (h << 1) + Gear[b[start + i]]; if ((h & MaskS) == 0) return i + 1; }
            for (; i < end; i++) { h = (h << 1) + Gear[b[start + i]]; if ((h & MaskL) == 0) return i + 1; }
            return end;
        }

        /// <summary>Reads a stream to the end and hands over each chunk: (buffer, start, length, where it is in the file).</summary>
        public static void Chunks(Stream s, Action<byte[], int, int, long> each, CancellationToken ct = default)
        {
            // A 2 MB window. It is refilled only when fewer than MaxChunk bytes are left in it, so every cut decision sees
            // the same bytes it would in a whole-file read: the chunks are the same however the stream hands data out.
            var buf = new byte[MaxChunk * 8];
            int have = 0, pos = 0;
            long at = 0;
            var eof = false;
            while (true)
            {
                if (!eof && have - pos < MaxChunk)
                {
                    ct.ThrowIfCancellationRequested();
                    Buffer.BlockCopy(buf, pos, buf, 0, have - pos);
                    have -= pos;
                    pos = 0;
                    int n;
                    while (have < buf.Length && (n = s.Read(buf, have, buf.Length - have)) > 0) have += n;
                    if (have < buf.Length) eof = true;
                }
                if (have == pos) break;
                var len = Cut(buf, pos, have - pos);
                each(buf, pos, len, at);
                pos += len;
                at += len;
            }
        }

        /// <summary>A chunk's name: the first 16 bytes of its SHA-256 as 32 hex digits (128 bits is plenty to tell chunks apart).</summary>
        public static string Hash(HashAlgorithm sha, byte[] b, int off, int len)
        {
            var h = sha.ComputeHash(b, off, len);
            var sb = new StringBuilder(32);
            for (var i = 0; i < 16; i++) sb.Append(h[i].ToString("x2"));
            return sb.ToString();
        }

        /// <summary>A hash as lower-case hex.</summary>
        static string Hex(byte[] h) => BitConverter.ToString(h).Replace("-", "").ToLowerInvariant();

        /// <summary>A file's path relative to the game folder, with "/" separators (the form file lists use).</summary>
        static string Rel(string dir, string path) => path.Substring(dir.TrimEnd('\\').Length + 1).Replace('\\', '/');

        /// <summary>Unity's "don't ship" folders and debug symbols: the installer leaves them out too.</summary>
        static bool NotShipped(string rel) =>
            rel.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase) ||
            rel.Split('/').Any(p => p.EndsWith("_ButDontShipItWithYourGame", StringComparison.OrdinalIgnoreCase) || p.EndsWith("_DoNotShip", StringComparison.OrdinalIgnoreCase));

        /// <summary>The installer's own files in the game folder: an update never touches them.</summary>
        static bool Installers(string rel) => !rel.Contains("/") && rel.StartsWith("unins", StringComparison.OrdinalIgnoreCase);

        /// <summary>Compresses a chunk (deflate) for the pack.</summary>
        static byte[] Deflate(byte[] b, int o, int n)
        {
            using (var ms = new MemoryStream(n))
            {
                using (var z = new DeflateStream(ms, CompressionLevel.Optimal, true)) z.Write(b, o, n);
                return ms.ToArray();
            }
        }

        /// <summary>Unpacks a deflated chunk; <paramref name="raw"/> is the length it must come out at.</summary>
        static byte[] Inflate(byte[] b, int raw)
        {
            using (var z = new DeflateStream(new MemoryStream(b), CompressionMode.Decompress))
            {
                var o = new byte[raw];
                int got = 0, n;
                while (got < raw && (n = z.Read(o, got, raw - got)) > 0) got += n;
                if (got != raw) throw new InvalidDataException("a chunk didn't unpack");
                return o;
            }
        }

        /// <summary>Reads exactly n bytes (Stream.Read may return fewer) or throws.</summary>
        static byte[] ReadExactly(Stream s, int n)
        {
            var b = new byte[n];
            int got = 0, r;
            while (got < n && (r = s.Read(b, got, n - got)) > 0) got += r;
            if (got != n) throw new EndOfStreamException();
            return b;
        }

        // ===================================================================================== making a file list and a pack (publishing)
        /// <summary>Cuts every file of a build folder into chunks and writes the release's file list and pack. A chunk that an
        /// earlier release's pack already holds is only referenced (pointing into that older pack); only new chunks go into this
        /// release's pack. That is why older releases must be kept: newer lists point into their packs.</summary>
        /// <param name="dir">The build folder.</param>
        /// <param name="outDir">Where GAME-VERSION.files.gz and .pack are written.</param>
        /// <param name="tag">This release's tag (names its own pack in the list).</param>
        /// <returns>A summary (counts and sizes) for the publish script.</returns>
        /// <param name="prev">the last released build's file list: chunks it already has stay in the older packs</param>
        /// <param name="extras">files the installer adds from elsewhere: (path in the game folder, file)</param>
        public static Dictionary<string, object> Make(string dir, string outDir, string game, string version, string tag, string prev,
                                                      IEnumerable<(string Name, string Path)> extras, string displayVersion, string displayName)
        {
            dir = Path.GetFullPath(dir).TrimEnd('\\');
            var old = prev != null ? DeltaManifest.Parse(File.ReadAllBytes(prev)) : null;
            var oldChunks = new Dictionary<string, DeltaChunk>();
            if (old != null) foreach (var c in old.Chunks) oldChunks[c.Hash] = c;
            var m = new DeltaManifest { Game = game, Version = version, Tag = tag, DisplayVersion = displayVersion, DisplayName = displayName };
            var known = new Dictionary<string, int>();
            var packIndex = new Dictionary<string, int>();
            // Packs are numbered in order of first use in this list.
            int PackOf(string t)
            {
                if (!packIndex.TryGetValue(t, out var i)) { i = m.Packs.Count; m.Packs.Add(t); packIndex[t] = i; }
                return i;
            }
            Directory.CreateDirectory(outDir);
            var name = $"{game}-{version}";
            var packPath = Path.Combine(outDir, name + ".pack");
            var listPath = Path.Combine(outDir, name + ".files.gz");
            int fresh = 0, reused = 0;
            long freshRaw = 0, packed;
            // Sorted by name (ordinal) so the same folder always gives the same list.
            var files = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Select(p => (Name: Rel(dir, p), Path: p))
                                 .Where(x => !NotShipped(x.Name)).Concat(extras ?? Enumerable.Empty<(string, string)>())
                                 .OrderBy(x => x.Name, StringComparer.Ordinal).ToList();
            if (files.Count == 0) throw new InvalidOperationException("no files in " + dir);
            var sw = Stopwatch.StartNew();
            using (var pack = new FileStream(packPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
            using (var sha = new SHA256Cng())
            {
                foreach (var (fname, path) in files)
                {
                    var f = new DeltaFile { Path = fname };
                    var list = new List<int>();
                    using (var fileSha = new SHA256Cng())
                    using (var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20))
                    {
                        Chunks(s, (b, o, n, at) =>
                        {
                            fileSha.TransformBlock(b, o, n, null, 0);
                            var h = Hash(sha, b, o, n);
                            if (!known.TryGetValue(h, out var idx))   // the same chunk twice in a build is stored once
                            {
                                DeltaChunk c;
                                if (oldChunks.TryGetValue(h, out var oc) && oc.Raw == n)
                                {   // an earlier release has it: point into its pack, store nothing
                                    c = new DeltaChunk { Hash = h, Pack = PackOf(old.Packs[oc.Pack]), Offset = oc.Offset, Stored = oc.Stored, Raw = n };
                                    reused++;
                                }
                                else
                                {
                                    c = new DeltaChunk { Hash = h, Pack = PackOf(tag), Offset = pack.Position, Raw = n };
                                    var z = Deflate(b, o, n);
                                    // Keep the compressed form only if it saves at least 3%: already-compressed data (textures, audio) doesn't.
                                    if (z.Length < n * 0.97) { pack.Write(z, 0, z.Length); c.Stored = z.Length; }
                                    else pack.Write(b, o, n);   // (doesn't shrink: kept as it is)
                                    fresh++;
                                    freshRaw += n;
                                }
                                idx = m.Chunks.Count;
                                m.Chunks.Add(c);
                                known[h] = idx;
                            }
                            list.Add(idx);
                            f.Size += n;
                        });
                        fileSha.TransformFinalBlock(new byte[0], 0, 0);
                        f.Sha = Hex(fileSha.Hash);
                    }
                    f.Chunks = list.ToArray();
                    m.Files.Add(f);
                }
                packed = pack.Length;
            }
            if (packed == 0) File.Delete(packPath);   // (nothing new: every chunk is in older packs)
            File.WriteAllBytes(listPath, m.Write());
            return new Dictionary<string, object>
            {
                ["ok"] = true, ["game"] = game, ["version"] = version, ["files"] = m.Files.Count, ["size"] = m.Files.Sum(f => f.Size),
                ["chunks"] = m.Chunks.Count, ["new_chunks"] = fresh, ["reused_chunks"] = reused, ["new_bytes"] = freshRaw,
                ["pack"] = packed > 0 ? packPath : null, ["pack_size"] = packed, ["list"] = listPath, ["list_size"] = new FileInfo(listPath).Length,
                ["packs"] = m.Packs, ["seconds"] = Math.Round(sw.Elapsed.TotalSeconds, 1),
            };
        }

        /// <summary>
        /// The command-line entry point for publishing (called from App.xaml.cs when the exe is started with --make-delta).
        /// ParasiteGamesLauncher.exe --make-delta --dir BUILD --out FOLDER --game blackthorn-pc --version 1.0.13.0
        ///     --tag blackthorn-pc-v1.0.13.0 [--prev LAST.files.gz] [--extra "NAME=FILE"]... [--display-version V] [--display-name N]
        /// Writes FOLDER\GAME-VERSION.files.gz, .pack and .result.json (what happened, or the error); exit code 0 or 1.
        /// </summary>
        /// <returns>The process exit code: 0 on success, 1 on failure.</returns>
        public static int Tool(string[] args)
        {
            // args[0] is "--make-delta"; the rest are "--name value" pairs ("--extra" can repeat).
            var a = new Dictionary<string, string>();
            var extras = new List<(string, string)>();
            for (var i = 1; i + 1 < args.Length; i += 2)
            {
                if (args[i] == "--extra")
                {
                    var eq = args[i + 1].IndexOf('=');
                    if (eq > 0) extras.Add((args[i + 1].Substring(0, eq).Replace('\\', '/'), args[i + 1].Substring(eq + 1)));
                }
                else a[args[i].TrimStart('-')] = args[i + 1];
            }
            string Arg(string k) => a.TryGetValue(k, out var v) && v.Length > 0 ? v : null;
            var outDir = Arg("out") ?? ".";
            // The publish script reads this file instead of parsing console output.
            var result = Path.Combine(outDir, $"{Arg("game")}-{Arg("version")}.result.json");
            try
            {
                foreach (var k in new[] { "dir", "out", "game", "version", "tag" })
                    if (Arg(k) == null) throw new ArgumentException("--" + k + " is missing");
                var r = Make(Arg("dir"), outDir, Arg("game"), Arg("version"), Arg("tag"), Arg("prev"), extras, Arg("display-version"), Arg("display-name"));
                Directory.CreateDirectory(outDir);
                File.WriteAllText(result, Json.Write(r));
                return 0;
            }
            catch (Exception e)
            {
                try { Directory.CreateDirectory(outDir); File.WriteAllText(result, Json.Write(new Dictionary<string, object> { ["ok"] = false, ["error"] = e.ToString() })); }
                catch (Exception) { }
                return 1;
            }
        }

        // ===================================================================================== updating
        /// <summary>Where chunks already fetched for a build are kept (got.bin = their bytes, got.idx = where each starts), so a
        /// stopped or background download isn't repeated. It is deleted after a successful update.</summary>
        static string Store(string game, string version) => Path.Combine(Paths.Downloads, "delta", $"{game}-{version}");

        /// <summary>Its chunks are already downloaded (in the background): the store, or null.</summary>
        public static string Prepared(string game, string version)
        {
            var d = Store(game, version);
            return File.Exists(Path.Combine(d, "ready")) ? d : null;
        }

        /// <summary>Reads the store's index: chunk hash to (offset, length) in got.bin. Entries that point past the end of got.bin
        /// (a write that was cut short) are ignored, so a crash can't poison the store.</summary>
        static Dictionary<string, (long Off, int Len)> ReadStore(string dir)
        {
            var got = new Dictionary<string, (long, int)>();
            var bin = Path.Combine(dir, "got.bin");
            var idx = Path.Combine(dir, "got.idx");
            if (!File.Exists(bin) || !File.Exists(idx)) return got;
            var size = new FileInfo(bin).Length;
            foreach (var line in File.ReadAllLines(idx))
            {
                var p = line.Split('\t');
                if (p.Length == 3 && long.TryParse(p[1], out var off) && int.TryParse(p[2], out var len) && off + len <= size) got[p[0]] = (off, len);
            }
            return got;
        }

        /// <summary>Updates (or repairs) an installed game to build b from its file list. Null when that isn't possible:
        /// the caller downloads the installer instead.</summary>
        /// <param name="s">The launcher state (used for the API and the access check).</param>
        /// <param name="inst">The installed game.</param>
        /// <param name="prepareOnly">True for a background download: fetch the chunks and mark the store ready, but touch nothing in the game folder.</param>
        /// <param name="beforeApply">checked once everything is downloaded, right before the files are swapped (access, the game closed)</param>
        public static async Task<DeltaResult> Update(LauncherState s, Game g, BuildInfo b, Installed inst, InstallSpec spec, IProgress<Progress> progress,
                                                     CancellationToken ct, bool prepareOnly = false, Func<Task> beforeApply = null)
        {
            // A Program Files install needs administrator rights to change; the installer asks for them, we can't, so leave it to the installer.
            if (inst.AllUsers) { Log.Write("smaller update: installed for all users (Program Files), so the installer does it"); return null; }
            var version = b.Version;
            var m = await FileList(s, g, version, ct);
            if (m == null) return null;
            var res = new DeltaResult { Total = m.Files.Sum(f => f.Size) };
            Log.Write($"smaller update: {g.Key} {inst.Version} -> {version}, {m.Files.Count} files, {m.Chunks.Count} chunks in {m.Packs.Count} packs");

            // what's downloaded already (an earlier try, or the background), and old stores go
            var store = Store(g.Key, version);
            Directory.CreateDirectory(store);
            foreach (var other in Directory.GetDirectories(Path.GetDirectoryName(store), g.Key + "-*"))
                if (!string.Equals(other, store, StringComparison.OrdinalIgnoreCase)) try { Directory.Delete(other, true); } catch (Exception) { }
            var got = ReadStore(store);

            // ---- what this PC has: the installed files, cut the same way ----
            var wanted = new HashSet<string>(m.Chunks.Select(c => c.Hash));
            // local: for each wanted chunk found in an installed file, where to read it from (so it need not be downloaded).
            // localLists: each installed file's chunk hashes in order, to compare with the new list.
            var local = new Dictionary<string, (string Path, long Off, int Len)>();
            var localLists = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            // Hashing a 1 GB game takes a few seconds of CPU: keep it off the UI thread.
            await Task.Run(() =>
            {
                var all = Directory.EnumerateFiles(inst.Dir, "*", SearchOption.AllDirectories).Where(p => !Installers(Rel(inst.Dir, p))).ToList();
                long total = all.Sum(p => { try { return new FileInfo(p).Length; } catch (Exception) { return 0; } }), done = 0;
                var tick = Stopwatch.StartNew();
                using (var sha = new SHA256Cng())
                    foreach (var p in all)
                    {
                        var list = new List<string>();
                        try
                        {
                            // ReadWrite|Delete sharing so a file another program has open can still be read.
                            using (var fs = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20))
                                Chunks(fs, (buf, o, n, at) =>
                                {
                                    var h = Hash(sha, buf, o, n);
                                    list.Add(h);
                                    if (wanted.Contains(h) && !local.ContainsKey(h)) local[h] = (p, at, n);
                                    done += n;
                                    if (tick.ElapsedMilliseconds > 150) { tick.Restart(); progress?.Report(new Progress { Stage = "verify", Done = done, Total = total }); }
                                }, ct);
                        }
                        catch (IOException e) { Log.Write($"smaller update: couldn't read {p} ({e.Message})"); continue; }   // unreadable: treated as missing, so it is rebuilt
                        localLists[Rel(inst.Dir, p)] = list;
                    }
            }, ct);

            // ---- what changes ----
            // A file stays if it has the same chunk hashes in the same order; anything else (changed, damaged, missing) is rebuilt.
            // Files on disk that the new build doesn't list are "stale" and get removed, but only files a previous build put
            // there (see PreviousFiles): logs, screenshots or anything else a player keeps in the game's folder stay.
            var rebuild = new List<DeltaFile>();
            foreach (var f in m.Files)
            {
                if (localLists.TryGetValue(f.Path, out var l) && l.Count == f.Chunks.Length && !f.Chunks.Where((ci, i) => m.Chunks[ci].Hash != l[i]).Any()) res.Unchanged++;
                else rebuild.Add(f);
            }
            var inBuild = new HashSet<string>(m.Files.Select(f => f.Path), StringComparer.OrdinalIgnoreCase);
            var previous = await PreviousFiles(s, g, inst, m, ct);
            var stale = localLists.Keys.Where(k => !inBuild.Contains(k) && previous.Contains(k)).ToList();
            var need = rebuild.SelectMany(f => f.Chunks).Distinct().Select(i => m.Chunks[i]).Where(c => !local.ContainsKey(c.Hash) && !got.ContainsKey(c.Hash)).ToList();
            var needBytes = need.Sum(c => (long)c.InPack);
            Log.Write($"smaller update: {rebuild.Count} files change, {stale.Count} go, {res.Unchanged} stay; {need.Count} chunks to download ({needBytes:N0} bytes)");
            // When nearly everything changed, a smaller update saves little and costs a lot of disk work: use the installer.
            if (b.Size > 0 && needBytes > b.Size * 0.85) { Log.Write("smaller update: most of the build changed, so the installer it is"); return null; }

            // ---- download the missing chunks: range requests into each pack ----
            res.Downloaded = got.Values.Sum(v => (long)v.Len);   // (fetched earlier: the background, or a try that stopped)
            if (need.Count > 0) res.Downloaded += await DownloadChunks(s, g, m, need, store, progress, ct);
            if (prepareOnly)
            {
                File.WriteAllText(Path.Combine(store, "ready"), version);
                res.Prepared = true;
                return res;
            }
            if (beforeApply != null) await beforeApply();   // last chance to stop: still a tester? game closed?
            got = ReadStore(store);

            // ---- put the changed files together next to the game, each one checked ----
            // Staging and backup sit beside the game folder (same drive), so moving files between them is a rename, not a copy.
            var root = inst.Dir.TrimEnd('\\');
            var staging = root + ".pg-update";
            var backup = root + ".pg-old";
            await Task.Run(() =>
            {
                if (Directory.Exists(staging)) Directory.Delete(staging, true);
                Directory.CreateDirectory(staging);
                long total = rebuild.Sum(f => f.Size), done = 0;
                var tick = Stopwatch.StartNew();
                var handles = new Dictionary<string, FileStream>(StringComparer.OrdinalIgnoreCase);
                FileStream gotFile = null;
                try
                {
                    foreach (var f in rebuild)
                    {
                        ct.ThrowIfCancellationRequested();
                        var dest = Path.Combine(staging, f.Path.Replace('/', '\\'));
                        Directory.CreateDirectory(Path.GetDirectoryName(dest));
                        using (var fileSha = new SHA256Cng())
                        using (var o = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
                        {
                            foreach (var ci in f.Chunks)
                            {
                                var c = m.Chunks[ci];
                                byte[] data;
                                // Take each chunk from an installed file if it has it, else from the downloaded store.
                                if (local.TryGetValue(c.Hash, out var at))
                                {
                                    if (!handles.TryGetValue(at.Path, out var h))
                                        handles[at.Path] = h = new FileStream(at.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
                                    h.Position = at.Off;
                                    data = ReadExactly(h, at.Len);
                                }
                                else if (got.TryGetValue(c.Hash, out var gl))
                                {
                                    if (gotFile == null) gotFile = new FileStream(Path.Combine(store, "got.bin"), FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
                                    gotFile.Position = gl.Off;
                                    var raw = ReadExactly(gotFile, gl.Len);
                                    data = c.Stored > 0 ? Inflate(raw, c.Raw) : raw;
                                }
                                else throw new InvalidDataException($"a piece of {f.Path} is missing");
                                // Never write unchecked data: the chunk length, then the whole file's SHA-256 below.
                                if (data.Length != c.Raw) throw new InvalidDataException($"a piece of {f.Path} is the wrong size");
                                o.Write(data, 0, data.Length);
                                fileSha.TransformBlock(data, 0, data.Length, null, 0);
                                done += data.Length;
                                if (tick.ElapsedMilliseconds > 150) { tick.Restart(); progress?.Report(new Progress { Stage = "install", Done = done, Total = total }); }
                            }
                            fileSha.TransformFinalBlock(new byte[0], 0, 0);
                            if (!string.Equals(Hex(fileSha.Hash), f.Sha, StringComparison.OrdinalIgnoreCase))
                                throw new InvalidDataException($"{f.Path} didn't come out right (its checksum doesn't match)");
                        }
                    }
                }
                finally
                {
                    foreach (var h in handles.Values) h.Dispose();
                    gotFile?.Dispose();
                }
            }, ct).ContinueWith(t =>
            {   // a bad chunk in the store would fail every time: start the store again
                if (t.IsFaulted && t.Exception.InnerException is InvalidDataException) try { Directory.Delete(store, true); } catch (Exception) { }
                t.GetAwaiter().GetResult();
            });

            // ---- swap them in: the old files aside first, put back if anything fails ----
            // Everything was built and verified in staging, so this step is only renames. If one fails (a file locked by
            // an antivirus scan, say) the finished moves are undone, so the game is never left half-updated.
            progress?.Report(new Progress { Stage = "install" });
            await Task.Run(() =>
            {
                if (Directory.Exists(backup)) Directory.Delete(backup, true);
                var moved = new List<(string Dest, string Bak)>();
                var placed = new List<string>();
                try
                {
                    foreach (var f in rebuild)
                    {
                        var dest = Path.Combine(root, f.Path.Replace('/', '\\'));
                        if (File.Exists(dest))
                        {
                            var bak = Path.Combine(backup, f.Path.Replace('/', '\\'));
                            Directory.CreateDirectory(Path.GetDirectoryName(bak));
                            File.Move(dest, bak);
                            moved.Add((dest, bak));
                        }
                        Directory.CreateDirectory(Path.GetDirectoryName(dest));
                        File.Move(Path.Combine(staging, f.Path.Replace('/', '\\')), dest);
                        placed.Add(dest);
                    }
                    foreach (var k in stale)
                    {
                        var dest = Path.Combine(root, k.Replace('/', '\\'));
                        var bak = Path.Combine(backup, k.Replace('/', '\\'));
                        Directory.CreateDirectory(Path.GetDirectoryName(bak));
                        File.Move(dest, bak);
                        moved.Add((dest, bak));
                    }
                }
                catch (Exception)
                {   // roll back: remove what was placed, then put every moved original back, newest first
                    foreach (var p in placed) try { File.Delete(p); } catch (Exception) { }
                    for (var i = moved.Count - 1; i >= 0; i--) try { File.Move(moved[i].Bak, moved[i].Dest); } catch (Exception e2) { Log.Error("putting a file back", e2); }
                    throw;
                }
                foreach (var d in Directory.GetDirectories(root, "*", SearchOption.AllDirectories).OrderByDescending(x => x.Length))
                    try { if (!Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d); } catch (Exception) { }
                try { Directory.Delete(backup, true); } catch (Exception) { }
                try { Directory.Delete(staging, true); } catch (Exception) { }
            });
            res.Rebuilt = rebuild.Count;
            res.Removed = stale.Count;

            // ---- Windows' "Installed apps" shows the new build (where Inno Setup keeps it) ----
            // Also what PcGames.Detect reads as the installed version, so the launcher stops offering this update.
            try
            {
                using (var hive = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64))
                using (var k = hive.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\Uninstall\{spec.AppId}_is1", true))
                {
                    k?.SetValue("DisplayVersion", m.DisplayVersion ?? version);
                    if (!string.IsNullOrEmpty(m.DisplayName)) k?.SetValue("DisplayName", m.DisplayName);
                }
            }
            catch (Exception e) { Log.Error("smaller update: the installed version", e); }
            Remember(g.Key, root, m);
            try { Directory.Delete(store, true); } catch (Exception) { }
            Log.Write($"smaller update done: {g.Key} {version}, {res.Rebuilt} files rebuilt, {res.Removed} removed, {res.Downloaded:N0} bytes downloaded");
            return res;
        }

        /// <summary>One build's file list, through the bot. Null when that build has none (or it can't be fetched): the caller
        /// uses the installer instead.</summary>
        static async Task<DeltaManifest> FileList(LauncherState s, Game g, string version, CancellationToken ct)
        {
            var r = await s.Api.Get($"/launcher/files?game={Uri.EscapeDataString(g.Key)}&version={Uri.EscapeDataString(version)}");
            if (r.Error == "not_tester" || r.Error == "not_member") throw new LauncherException("Your tester access has ended, so the download stopped.");
            if (!r.Ok) { Log.Write($"smaller update: no file list for {g.Key} {version} ({r.Status} {r.Error})"); return null; }
            // The bot (testers only) hands out a short-lived signed link to the file list, which sits in the private repo.
            DeltaManifest m;
            using (var resp = await Api.Http.GetAsync(r.Data.Obj("manifest").Str("url"), ct))
            {
                if (!resp.IsSuccessStatusCode) { Log.Write($"smaller update: the file list answered {(int)resp.StatusCode}"); return null; }
                m = DeltaManifest.Parse(await resp.Content.ReadAsByteArrayAsync());
            }
            // The list must be for exactly this game and version, or we would build the wrong files.
            if (m.Game != g.Key || m.Version != version) { Log.Write("smaller update: the file list is for another build"); return null; }
            return m;
        }

        /// <summary>The files a previous build put in the game's folder: the installed build's own file list (for a repair, that
        /// is the new list itself) and the files the last smaller update recorded (<see cref="Remember"/>). Only these can be
        /// "stale"; anything else in the folder belongs to the player. Empty when neither is known (a build from before file
        /// lists, put there by its installer): then an update removes nothing.</summary>
        static async Task<HashSet<string>> PreviousFiles(LauncherState s, Game g, Installed inst, DeltaManifest m, CancellationToken ct)
        {
            var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var old = inst.Version == m.Version ? m : string.IsNullOrEmpty(inst.Version) ? null : await FileList(s, g, inst.Version, ct);
                if (old != null) known.UnionWith(old.Files.Select(f => f.Path));
            }
            catch (Exception e) when (!(e is OperationCanceledException)) { Log.Error("smaller update: the installed build's file list", e); }
            try
            {
                var d = File.Exists(Record(g.Key)) ? Json.Parse(File.ReadAllText(Record(g.Key))) : null;
                if (d != null && string.Equals(d.Str("dir")?.TrimEnd('\\'), inst.Dir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) && d.Get("files") is IEnumerable files)
                    known.UnionWith(files.OfType<string>());
            }
            catch (Exception e) { Log.Error("smaller update: reading the recorded files", e); }
            return known;
        }

        /// <summary>Fetches the missing chunks. Chunks of one pack that sit close together are requested in one HTTP range request
        /// ("Range: bytes=start-end", answered with 206 Partial Content), otherwise a request per chunk would be slow. Each
        /// chunk is appended to got.bin and its position to got.idx straight away, so a stopped download keeps what it has.</summary>
        /// <returns>The number of bytes fetched this time.</returns>
        static async Task<long> DownloadChunks(LauncherState s, Game g, DeltaManifest m, List<DeltaChunk> need, string store, IProgress<Progress> progress, CancellationToken ct)
        {
            long total = need.Sum(c => (long)c.InPack), done = 0, fetched = 0;
            var sw = Stopwatch.StartNew();
            double speed = 0;
            long speedMark = 0;
            var speedAt = TimeSpan.Zero;
            var lastReport = TimeSpan.Zero;
            using (var bin = new FileStream(Path.Combine(store, "got.bin"), FileMode.Append, FileAccess.Write, FileShare.Read))
            using (var idx = new StreamWriter(Path.Combine(store, "got.idx"), true))
                foreach (var byPack in need.GroupBy(c => c.Pack))
                {
                    var tag = m.Packs[byPack.Key];
                    string url = null;   // a signed link for this pack, fetched on first use and again if it expires
                    var chunks = byPack.OrderBy(c => c.Offset).ToList();
                    // neighbouring chunks share a request (a small gap is cheaper than another request)
                    var ranges = new List<List<DeltaChunk>>();
                    foreach (var c in chunks)
                    {
                        var last = ranges.LastOrDefault();
                        if (last != null && c.Offset - (last[last.Count - 1].Offset + last[last.Count - 1].InPack) <= 64 << 10
                            && c.Offset + c.InPack - last[0].Offset <= 32 << 20) last.Add(c);
                        else ranges.Add(new List<DeltaChunk> { c });
                    }
                    foreach (var range in ranges)
                    {
                        long start = range[0].Offset, end = range[range.Count - 1].Offset + range[range.Count - 1].InPack;
                        var tries = 0;
                        while (true)
                        {
                            ct.ThrowIfCancellationRequested();
                            if (url == null)
                            {
                                var pr = await s.Api.Get($"/launcher/files/pack?game={Uri.EscapeDataString(g.Key)}&tag={Uri.EscapeDataString(tag)}");
                                if (pr.Error == "not_tester" || pr.Error == "not_member") throw new LauncherException("Your tester access has ended, so the download stopped.");
                                url = pr.Ok ? pr.Data.Str("url") : throw new IOException($"no link to {tag}'s pack ({pr.Status} {pr.Error})");
                            }
                            try
                            {
                                var req = new HttpRequestMessage(HttpMethod.Get, url);
                                req.Headers.Range = new RangeHeaderValue(start, end - 1);
                                using (var resp = await Api.Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct))
                                {
                                    var code = (int)resp.StatusCode;
                                    if (code == 401 || code == 403 || code == 404 || code == 410)
                                    {   // (same handling as PcGames.Download)
                                        url = null;   // the signed link ran out: a fresh one
                                        if (++tries > 4) throw new LauncherException("The download link kept failing. Try again later.");
                                        continue;
                                    }
                                    resp.EnsureSuccessStatusCode();
                                    // A server that ignores Range sends 200 and the whole pack: refuse rather than read gigabytes.
                                    if (code != 206) throw new IOException("the server sent the whole pack instead of the parts asked for");
                                    var buf = new byte[end - start];
                                    using (var src = await resp.Content.ReadAsStreamAsync())
                                    {
                                        int got = 0, n;
                                        var windowStart = sw.Elapsed;
                                        long windowBytes = 0;
                                        while (got < buf.Length && (n = await src.ReadAsync(buf, got, Math.Min(1 << 16, buf.Length - got), ct)) > 0)
                                        {
                                            got += n;
                                            fetched += n;
                                            if (PcGames.SpeedLimitBytes > 0)
                                            {
                                                windowBytes += n;
                                                var ahead = windowBytes / (double)PcGames.SpeedLimitBytes - (sw.Elapsed - windowStart).TotalSeconds;
                                                if (ahead > 0.02) await Task.Delay(TimeSpan.FromSeconds(ahead), ct);
                                                if ((sw.Elapsed - windowStart).TotalSeconds > 4) { windowStart = sw.Elapsed; windowBytes = 0; }
                                            }
                                            if (sw.Elapsed - lastReport > TimeSpan.FromMilliseconds(150))
                                            {
                                                lastReport = sw.Elapsed;
                                                var dt = (sw.Elapsed - speedAt).TotalSeconds;
                                                if (dt > 1) { speed = speed == 0 ? (fetched - speedMark) / dt : speed * 0.6 + 0.4 * (fetched - speedMark) / dt; speedMark = fetched; speedAt = sw.Elapsed; }
                                                progress?.Report(new Progress { Stage = "download", Done = Math.Min(total, done + got), Total = total, BytesPerSecond = speed });
                                            }
                                        }
                                        if (got != buf.Length) throw new IOException("the download stopped early");
                                    }
                                    // Slice the received block into chunks. Flush after each, so the index never names bytes that aren't on disk.
                                    foreach (var c in range)
                                    {
                                        var at = bin.Position;
                                        bin.Write(buf, (int)(c.Offset - start), c.InPack);
                                        bin.Flush();
                                        idx.WriteLine($"{c.Hash}\t{at}\t{c.InPack}");
                                        idx.Flush();
                                        done += c.InPack;
                                    }
                                    progress?.Report(new Progress { Stage = "download", Done = done, Total = total, BytesPerSecond = speed });
                                    break;
                                }
                            }
                            catch (Exception e) when (!(e is OperationCanceledException) && !(e is LauncherException))
                            {
                                Log.Error("smaller update: download", e);
                                if (++tries > 6) throw new LauncherException("The download keeps stopping. Check your connection and try again: it carries on where it stopped.");
                                await Task.Delay(TimeSpan.FromSeconds(Math.Min(30, 2 * tries)), ct);
                            }
                        }
                    }
                }
            return fetched;
        }

        // ===================================================================================== uninstalling
        /// <summary>The file that records which files a smaller update put into the game's folder.</summary>
        static string Record(string game) => Path.Combine(Paths.Data, "delta", game + ".installed.json");

        /// <summary>The files a smaller update put in the game's folder (the uninstaller only knows the installer's).</summary>
        static void Remember(string game, string dir, DeltaManifest m)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Record(game)));
                File.WriteAllText(Record(game), Json.Write(new Dictionary<string, object> { ["dir"] = dir, ["version"] = m.Version, ["files"] = m.Files.Select(f => f.Path).ToList() }));
            }
            catch (Exception e) { Log.Error("smaller update: remembering the files", e); }
        }

        /// <summary>A full install happened: the uninstaller knows every file again.</summary>
        public static void Forget(string game) { try { File.Delete(Record(game)); } catch (Exception) { } }

        /// <summary>After the uninstaller: deletes what's left of the files a smaller update put there, and empty folders.</summary>
        public static int CleanUp(string game, string dir)
        {
            var n = 0;
            try
            {
                if (!File.Exists(Record(game))) return 0;
                var d = Json.Parse(File.ReadAllText(Record(game)));
                File.Delete(Record(game));
                if (d == null || !string.Equals(d.Str("dir")?.TrimEnd('\\'), dir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) || !Directory.Exists(dir)) return 0;
                if (d.Get("files") is IEnumerable files)
                    foreach (var f in files.OfType<string>())
                    {
                        if (f.Contains("..")) continue;
                        var p = Path.Combine(dir, f.Replace('/', '\\'));
                        if (File.Exists(p)) { File.Delete(p); n++; }
                    }
                foreach (var sub in Directory.GetDirectories(dir, "*", SearchOption.AllDirectories).OrderByDescending(x => x.Length).Append(dir))
                    try { if (!Directory.EnumerateFileSystemEntries(sub).Any()) Directory.Delete(sub); } catch (Exception) { }
                if (n > 0) Log.Write($"after uninstalling: {n} files from smaller updates deleted");
            }
            catch (Exception e) { Log.Error("cleaning up after the uninstaller", e); }
            return n;
        }
    }
}
