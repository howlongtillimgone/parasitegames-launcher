using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

// Xbox.cs: installing the Blackthorn test build on a Dev Mode Xbox from the PC (1.5). XboxPortal speaks to the console's
// Device Portal (a small web API on the home network); the LauncherState half at the bottom is what the pages call:
// set up the console once, then install/update and start the game. The packages themselves come from the bot like any
// other build (downloaded with PcGames.Download), then are pushed to the console in one upload.

namespace ParasiteGames.Launcher.Core
{
    /// <summary>One package file of an Xbox build (the .msix, or an .appx it depends on).</summary>
    public class XboxFile
    {
        /// <summary>File name, signed download link (short-lived), and SHA-256.</summary>
        public string Name, Url, Sha256;
        /// <summary>Size in bytes.</summary>
        public long Size;
        /// <summary>True for the main game package (the others are dependencies).</summary>
        public bool Main;
    }

    /// <summary>An Xbox release: version, notes, and its package files.</summary>
    public class XboxBuild
    {
        /// <summary>Version, title, release notes and publish date.</summary>
        public string Version, Title, Notes, Published;
        /// <summary>The package files, main package first.</summary>
        public List<XboxFile> Files = new List<XboxFile>();
        /// <summary>Total download size of all the files.</summary>
        public long Size => Files.Sum(f => f.Size);

        /// <summary>Reads the bot's JSON for an Xbox release.</summary>
        public static XboxBuild From(Dictionary<string, object> d)
        {
            var b = new XboxBuild { Version = d.Str("version"), Title = d.Str("title"), Notes = d.Str("notes"), Published = d.Str("published") };
            foreach (var f in d.Arr("files"))
                b.Files.Add(new XboxFile { Name = f.Str("name"), Url = f.Str("url"), Sha256 = f.Str("sha256"), Size = f.Long("size"), Main = f.Bool("main") });
            b.Files = b.Files.OrderByDescending(f => f.Main).ToList();   // (the main package goes first in the upload)
            return b;
        }
    }

    /// <summary>A package installed on the Xbox.</summary>
    public class XboxApp
    {
        /// <summary>The package's full name, its relative app id (both needed to start it), and its version (e.g. "1.0.11.0").</summary>
        public string FullName, RelativeId, Version;
        /// <summary>The package family (name and publisher), for an app id the console didn't give ("FAMILY!App").</summary>
        public string FamilyName;
    }

    /// <summary>
    /// The Xbox's Device Portal, in Developer Mode (Dev Home > Remote Access Settings turns it on, with a user name and
    /// password). It's on the home network at https://ADDRESS:11443 with the console's own certificate: the first one
    /// seen is remembered, and a different one later is refused (someone else answering at that address).
    /// Calls that change something carry the CSRF token the console hands out as a cookie (1.7.1: kept by hand, as tools
    /// that drive retail Dev Mode consoles do, and sent back URL-decoded; see <see cref="Act"/> for the retries).
    /// </summary>
    public class XboxPortal : IDisposable
    {
        /// <summary>The portal's base address, e.g. https://192.168.1.20:11443.</summary>
        public readonly string Base;
        /// <summary>The certificate thumbprint the console showed on the last connection (saved to Settings by ConnectXbox).</summary>
        public string Thumbprint;   // the certificate the console showed (pinned in Settings after the first connect)
        /// <summary>The certificate thumbprint saved from the first connect, or null when this is the first time.</summary>
        readonly string pinned;
        readonly HttpClient http;
        /// <summary>The cookies the console set (name -> value exactly as sent), all sent back on every call. Kept by hand
        /// rather than in a CookieContainer, so path and domain rules for an IP-address host can't drop the CSRF cookie.</summary>
        readonly Dictionary<string, string> jar = new Dictionary<string, string>();
        /// <summary>The CSRF token, URL-decoded (csrf) and exactly as the cookie carries it (csrfRaw). The console URL-encodes it
        /// in the cookie and wants it decoded in the X-CSRF-Token header; a console that wants it as-is is remembered.</summary>
        string csrf, csrfRaw;
        /// <summary>Consoles (by address) that took the token as the cookie carries it rather than decoded (this run only).</summary>
        static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> RawToken = new System.Collections.Concurrent.ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        bool UseRaw => RawToken.TryGetValue(Base, out var raw) && raw;

        /// <param name="address">The console's address (see <see cref="Address"/>).</param>
        /// <param name="user">Device Portal user name and password: HTTP Basic, set in Dev Home on the console.</param>
        /// <param name="pinnedThumbprint">The saved certificate to require, or null to accept (and report) the first one seen.</param>
        public XboxPortal(string address, string user, string password, string pinnedThumbprint)
        {
            Base = Address(address);
            pinned = pinnedThumbprint;
            var h = new HttpClientHandler { UseCookies = false };
            // The console's certificate is self-signed, so normal validation can't work. Instead use trust-on-first-use:
            // accept whatever it shows the first time (the caller saves the thumbprint), then only that same certificate
            // later, so a different device answering at that address is refused.
            h.ServerCertificateCustomValidationCallback = (req, cert, chain, errors) =>
            {
                Thumbprint = cert?.GetCertHashString();
                return Thumbprint != null && (pinned == null || string.Equals(pinned, Thumbprint, StringComparison.OrdinalIgnoreCase));
            };
            // No overall timeout: uploads of 100+ MB take a while. Calls that should be quick pass their own timeout to Send.
            http = new HttpClient(h) { Timeout = Timeout.InfiniteTimeSpan };
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{password}")));
            http.DefaultRequestHeaders.UserAgent.ParseAdd("ParasiteGamesLauncher");
        }

        /// <summary>"192.168.1.20" -> https://192.168.1.20:11443 (an address with http:// is kept: the self-test's pretend Xbox).</summary>
        public static string Address(string a)
        {
            a = (a ?? "").Trim().TrimEnd('/');
            if (a.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || a.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return a;
            return "https://" + (a.Contains(":") ? a : a + ":11443");
        }

        /// <summary>Releases the HTTP client.</summary>
        public void Dispose() => http.Dispose();

        /// <summary>Sends a request to the portal. Anything but GET needs the CSRF token first, so it signs in (Hello) if
        /// there is none yet. Turns timeouts and connection failures into friendly <see cref="LauncherException"/>s.</summary>
        /// <param name="timeout">Optional limit for this call only (the caller's own cancel still works).</param>
        async Task<HttpResponseMessage> Send(HttpMethod method, string path, HttpContent body, CancellationToken ct, TimeSpan? timeout = null)
        {
            if (method != HttpMethod.Get && csrf == null) await Hello(ct);
            var req = new HttpRequestMessage(method, Base + path) { Content = body };
            if (jar.Count > 0) req.Headers.TryAddWithoutValidation("Cookie", string.Join("; ", jar.Select(c => c.Key + "=" + c.Value)));
            var token = UseRaw ? csrfRaw : csrf;
            if (token != null) req.Headers.TryAddWithoutValidation("X-CSRF-Token", token);
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                if (timeout != null) cts.CancelAfter(timeout.Value);
                try
                {
                    var r = await http.SendAsync(req, cts.Token);
                    // The portal sets the token in a cookie named CSRF-Token (any response may renew it); it goes back
                    // in the X-CSRF-Token header next time.
                    if (r.Headers.TryGetValues("Set-Cookie", out var set))
                        foreach (var c in set)
                        {
                            var nv = c.Split(';')[0];
                            var eq = nv.IndexOf('=');
                            if (eq <= 0) continue;
                            var name = nv.Substring(0, eq).Trim();
                            jar[name] = nv.Substring(eq + 1).Trim();
                            if (name == "CSRF-Token") { csrfRaw = jar[name].Trim('"'); csrf = Decode(csrfRaw); }
                        }
                    return r;
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {   // our own timeout fired, not the player's cancel
                    throw new LauncherException("The Xbox didn't answer in time. Is it on, with Dev Home open?");
                }
                catch (HttpRequestException e)
                {   // a refused certificate also surfaces as HttpRequestException: tell that case apart from "can't connect"
                    if (pinned != null && Thumbprint != null && !string.Equals(pinned, Thumbprint, StringComparison.OrdinalIgnoreCase))
                        throw new LauncherException("The Xbox at that address shows a different security certificate than before. If you reset the console, set it up again here (Xbox settings > Forget).");
                    Log.Error("xbox", e);
                    throw new LauncherException($"Can't reach the Xbox at {Base.Replace("https://", "")}. Is it on and in Developer Mode, on the same network as this PC, with Device Portal turned on (Dev Home > Remote Access Settings)?");
                }
            }
        }

        /// <summary>"abc%2Bd%3D" -> "abc+d=" (the cookie's URL-encoding taken off; a plus stays a plus).</summary>
        static string Decode(string v)
        {
            try { return Uri.UnescapeDataString(v); } catch (Exception) { return v; }
        }

        /// <summary>A call with no body that changes something (start, stop, remove). The console refuses one with 403 when the
        /// CSRF token doesn't match, before anything happens, so trying again is safe. Consoles differ in how they want the token
        /// back, so after a 403 it tries the other way (as the cookie carries it, or decoded), then a fresh token both ways.
        /// The way that works is remembered for this console. Every 403 is logged (never the token).</summary>
        /// <param name="what">For the log ("start").</param>
        async Task<HttpResponseMessage> Act(HttpMethod method, string path, string what, CancellationToken ct, TimeSpan timeout)
        {
            HttpContent Body() => method == HttpMethod.Post ? new StringContent("") : null;
            var r = await Send(method, path, Body(), ct, timeout);
            for (var fresh = 0; fresh < 2 && (int)r.StatusCode == 403; fresh++)
            {
                if (fresh == 1)
                {   // a new token from the console
                    Log.Write($"xbox {what}: 403, trying a fresh token");
                    csrf = csrfRaw = null;
                    jar.Remove("CSRF-Token");
                    await Hello(ct);
                    r = await Send(method, path, Body(), ct, timeout);
                    if ((int)r.StatusCode != 403) break;
                }
                if (csrfRaw == null || csrfRaw == csrf) continue;   // (nothing URL-encoded in it: both ways are the same)
                var was = UseRaw;
                RawToken[Base] = !was;
                Log.Write($"xbox {what}: 403, trying the token {(was ? "URL-decoded" : "as the cookie has it")}");
                r = await Send(method, path, Body(), ct, timeout);
                if ((int)r.StatusCode != 403) { Log.Write($"xbox {what}: that worked ({(int)r.StatusCode})"); break; }
                RawToken[Base] = was;
            }
            if ((int)r.StatusCode == 403) Log.Write($"xbox {what}: still 403 (the token has URL-encoded parts: {(csrfRaw != null && csrfRaw != csrf ? "yes" : "no")})");
            return r;
        }

        /// <summary>Before a big upload: asks for fresh tokens until one has nothing URL-encoded in it (up to 6 tries), so the
        /// token is the same sent as-is or decoded and the console can't turn the upload down over it after it's all sent.
        /// Keeps the last one if none comes (the upload then has its one retry).</summary>
        async Task PlainToken(CancellationToken ct)
        {
            for (var i = 0; i < 6; i++)
            {
                if (i > 0 || csrf == null) { csrf = csrfRaw = null; jar.Remove("CSRF-Token"); await Hello(ct); }
                if (csrfRaw == null || csrfRaw == csrf) return;
            }
            Log.Write("xbox install: no token without URL-encoded parts came, sending it " + (UseRaw ? "as the cookie has it" : "decoded"));
        }

        /// <summary>The console's reason for a failure, from its JSON (Reason, ErrorMessage or CodeText) or the start of its
        /// text. (A real console answers {"ErrorMessage": "...", "ErrorCode": -2147219190}.)</summary>
        static async Task<string> Why(HttpResponseMessage r)
        {
            var body = "";
            try { body = await r.Content.ReadAsStringAsync(); } catch (Exception) { }
            var d = Json.Parse(body);
            var why = d?.Str("Reason") ?? d?.Str("ErrorMessage") ?? d?.Str("CodeText") ?? (body.Length > 160 ? body.Substring(0, 160) : body);
            return string.IsNullOrWhiteSpace(why) ? null : why.Trim();
        }

        /// <summary>The console's error code (an HRESULT) from its JSON, or null.</summary>
        static async Task<long?> ErrorCode(HttpResponseMessage r)
        {
            try
            {
                var d = Json.Parse(await r.Content.ReadAsStringAsync());
                return d == null ? null : d.ContainsKey("ErrorCode") ? d.Long("ErrorCode") : d.ContainsKey("Code") ? d.Long("Code") : (long?)null;
            }
            catch (Exception) { return null; }
        }

        /// <summary>0x8004090A: the console won't start a game with no profile signed in (it shows a sign-in prompt on the TV).</summary>
        const long NoProfileSignedIn = -2147219190;

        /// <summary>Throws a <see cref="LauncherException"/> with the portal's own reason if the response isn't a success.</summary>
        /// <param name="doing">What was being attempted, for the message ("take the package").</param>
        /// <param name="tip">What to do instead, added to the message.</param>
        static async Task Check(HttpResponseMessage r, string doing, string tip = null)
        {
            if (r.IsSuccessStatusCode) return;
            var code = (int)r.StatusCode;
            if (code == 401) throw new LauncherException("The Xbox turned down the user name or password. They're the ones you set in Dev Home > Remote Access Settings.");
            var why = await Why(r);
            throw new LauncherException($"The Xbox couldn't {doing} ({code}{(why == null ? "" : ": " + why)})." + (tip == null ? "" : " " + tip));
        }

        /// <summary>Signs in and gets the CSRF token: the console's name and system, or an exception that says what's wrong.</summary>
        public async Task<Dictionary<string, object>> Hello(CancellationToken ct = default)
        {
            var r = await Send(HttpMethod.Get, "/api/os/info", null, ct, TimeSpan.FromSeconds(10));
            await Check(r, "sign in");
            return Json.Parse(await r.Content.ReadAsStringAsync()) ?? new Dictionary<string, object>();
        }

        /// <summary>The installed package whose name is identity, or null. The console can list more than one: after an
        /// install the build it replaced stays listed for a while (and builds signed differently sit side by side). So it's
        /// the one with the version wanted (the build just put on, or the one known to be there) if listed, else the newest.</summary>
        /// <param name="prefer">The version to pick when several are listed (null: the newest).</param>
        public async Task<XboxApp> Find(string identity, CancellationToken ct = default, string prefer = null)
        {
            var r = await Send(HttpMethod.Get, "/api/app/packagemanager/packages", null, ct, TimeSpan.FromSeconds(30));
            await Check(r, "list its apps");
            var d = Json.Parse(await r.Content.ReadAsStringAsync());
            var found = new List<XboxApp>();
            foreach (var p in d?.Arr("InstalledPackages") ?? new List<Dictionary<string, object>>())
            {
                var full = p.Str("PackageFullName") ?? "";
                if (!full.StartsWith(identity + "_", StringComparison.OrdinalIgnoreCase)) continue;
                var v = p.Obj("Version");
                found.Add(new XboxApp
                {
                    FullName = full, RelativeId = p.Str("PackageRelativeId"), FamilyName = p.Str("PackageFamilyName"),
                    Version = v != null ? $"{v.Long("Major")}.{v.Long("Minor")}.{v.Long("Build")}.{v.Long("Revision")}" : full.Split('_').ElementAtOrDefault(1),
                });
            }
            if (found.Count > 1) Log.Write($"xbox: {found.Count} {identity} packages listed ({string.Join(", ", found.Select(a => a.Version))})");
            return found.FirstOrDefault(a => prefer != null && a.Version == prefer)
                   ?? found.OrderByDescending(a => a.Version, Comparer<string>.Create(PcGames.CompareVersions)).FirstOrDefault();
        }

        /// <summary>Uploads the packages (the main one first, then what it needs) and waits until the Xbox has installed them.</summary>
        /// <param name="files">Local package files, main package first (the first file's name names the upload).</param>
        public async Task Install(IList<string> files, IProgress<Progress> progress, CancellationToken ct)
        {
            await PlainToken(ct);   // a CSRF token that reads the same however the console compares it
            var total = files.Sum(f => new FileInfo(f).Length);
            HttpResponseMessage r = null;
            var flipped = false;
            // A 403 means the console turned the token down (nothing was installed): once more, the token the other way
            // (or a fresh one), as Act does for the small calls.
            for (var attempt = 0; attempt < 2; attempt++)
            {
                long sent = 0;
                using (var form = new MultipartFormDataContent("----ParasiteGames" + Guid.NewGuid().ToString("N")))
                {
                    foreach (var f in files)
                    {
                        var name = Path.GetFileName(f);
                        // One multipart request holds every package; Upload streams each file from disk instead of loading it into memory.
                        var part = new Upload(f, n =>
                        {
                            sent += n;
                            progress?.Report(new Progress { Stage = "upload", Done = sent, Total = total });
                        }, ct);
                        part.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                        part.Headers.TryAddWithoutValidation("Content-Disposition", $"form-data; name=\"{name}\"; filename=\"{name}\"");
                        form.Add(part);
                    }
                    r = await Send(HttpMethod.Post, "/api/app/packagemanager/package?package=" + Uri.EscapeDataString(Path.GetFileName(files[0])), form, ct);
                }
                if ((int)r.StatusCode != 403) break;
                if (attempt == 1) { if (flipped) RawToken[Base] = !UseRaw; break; }   // (the other way didn't help either: put it back)
                if (csrfRaw != null && csrfRaw != csrf) { flipped = true; RawToken[Base] = !UseRaw; Log.Write("xbox install: 403, trying the token the other way"); }
                else { Log.Write("xbox install: 403, trying a fresh token"); csrf = csrfRaw = null; jar.Remove("CSRF-Token"); await Hello(ct); }
            }
            await Check(r, "take the package");
            // the Xbox installs it now: 204 while it's at it, then 200 (and what happened)
            // (the portal has no push notification, so poll its install state every 1.5 seconds, for up to 20 minutes)
            progress?.Report(new Progress { Stage = "xbox" });
            var until = DateTime.UtcNow.AddMinutes(20);
            while (DateTime.UtcNow < until)
            {
                await Task.Delay(1500, ct);
                var s = await Send(HttpMethod.Get, "/api/app/packagemanager/state", null, ct, TimeSpan.FromSeconds(30));
                var code = (int)s.StatusCode;
                if (code == 204) continue;
                var body = await s.Content.ReadAsStringAsync();
                var d = string.IsNullOrWhiteSpace(body) ? null : Json.Parse(body);
                if (code == 200 && (d == null || d.Bool("Success", true))) return;
                throw new LauncherException("The Xbox couldn't install it: " + (d?.Str("Reason") ?? d?.Str("CodeText") ?? $"error {code}") + ".");
            }
            throw new LauncherException("The Xbox is taking very long to install it. Look at Dev Home on the TV.");
        }

        /// <summary>Starts the app on the console: POST /api/taskmanager/app with the app id (PackageRelativeId, "FAMILY!App")
        /// and the package's full name, each base64 then URL-escaped. That's Microsoft's documented form; if the console
        /// turns it down for another reason than the password, the app id alone (the form homebrew tools for retail Dev
        /// Mode consoles use).</summary>
        public async Task Launch(XboxApp app, CancellationToken ct = default)
        {
            var appid = app.RelativeId ?? (app.FamilyName != null ? app.FamilyName + "!App" : null)
                        ?? throw new LauncherException("The Xbox didn't say how to start it. Start it from Dev Home on the TV.");
            HttpResponseMessage r = null;
            foreach (var q in new[] { $"appid={Q(appid)}&package={Q(app.FullName)}", $"appid={Q(appid)}" })
            {
                r = await Act(HttpMethod.Post, "/api/taskmanager/app?" + q, "start", ct, TimeSpan.FromSeconds(30));
                if (r.IsSuccessStatusCode || (int)r.StatusCode == 401) break;
                Log.Write($"xbox start ({(q.Contains("package=") ? "app id and package" : "app id only")}): {(int)r.StatusCode} {await Why(r) ?? "(no reason given)"}"
                          + (await ErrorCode(r) is long code ? $" 0x{code & 0xFFFFFFFF:X8}" : ""));
                if (await ErrorCode(r) == NoProfileSignedIn)
                    throw new LauncherException("The Xbox wants a profile signed in before it starts a game. Sign in on the Xbox (there may be a sign-in prompt on the TV), then press Play again.");
            }
            await Check(r, "start it", "Start it from Dev Home on the TV for now: the launcher still notices it running.");
        }

        /// <summary>Base64, then URL-escaped, for the task manager's query string.</summary>
        static string Q(string x) => Uri.EscapeDataString(Convert.ToBase64String(Encoding.UTF8.GetBytes(x)));

        /// <summary>Is the app running on the console now? (Device Portal's process list carries each app's package name.)</summary>
        public async Task<bool> IsRunning(XboxApp app, CancellationToken ct = default)
        {
            var r = await Send(HttpMethod.Get, "/api/resourcemanager/processes", null, ct, TimeSpan.FromSeconds(20));
            await Check(r, "list what's running");
            var d = Json.Parse(await r.Content.ReadAsStringAsync());
            return (d?.Arr("Processes") ?? new List<Dictionary<string, object>>())
                .Any(p => string.Equals(p.Str("PackageFullName"), app.FullName, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Stops the app on the console (as closing it would): DELETE /api/taskmanager/app with the package's full
        /// name; if the console turns that down, again with forcestop=yes (documented: stop all its processes).</summary>
        public async Task Stop(XboxApp app, CancellationToken ct = default)
        {
            HttpResponseMessage r = null;
            foreach (var q in new[] { $"package={Q(app.FullName)}", $"package={Q(app.FullName)}&forcestop=yes" })
            {
                r = await Act(HttpMethod.Delete, "/api/taskmanager/app?" + q, "stop", ct, TimeSpan.FromSeconds(30));
                if (r.IsSuccessStatusCode || (int)r.StatusCode == 401) break;
                Log.Write($"xbox stop{(q.Contains("forcestop") ? " (forced)" : "")}: {(int)r.StatusCode} {await Why(r) ?? "(no reason given)"}");
            }
            await Check(r, "stop it", "Quit it on the Xbox for now.");
        }

        /// <summary>Removes the app from the console. Its saves on the Xbox go with it.</summary>
        public async Task Uninstall(XboxApp app, CancellationToken ct = default)
        {
            var r = await Act(HttpMethod.Delete, $"/api/app/packagemanager/package?package={Uri.EscapeDataString(app.FullName)}", "remove", ct, TimeSpan.FromMinutes(5));
            await Check(r, "remove it");
        }

        /// <summary>A screenshot of what's on the TV right now (PNG or JPEG bytes).</summary>
        public async Task<byte[]> Screenshot(CancellationToken ct = default)
        {
            var r = await Send(HttpMethod.Get, "/ext/screenshot?download=false&hdr=false", null, ct, TimeSpan.FromSeconds(30));
            if ((int)r.StatusCode == 404) throw new LauncherException("This Xbox's Device Portal doesn't offer screenshots.");
            await Check(r, "take a screenshot");
            return await r.Content.ReadAsByteArrayAsync();
        }

        /// <summary>The game's own log from its app folder on the console (Unity writes UnityPlayer.log in TempState), or
        /// null if the Xbox won't hand it over. Only the last ~400 KB.</summary>
        public async Task<string> GameLog(XboxApp app, CancellationToken ct = default)
        {
            foreach (var (path, name) in new[] { ("\\TempState", "UnityPlayer.log"), ("\\LocalState", "UnityPlayer.log"), ("\\TempState", "Player.log"), ("\\LocalState", "Player.log") })
            {
                var q = $"/api/filesystem/apps/file?knownfolderid=LocalAppData&packagefullname={Uri.EscapeDataString(app.FullName)}&path={Uri.EscapeDataString(path)}&filename={Uri.EscapeDataString(name)}";
                try
                {
                    var r = await Send(HttpMethod.Get, q, null, ct, TimeSpan.FromSeconds(30));
                    if (!r.IsSuccessStatusCode) continue;
                    var text = await r.Content.ReadAsStringAsync();
                    return text.Length > 400_000 ? text.Substring(text.Length - 400_000) : text;
                }
                catch (LauncherException) { throw; }
                catch (Exception e) { Log.Write("xbox log: " + e.GetType().Name); }
            }
            return null;
        }

        /// <summary>A file as an upload part, saying how much has gone (with its length, so the upload isn't chunked).</summary>
        class Upload : HttpContent
        {
            readonly string path;
            readonly Action<long> sent;
            readonly CancellationToken ct;

            /// <param name="sent">Called with the number of bytes written each time, for the progress bar.</param>
            public Upload(string path, Action<long> sent, CancellationToken ct) { this.path = path; this.sent = sent; this.ct = ct; }

            /// <summary>Copies the file to the request stream in 64 KB blocks.</summary>
            protected override async Task SerializeToStreamAsync(Stream stream, TransportContext context)
            {
                var buf = new byte[1 << 16];
                using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, true))
                {
                    int n;
                    while ((n = await f.ReadAsync(buf, 0, buf.Length, ct)) > 0)
                    {
                        await stream.WriteAsync(buf, 0, n, ct);
                        sent(n);
                    }
                }
            }

            /// <summary>Reports the file's length, so the request gets a Content-Length header instead of chunked encoding
            /// (the portal's upload handler needs that).</summary>
            protected override bool TryComputeLength(out long length)
            {
                length = new FileInfo(path).Length;
                return true;
            }
        }
    }

    /// <summary>
    /// The Xbox test builds (1.5, reworked in 1.7). The Xbox is its own edition of the game (<see cref="GameEntry.IsXbox"/>),
    /// with its own button and Build tab. Several consoles can be set up (one is current). New builds download ahead,
    /// and can go onto the Xbox by themselves; an older build can be put back. While the launcher runs, it looks once a
    /// minute whether the game is running on the Xbox, for tester playtime and the feedback form after a long session.
    /// </summary>
    public partial class LauncherState
    {
        /// <summary>The Xbox state changed (the Xbox parts redraw; the rest of the app listens to Changed).</summary>
        public event Action XboxChanged;
        /// <summary>The newest Xbox build the bot knows of.</summary>
        public XboxBuild XboxLatest;
        /// <summary>Every Xbox build (newest first, from /launcher/xbox/builds), for putting an older one back. Null when not known.</summary>
        public List<Dictionary<string, object>> XboxBuilds;
        /// <summary>What is on the current console, as of the last time it was asked (null: not installed or not asked yet).</summary>
        public XboxApp XboxInstalled;
        /// <summary>The game is running on the Xbox (as of the last look).</summary>
        public bool XboxRunning;
        /// <summary>The last thing that went wrong, in words fit for the page.</summary>
        public string XboxProblem;
        /// <summary>Progress of the job under way (stages: download, verify, upload, xbox, remove).</summary>
        public Progress XboxProgress;
        /// <summary>Cancels the job in progress (null when none). XboxJobKind: "install" or "ahead" (downloading ahead).</summary>
        public CancellationTokenSource XboxJob;
        public string XboxJobKind, XboxJobVersion;
        /// <summary>True while <see cref="RefreshXbox"/> is running.</summary>
        public bool XboxChecking;
        /// <summary>A build already downloaded (ahead), ready to send to the Xbox.</summary>
        public string XboxReady;
        string xboxPassword;                  // for this run only, when it isn't remembered
        DateTime? xboxPlayStart;              // a play session on the Xbox, seen by XboxPoll
        string xboxPlayVersion;
        System.Windows.Threading.DispatcherTimer xboxTimer;
        DateTime xboxNextRefresh;

        void XboxFire() => XboxChanged?.Invoke();

        /// <summary>The Xbox edition (the game with Xbox test builds), or null.</summary>
        public Game XboxGame => Games.FirstOrDefault(g => g.Entry.IsXbox);

        /// <summary>True when the current console's address, user name and password are all known.</summary>
        public bool XboxSetUp => !string.IsNullOrEmpty(Settings.XboxHost) && !string.IsNullOrEmpty(Settings.XboxUser) && XboxPassword != null;

        /// <summary>The current console's name (or address).</summary>
        public string XboxLabel => string.IsNullOrEmpty(Settings.XboxName) ? Settings.XboxHost : Settings.XboxName;

        /// <summary>A newer build than the one on the Xbox is out.</summary>
        public bool XboxNewer => XboxLatest != null && XboxInstalled != null && PcGames.CompareVersions(XboxLatest.Version, XboxInstalled.Version) > 0;

        /// <summary>The Device Portal password: the one typed this run, else the remembered one (DPAPI-decrypted), else null.</summary>
        public string XboxPassword => xboxPassword ?? Unprotect(Settings.XboxPass);

        /// <summary>Extra bytes for DPAPI, so a remembered password only decrypts here, for this Windows user.</summary>
        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("ParasiteGames.Xbox");
        static string Protect(string pw) => pw == null ? null : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(pw), Entropy, DataProtectionScope.CurrentUser));
        static string Unprotect(string s)
        {
            if (string.IsNullOrEmpty(s)) return null;
            try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(s), Entropy, DataProtectionScope.CurrentUser)); }
            catch (Exception) { return null; }
        }

        /// <summary>A portal client for the current console. Callers dispose it.</summary>
        XboxPortal Portal() => new XboxPortal(Settings.XboxHost, Settings.XboxUser, XboxPassword, Settings.XboxCert);

        // ===================================================================================== the consoles
        /// <summary>Every Xbox set up on this PC: {name, host, user, cert, pass}; the current one is marked by its host.</summary>
        public List<Dictionary<string, object>> XboxConsoles => Settings.XboxConsoles;

        /// <summary>Saves the current console into the list (a new one is added; the same address is updated).</summary>
        void RememberConsole()
        {
            if (string.IsNullOrEmpty(Settings.XboxHost)) return;
            var list = Settings.XboxConsoles;
            var c = list.FirstOrDefault(x => string.Equals(x.Str("host"), Settings.XboxHost, StringComparison.OrdinalIgnoreCase));
            if (c == null) list.Add(c = new Dictionary<string, object>());
            c["name"] = Settings.XboxName; c["host"] = Settings.XboxHost; c["user"] = Settings.XboxUser; c["cert"] = Settings.XboxCert; c["pass"] = Settings.XboxPass;
        }

        /// <summary>Makes another saved console the current one (its game, builds and running state are asked again).</summary>
        public void SwitchXbox(string host)
        {
            var c = Settings.XboxConsoles.FirstOrDefault(x => string.Equals(x.Str("host"), host, StringComparison.OrdinalIgnoreCase));
            if (c == null) return;
            RememberConsole();
            Settings.XboxHost = c.Str("host"); Settings.XboxUser = c.Str("user"); Settings.XboxCert = c.Str("cert"); Settings.XboxPass = c.Str("pass"); Settings.XboxName = c.Str("name");
            xboxPassword = null; XboxInstalled = null; XboxRunning = false; XboxProblem = null; xboxPlayStart = null;
            Settings.Save();
            XboxFire();
            _ = RefreshXbox(XboxGame);
        }

        /// <summary>Renames the current console ("Living room").</summary>
        public void RenameXbox(string name)
        {
            Settings.XboxName = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
            RememberConsole();
            Settings.Save();
            XboxFire();
        }

        /// <summary>Forgets a console (the current one when host is null): address, user, password, certificate.
        /// If it was the current one and others are saved, the first of them becomes current.</summary>
        public void ForgetXbox(string host = null)
        {
            host = host ?? Settings.XboxHost;
            Settings.XboxConsoles.RemoveAll(x => string.Equals(x.Str("host"), host, StringComparison.OrdinalIgnoreCase));
            if (string.Equals(host, Settings.XboxHost, StringComparison.OrdinalIgnoreCase))
            {
                Settings.XboxHost = Settings.XboxUser = Settings.XboxPass = Settings.XboxCert = Settings.XboxName = null;
                xboxPassword = null; XboxInstalled = null; XboxRunning = false; XboxProblem = null; xboxPlayStart = null;
                if (Settings.XboxConsoles.FirstOrDefault() is Dictionary<string, object> next) { Settings.Save(); SwitchXbox(next.Str("host")); return; }
            }
            Settings.Save();
            XboxFire();
        }

        /// <summary>Connects with these details; on success this console becomes the current one and is saved (the password
        /// encrypted for this Windows user, if remember). Its name defaults to the one the console gives.</summary>
        /// <returns>Null on success, otherwise the message to show.</returns>
        public async Task<string> ConnectXbox(string host, string user, string password, bool remember, Game g = null, string name = null)
        {
            try
            {
                // trust-on-first-use per address: a saved console's certificate is required again; a new address learns its own
                var saved = Settings.XboxConsoles.FirstOrDefault(x => string.Equals(XboxPortal.Address(x.Str("host") ?? ""), XboxPortal.Address(host), StringComparison.OrdinalIgnoreCase));
                var pinned = saved?.Str("cert") ?? (string.Equals(XboxPortal.Address(host), XboxPortal.Address(Settings.XboxHost ?? ""), StringComparison.OrdinalIgnoreCase) ? Settings.XboxCert : null);
                using (var p = new XboxPortal(host, user, password, pinned))
                {
                    var info = await p.Hello();
                    RememberConsole();
                    Settings.XboxHost = host.Trim();
                    Settings.XboxUser = user;
                    Settings.XboxCert = p.Thumbprint;
                    Settings.XboxName = string.IsNullOrWhiteSpace(name) ? info.Str("ComputerName") ?? saved?.Str("name") : name.Trim();
                    xboxPassword = password;
                    Settings.XboxPass = remember ? Protect(password) : null;
                    RememberConsole();
                    Settings.Save();
                    XboxProblem = null;
                    Log.Write($"xbox: connected to {XboxLabel}");
                    g = g ?? XboxGame;
                    if (g?.Entry.Xbox != null) { XboxInstalled = await p.Find(g.Entry.Xbox.Identity); XboxRunning = XboxInstalled != null && await p.IsRunning(XboxInstalled); }
                    XboxFire();
                    StartXboxTimer();
                    return null;
                }
            }
            catch (LauncherException e) { return e.Message; }
            catch (Exception e) { Log.Error("xbox connect", e); return "Couldn't connect: " + e.Message; }
        }

        // ===================================================================================== what's out, what's on the Xbox
        /// <summary>The newest Xbox build and every build, and what's on the console (when it's set up).</summary>
        public async Task RefreshXbox(Game g)
        {
            g = g ?? XboxGame;
            if (g?.Entry.Xbox == null || XboxChecking) return;
            XboxChecking = true;
            XboxFire();
            try
            {
                var key = Uri.EscapeDataString(g.Entry.BotKey);
                var nightly = Settings.Nightly && NightlyAllowed ? "&channel=nightly" : "";
                var r = await Api.Get($"/launcher/xbox/build?game={key}&link=0" + nightly);
                XboxLatest = r.Ok ? XboxBuild.From(r.Data) : null;
                var all = await Api.Get($"/launcher/xbox/builds?game={key}");
                XboxBuilds = all.Ok ? all.Data.Arr("builds") : null;
                // don't poll the console while a job is sending it a build
                if (XboxSetUp && (XboxJob == null || XboxJobKind == "ahead"))
                    using (var p = Portal())
                        try
                        {
                            XboxInstalled = await p.Find(g.Entry.Xbox.Identity, default, XboxInstalled?.Version);
                            XboxRunning = XboxInstalled != null && await p.IsRunning(XboxInstalled);
                            XboxProblem = null;
                        }
                        catch (LauncherException e) { XboxProblem = e.Message; }
                if (Directory.Exists(XboxFolder(XboxLatest?.Version)) && XboxLatest != null && XboxReady == null && XboxFilesThere(XboxLatest)) XboxReady = XboxLatest.Version;
            }
            catch (Exception e) { Log.Error("xbox refresh", e); }
            finally { XboxChecking = false; XboxFire(); }
            StartXboxTimer();
            MaybeXboxAhead(g);
        }

        static string XboxFolder(string version) => version == null ? null : Path.Combine(Paths.Downloads, "xbox", version);

        /// <summary>All of a build's files are already downloaded (with the right sizes).</summary>
        static bool XboxFilesThere(XboxBuild b)
        {
            var f = XboxFolder(b.Version);
            return b.Files.Count > 0 && b.Files.All(x => File.Exists(Path.Combine(f, x.Name)) && new FileInfo(Path.Combine(f, x.Name)).Length == x.Size);
        }

        /// <summary>Downloads a build's packages (main first), each checked; kept in Downloads\xbox\VERSION. Older folders are
        /// swept, except the newest build's and the one wanted.</summary>
        async Task<List<string>> DownloadXbox(Game g, string version, IProgress<Progress> progress, CancellationToken ct)
        {
            string Query(string v) => $"/launcher/xbox/build?game={Uri.EscapeDataString(g.Entry.BotKey)}" + (Settings.Nightly && NightlyAllowed ? "&channel=nightly" : "")
                                      + (v != null ? "&version=" + Uri.EscapeDataString(v) : "");
            var r = await Api.Get(Query(version));
            if (!r.Ok) throw new LauncherException(r.Message);
            var b = XboxBuild.From(r.Data);
            if (version == null) XboxLatest = b;
            var folder = XboxFolder(b.Version);
            var keep = new[] { folder, XboxFolder(XboxLatest?.Version) };
            var root = Path.GetDirectoryName(folder);
            foreach (var old in Directory.Exists(root) ? Directory.GetDirectories(root) : new string[0])
                if (!keep.Any(k => string.Equals(k, old, StringComparison.OrdinalIgnoreCase))) try { Directory.Delete(old, true); } catch (Exception) { }
            var files = new List<string>();
            long before = 0, all = b.Size;
            foreach (var f in b.Files)
            {
                var offset = before;
                // each file's progress, re-scaled into one bar across all of them (checking keeps its own label)
                var each = new Progress<Progress>(p => progress?.Report(new Progress
                {
                    Stage = p.Stage == "verify" ? "verify" : "download", Done = offset + p.Done * f.Size / Math.Max(1, p.Total), Total = all, BytesPerSecond = p.BytesPerSecond,
                }));
                var bi = new BuildInfo { Version = b.Version, File = f.Name, Url = f.Url, Sha256 = f.Sha256, Size = f.Size };
                files.Add(await PcGames.Download(bi, async () =>
                {   // a link ran out mid-download: ask for fresh ones
                    var rr = await Api.Get(Query(b.Version));
                    if (rr.Error == "not_tester" || rr.Error == "not_member") throw new LauncherException("Your tester access has ended, so the download stopped.");
                    var nf = rr.Ok ? XboxBuild.From(rr.Data).Files.FirstOrDefault(z => z.Name == f.Name) : null;
                    return nf == null ? null : new BuildInfo { Version = b.Version, File = nf.Name, Url = nf.Url, Sha256 = nf.Sha256, Size = nf.Size };
                }, each, ct, folder));
                before += f.Size;
            }
            return files;
        }

        /// <summary>Puts a build on the current Xbox: the newest one, or (version) any other. An older build than the one on
        /// the Xbox means removing the game first, which deletes its saves there, so it asks. quiet: the automatic update.</summary>
        /// <returns>True if it's on the console afterwards. Problems become toasts and <see cref="XboxProblem"/>.</returns>
        public async Task<bool> InstallOnXbox(Game g, string version = null, bool quiet = false)
        {
            g = g ?? XboxGame;
            var x = g?.Entry.Xbox;
            if (x == null || !XboxSetUp) return false;
            if (XboxJob != null)
            {
                if (XboxJobKind != "ahead") return false;
                XboxJob.Cancel();   // (a download ahead gives way: what it fetched is kept)
                while (XboxJob != null) await Task.Delay(100);
            }
            await CheckMe();   // testers only, checked live like every other test-build download
            if (g.Entry.TestersOnly && Access() != AccessLevel.Tester) { Toast(Online ? $"{g.Name}'s test builds are for testers only." : "Can't reach ParasiteGames right now."); return false; }
            var older = version != null && XboxInstalled != null && PcGames.CompareVersions(version, XboxInstalled.Version) < 0;
            if (older && !quiet && !AskYesNo($"Putting {version} back on your Xbox means removing {XboxInstalled.Version} first, and that deletes {g.Name}'s saves on the Xbox. Go ahead?"))
                return false;
            XboxJob = new CancellationTokenSource();
            XboxJobKind = "install";
            XboxJobVersion = version ?? XboxLatest?.Version;
            var ct = XboxJob.Token;
            XboxProblem = null;
            XboxProgress = new Progress { Stage = "download" };
            XboxFire();
            var progress = new Progress<Progress>(p => { XboxProgress = p; XboxFire(); });
            try
            {
                var files = await DownloadXbox(g, version, progress, ct);
                using (var p = Portal())
                {
                    if (older)
                    {
                        XboxProgress = new Progress { Stage = "remove" };
                        XboxFire();
                        await p.Uninstall(XboxInstalled, ct);
                    }
                    await p.Install(files, progress, ct);
                    XboxInstalled = await p.Find(x.Identity, ct, version ?? XboxLatest?.Version);   // (the build just put on, not the one it replaced)
                }
                if (XboxInstalled == null) throw new LauncherException("The Xbox said it was done, but the game isn't in its list of apps. Look in Dev Home.");
                XboxReady = null;
                if (!quiet) Toast($"{g.Name} {XboxInstalled.Version} is on {XboxLabel}.");
                Notify($"{g.Name} {XboxInstalled.Version} is on your Xbox", (quiet ? "Updated by itself. " : "") + "Start it from here or from Dev Home. First time? In Dev Home, set its App type to Game.", "game:" + g.Key, "xbox");
                if (!quiet) Sound.Play("done");
                Log.Write($"xbox: installed {g.Key} {XboxInstalled.Version} on {XboxLabel}" + (quiet ? " (by itself)" : ""));
                return true;
            }
            catch (OperationCanceledException) { XboxProblem = null; if (!quiet) Toast("Stopped. Install again to carry on where it stopped."); return false; }
            catch (LauncherException e) { XboxProblem = e.Message; if (!quiet) Toast(e.Message); return false; }
            catch (Exception e) { Log.Error("xbox install", e); XboxProblem = "Something went wrong: " + e.Message; if (!quiet) Toast(XboxProblem); return false; }
            finally
            {
                XboxJob?.Dispose();
                XboxJob = null; XboxJobKind = XboxJobVersion = null;
                XboxProgress = null;
                XboxFire();
            }
        }

        /// <summary>Downloads a new Xbox build ahead (Settings: on by default), so installing it is just sending it to the Xbox.
        /// Only for an Xbox that has the game, when a newer build is out and nothing else is going on.</summary>
        void MaybeXboxAhead(Game g)
        {
            if (!Settings.XboxAhead || SelfTest && !XboxAheadInTest || g == null || XboxJob != null || !XboxNewer || !HasAccess(g)) return;
            if (XboxReady == XboxLatest.Version || XboxFilesThere(XboxLatest)) { XboxReady = XboxLatest.Version; XboxFire(); _ = MaybeXboxAutoUpdate(g); return; }
            XboxJob = new CancellationTokenSource();
            XboxJobKind = "ahead";
            XboxJobVersion = XboxLatest.Version;
            var ct = XboxJob.Token;
            XboxProgress = new Progress { Stage = "download" };
            XboxFire();
            var progress = new Progress<Progress>(p => { XboxProgress = p; XboxFire(); });
            Task.Run(async () => await DownloadXbox(g, XboxLatest.Version, progress, ct), ct).ContinueWith(t =>
            {
                XboxJob?.Dispose();
                XboxJob = null; XboxJobKind = XboxJobVersion = null;
                XboxProgress = null;
                if (t.Status == TaskStatus.RanToCompletion)
                {
                    XboxReady = XboxLatest?.Version;
                    Log.Write($"xbox: {XboxReady} downloaded ahead");
                    if (!Settings.XboxAutoUpdate) Notify($"{g.Name} {XboxReady} is ready for your Xbox", "Downloaded: installing it is just sending it to the Xbox.", "game:" + g.Key, "xbox");
                    _ = MaybeXboxAutoUpdate(g);
                }
                else if (t.Exception != null) Log.Error("xbox ahead", t.Exception.InnerException ?? t.Exception);
                XboxFire();
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        /// <summary>The self-test allows the download ahead (players' launchers always may; the self-test checks it once).</summary>
        public bool XboxAheadInTest;

        /// <summary>Settings > Update my Xbox by itself: a newer build goes on when the Xbox is reachable and the game isn't running.</summary>
        async Task MaybeXboxAutoUpdate(Game g)
        {
            if (!Settings.XboxAutoUpdate || g == null || XboxJob != null || !XboxNewer || XboxRunning || !XboxSetUp || XboxProblem != null) return;
            Log.Write("xbox: updating by itself");
            await InstallOnXbox(g, null, quiet: true);
        }

        /// <summary>Cancels the Xbox job in progress.</summary>
        public void StopXbox() => XboxJob?.Cancel();

        // ===================================================================================== on the console
        /// <summary>Does something to the installed game on the console, with errors as toasts.</summary>
        async Task<bool> OnXbox(Game g, string doing, Func<XboxPortal, XboxApp, Task> act)
        {
            g = g ?? XboxGame;
            if (g?.Entry.Xbox == null || !XboxSetUp) return false;
            try
            {
                using (var p = Portal())
                {
                    var app = await p.Find(g.Entry.Xbox.Identity, default, XboxInstalled?.Version) ?? throw new LauncherException($"{g.Name} isn't on {XboxLabel} yet.");
                    await act(p, app);
                    XboxInstalled = await p.Find(g.Entry.Xbox.Identity, default, app.Version);
                    XboxRunning = XboxInstalled != null && await p.IsRunning(XboxInstalled);
                }
                return true;
            }
            catch (LauncherException e) { Toast(e.Message); return false; }
            catch (Exception e) { Log.Error("xbox " + doing, e); Toast($"Couldn't {doing}: " + e.Message); return false; }
            finally { XboxFire(); }
        }

        /// <summary>Starts the installed game on the console.</summary>
        public async Task<bool> StartOnXbox(Game g)
        {
            var ok = await OnXbox(g, "start it", (p, app) => p.Launch(app));
            if (ok) { Toast($"{(g ?? XboxGame).Name} is starting on {XboxLabel}."); XboxRunning = true; NoteXboxPlay(true); XboxFire(); }
            return ok;
        }

        /// <summary>Stops the game on the console.</summary>
        public async Task<bool> StopOnXbox(Game g)
        {
            var ok = await OnXbox(g, "stop it", (p, app) => p.Stop(app));
            if (ok) { Toast($"Stopped on {XboxLabel}."); XboxRunning = false; NoteXboxPlay(false); XboxFire(); }
            return ok;
        }

        /// <summary>Stops the game on the console, then starts it again.</summary>
        public async Task<bool> RestartOnXbox(Game g)
        {
            var ok = await OnXbox(g, "restart it", async (p, app) => { await p.Stop(app); await Task.Delay(2500); await p.Launch(app); });
            if (ok) Toast($"Restarting on {XboxLabel}.");
            return ok;
        }

        /// <summary>Removes the game from the console (asks first: its saves on the Xbox go with it).</summary>
        public async Task<bool> UninstallFromXbox(Game g)
        {
            g = g ?? XboxGame;
            if (!AskYesNo($"Remove {g.Name} from {XboxLabel}? Its saves on the Xbox are deleted with it.")) return false;
            var ok = await OnXbox(g, "remove it", (p, app) => p.Uninstall(app));
            if (ok) { XboxInstalled = null; XboxRunning = false; Toast($"{g.Name} is off {XboxLabel}."); XboxFire(); }
            return ok;
        }

        /// <summary>A picture of what's on the Xbox's screen now, for a bug report. Null (with a toast) if it can't.</summary>
        public async Task<BugPicture> XboxScreenshot()
        {
            if (!XboxSetUp) { Toast("Set up your Xbox first (Blackthorn's Xbox test build)."); return null; }
            try
            {
                using (var p = Portal())
                {
                    var bytes = await p.Screenshot();
                    using (var ms = new MemoryStream(bytes))
                        return BugPictures.From(System.Windows.Media.Imaging.BitmapFrame.Create(ms, System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad));
                }
            }
            catch (LauncherException e) { Toast(e.Message); return null; }
            catch (Exception e) { Log.Error("xbox screenshot", e); Toast("Couldn't get a picture from the Xbox: " + e.Message); return null; }
        }

        /// <summary>The game's log from the Xbox (names taken out, as on PC), or null.</summary>
        public async Task<string> XboxLog(Game g)
        {
            g = g ?? XboxGame;
            if (g?.Entry.Xbox == null || !XboxSetUp) return null;
            try
            {
                using (var p = Portal())
                {
                    var app = await p.Find(g.Entry.Xbox.Identity, default, XboxInstalled?.Version);
                    return app == null ? null : PlaySession.Scrub(await p.GameLog(app));
                }
            }
            catch (Exception e) { Log.Write("xbox log: " + e.Message); return null; }
        }

        // ===================================================================================== every minute: playing on the Xbox
        /// <summary>Looks once a minute (while the launcher runs) whether the game is running on the Xbox, for tester playtime and
        /// the feedback form after a long session; every 10 minutes it also refreshes the builds (and may update by itself).</summary>
        void StartXboxTimer()
        {
            if (xboxTimer != null || SelfTest || !XboxSetUp) return;
            xboxTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
            xboxTimer.Tick += async (s, e) => await XboxPoll();
            xboxTimer.Start();
        }

        /// <summary>One look at the Xbox (see <see cref="StartXboxTimer"/>). Public for the self-test.</summary>
        public async Task XboxPoll()
        {
            var g = XboxGame;
            if (g == null || !XboxSetUp || XboxJob != null && XboxJobKind != "ahead") return;
            if (DateTime.Now >= xboxNextRefresh) { xboxNextRefresh = DateTime.Now.AddMinutes(10); await RefreshXbox(g); await MaybeXboxAutoUpdate(g); }
            if (XboxInstalled == null) { NoteXboxPlay(false); return; }
            try
            {
                using (var p = Portal())
                    XboxRunning = await p.IsRunning(XboxInstalled);
            }
            catch (Exception) { XboxRunning = false; }   // (the Xbox is off or asleep: a session ends)
            NoteXboxPlay(XboxRunning);
            XboxFire();
        }

        /// <summary>A play session on the Xbox starts or ends. An ended one counts in tester playtime (as "VERSION-Xbox") and,
        /// after a long one, brings up that build's feedback form.</summary>
        void NoteXboxPlay(bool running)
        {
            if (running && xboxPlayStart == null) { xboxPlayStart = DateTime.Now; xboxPlayVersion = XboxInstalled?.Version; Log.Write($"xbox: playing {xboxPlayVersion}"); return; }
            if (running || xboxPlayStart == null) return;
            var minutes = (int)Math.Round((DateTime.Now - xboxPlayStart.Value).TotalMinutes);
            var version = xboxPlayVersion;
            xboxPlayStart = null;
            Log.Write($"xbox: session ended, {minutes} min of {version}");
            if (version == null || minutes < 1) return;
            _ = SendPlaytime(version + "-Xbox", minutes);
            if (Settings.AskFeedback && minutes >= FeedbackAfterMinutes) _ = OfferFeedback(XboxGame, version + "-Xbox");
        }

        // ===================================================================================== the Xbox edition's button and status
        /// <summary>The page asks for the setup guide (the Xbox edition's SET UP YOUR XBOX button).</summary>
        public event Action<Game> XboxSetUpWanted;

        /// <summary>The Xbox edition's big button: set up, a job running, install, update, play, or check again.</summary>
        GameAction XboxActionFor(Game g)
        {
            if (!XboxSetUp) return new GameAction { Kind = ActionKind.XboxSetUp, Label = "SET UP YOUR XBOX", Icon = "" };
            if (XboxJob != null && XboxJobKind == "install")
                return new GameAction { Kind = ActionKind.Busy, Label = "CANCEL", Icon = "", Enabled = XboxProgress?.Stage != "xbox" && XboxProgress?.Stage != "remove" };
            if (XboxProblem != null && XboxInstalled == null) return new GameAction { Kind = ActionKind.XboxCheck, Label = "CHECK YOUR XBOX", Icon = "" };
            if (XboxInstalled == null)
                return new GameAction { Kind = ActionKind.Install, Label = "INSTALL ON XBOX", Icon = "", Enabled = XboxLatest != null && Online && XboxJob == null || XboxJobKind == "ahead" };
            if (XboxNewer) return new GameAction { Kind = ActionKind.Update, Label = "UPDATE ON XBOX", Icon = "", Enabled = Online };
            if (XboxRunning) return new GameAction { Kind = ActionKind.Running, Label = "PLAYING ON XBOX", Icon = "", Enabled = false };
            return new GameAction { Kind = ActionKind.Play, Label = "PLAY ON XBOX", Icon = "" };
        }

        /// <summary>The Xbox edition's line in the library and on cards.</summary>
        string XboxStatus(Game g, out bool alert)
        {
            alert = false;
            if (!HasAccess(g)) return "Testers only";
            if (!XboxSetUp) return "Set up your Xbox";
            if (XboxJob != null)
            {
                alert = XboxJobKind == "install";
                return XboxJobKind == "ahead" ? $"Downloading {XboxJobVersion} ahead…" : XboxProgress?.Stage == "upload" || XboxProgress?.Stage == "xbox" ? "Installing on your Xbox…" : "Downloading…";
            }
            if (XboxRunning) return $"Playing on {XboxLabel}";
            if (XboxInstalled == null) return XboxProblem != null ? "Can't reach your Xbox" : XboxLatest != null ? $"Ready to install · {PcGames.Size(XboxLatest.Size)}" : "Not on your Xbox";
            if (XboxNewer) { alert = true; return XboxReady == XboxLatest.Version ? $"Update {XboxLatest.Version} ready" : $"Update {XboxLatest.Version}"; }
            return $"On {XboxLabel} · {XboxInstalled.Version}";
        }

        /// <summary>The self-test asks for the automatic update now (players' launchers do it from the timer and after a download ahead).</summary>
        public Task XboxAutoUpdateNow() => MaybeXboxAutoUpdate(XboxGame);

        /// <summary>The self-test pretends a session of this many minutes started (to check playtime and feedback).</summary>
        public void PretendXboxSession(int minutesAgo) { xboxPlayStart = DateTime.Now.AddMinutes(-minutesAgo); xboxPlayVersion = XboxInstalled?.Version; }
    }
}
