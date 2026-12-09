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
    }

    /// <summary>
    /// The Xbox's Device Portal, in Developer Mode (Dev Home > Remote Access Settings turns it on, with a user name and
    /// password). It's on the home network at https://ADDRESS:11443 with the console's own certificate: the first one
    /// seen is remembered, and a different one later is refused (someone else answering at that address).
    /// Calls that change something carry the CSRF token the console hands out as a cookie.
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
        /// <summary>Holds the CSRF-Token cookie the portal sets.</summary>
        readonly CookieContainer cookies = new CookieContainer();
        /// <summary>The CSRF token to send back in the X-CSRF-Token header on anything that changes state.</summary>
        string csrf;

        /// <param name="address">The console's address (see <see cref="Address"/>).</param>
        /// <param name="user">Device Portal user name and password: HTTP Basic, set in Dev Home on the console.</param>
        /// <param name="pinnedThumbprint">The saved certificate to require, or null to accept (and report) the first one seen.</param>
        public XboxPortal(string address, string user, string password, string pinnedThumbprint)
        {
            Base = Address(address);
            pinned = pinnedThumbprint;
            var h = new HttpClientHandler { CookieContainer = cookies, UseCookies = true };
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
            if (csrf != null) req.Headers.Add("X-CSRF-Token", csrf);
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                if (timeout != null) cts.CancelAfter(timeout.Value);
                try
                {
                    var r = await http.SendAsync(req, cts.Token);
                    // The portal sets the token in a cookie named CSRF-Token; we copy it into the X-CSRF-Token header next time.
                    foreach (Cookie c in cookies.GetCookies(new Uri(Base)))
                        if (c.Name == "CSRF-Token") csrf = c.Value;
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

        /// <summary>Throws a <see cref="LauncherException"/> with the portal's own reason if the response isn't a success.</summary>
        /// <param name="doing">What was being attempted, for the message ("take the package").</param>
        static async Task Check(HttpResponseMessage r, string doing)
        {
            if (r.IsSuccessStatusCode) return;
            var code = (int)r.StatusCode;
            if (code == 401) throw new LauncherException("The Xbox turned down the user name or password. They're the ones you set in Dev Home > Remote Access Settings.");
            var body = "";
            try { body = await r.Content.ReadAsStringAsync(); } catch (Exception) { }
            var d = Json.Parse(body);
            var why = d?.Str("Reason") ?? d?.Str("CodeText") ?? (body.Length > 160 ? body.Substring(0, 160) : body);
            throw new LauncherException($"The Xbox couldn't {doing} ({code}{(string.IsNullOrWhiteSpace(why) ? "" : ": " + why.Trim())}).");
        }

        /// <summary>Signs in and gets the CSRF token: the console's name and system, or an exception that says what's wrong.</summary>
        public async Task<Dictionary<string, object>> Hello(CancellationToken ct = default)
        {
            var r = await Send(HttpMethod.Get, "/api/os/info", null, ct, TimeSpan.FromSeconds(10));
            await Check(r, "sign in");
            return Json.Parse(await r.Content.ReadAsStringAsync()) ?? new Dictionary<string, object>();
        }

        /// <summary>The installed package whose name is identity, or null.</summary>
        public async Task<XboxApp> Find(string identity, CancellationToken ct = default)
        {
            var r = await Send(HttpMethod.Get, "/api/app/packagemanager/packages", null, ct, TimeSpan.FromSeconds(30));
            await Check(r, "list its apps");
            var d = Json.Parse(await r.Content.ReadAsStringAsync());
            foreach (var p in d?.Arr("InstalledPackages") ?? new List<Dictionary<string, object>>())
            {
                var full = p.Str("PackageFullName") ?? "";
                if (!full.StartsWith(identity + "_", StringComparison.OrdinalIgnoreCase)) continue;
                var v = p.Obj("Version");
                return new XboxApp
                {
                    FullName = full, RelativeId = p.Str("PackageRelativeId"),
                    Version = v != null ? $"{v.Long("Major")}.{v.Long("Minor")}.{v.Long("Build")}.{v.Long("Revision")}" : full.Split('_').ElementAtOrDefault(1),
                };
            }
            return null;
        }

        /// <summary>Uploads the packages (the main one first, then what it needs) and waits until the Xbox has installed them.</summary>
        /// <param name="files">Local package files, main package first (the first file's name names the upload).</param>
        public async Task Install(IList<string> files, IProgress<Progress> progress, CancellationToken ct)
        {
            await Hello(ct);   // also fetches the CSRF token the upload needs
            var total = files.Sum(f => new FileInfo(f).Length);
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
                var r = await Send(HttpMethod.Post, "/api/app/packagemanager/package?package=" + Uri.EscapeDataString(Path.GetFileName(files[0])), form, ct);
                await Check(r, "take the package");
            }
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

        /// <summary>Starts the app on the console. The portal wants the app id and package name base64-encoded in the query string.</summary>
        public async Task Launch(XboxApp app, CancellationToken ct = default)
        {
            string B64(string x) => Convert.ToBase64String(Encoding.UTF8.GetBytes(x));
            var r = await Send(HttpMethod.Post, $"/api/taskmanager/app?appid={Uri.EscapeDataString(B64(app.RelativeId))}&package={Uri.EscapeDataString(B64(app.FullName))}",
                               new StringContent(""), ct, TimeSpan.FromSeconds(30));
            await Check(r, "start it");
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

    /// <summary>The Xbox test builds (1.5): set up the console once, then install, update and start the game on it.</summary>
    public partial class LauncherState
    {
        /// <summary>The Xbox state changed (the Xbox section redraws; the rest of the app listens to Changed).</summary>
        public event Action XboxChanged;
        /// <summary>The newest Xbox build the bot knows of, for the game with an Xbox entry.</summary>
        public XboxBuild XboxLatest;          // the newest Xbox build (for the game with one)
        /// <summary>What is on the console, as of the last time it was asked (null: not installed or not asked yet).</summary>
        public XboxApp XboxInstalled;         // what's on the console, when it was last asked
        /// <summary>The last thing that went wrong, in words fit for the page.</summary>
        public string XboxProblem;            // the last thing that went wrong, said plainly
        /// <summary>Progress of the install under way (stages: download, verify, upload, xbox).</summary>
        public Progress XboxProgress;         // the install under way ("download", "upload", "xbox")
        /// <summary>Cancels the install in progress (null when none).</summary>
        public CancellationTokenSource XboxJob;
        /// <summary>True while <see cref="RefreshXbox"/> is running.</summary>
        public bool XboxChecking;
        string xboxPassword;                  // for this run only, when it isn't remembered

        /// <summary>Raises <see cref="XboxChanged"/>.</summary>
        void XboxFire() => XboxChanged?.Invoke();

        /// <summary>True when an address, user name and password are all known.</summary>
        public bool XboxSetUp => !string.IsNullOrEmpty(Settings.XboxHost) && !string.IsNullOrEmpty(Settings.XboxUser) && XboxPassword != null;

        /// <summary>The Device Portal password: the one typed this run, else the remembered one (DPAPI-decrypted), else null.</summary>
        public string XboxPassword
        {
            get
            {
                if (xboxPassword != null) return xboxPassword;
                if (string.IsNullOrEmpty(Settings.XboxPass)) return null;
                try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(Settings.XboxPass), Entropy, DataProtectionScope.CurrentUser)); }
                catch (Exception) { return null; }
            }
        }

        /// <summary>Extra bytes for DPAPI, so the remembered password only decrypts here, for this Windows user.</summary>
        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("ParasiteGames.Xbox");

        /// <summary>A portal client for the saved console. Callers dispose it.</summary>
        XboxPortal Portal() => new XboxPortal(Settings.XboxHost, Settings.XboxUser, XboxPassword, Settings.XboxCert);

        /// <summary>Connects to the console with these details; on success they're kept (the password encrypted for this Windows user, if remember).</summary>
        /// <returns>Null on success, otherwise the message to show.</returns>
        public async Task<string> ConnectXbox(string host, string user, string password, bool remember, Game g = null)
        {
            try
            {
                // Only trust the saved certificate if it's the same console address; a new address gets trust-on-first-use again.
                var samePlace = string.Equals(XboxPortal.Address(host), XboxPortal.Address(Settings.XboxHost ?? ""), StringComparison.OrdinalIgnoreCase);
                using (var p = new XboxPortal(host, user, password, samePlace ? Settings.XboxCert : null))
                {
                    var info = await p.Hello();
                    Settings.XboxHost = host.Trim();
                    Settings.XboxUser = user;
                    Settings.XboxCert = p.Thumbprint;
                    xboxPassword = password;
                    Settings.XboxPass = remember ? Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(password), Entropy, DataProtectionScope.CurrentUser)) : null;
                    Settings.Save();
                    XboxProblem = null;
                    Log.Write($"xbox: connected to {info.Str("ComputerName") ?? host}");
                    if (g?.Entry.Xbox != null) XboxInstalled = await p.Find(g.Entry.Xbox.Identity);
                    XboxFire();
                    return null;
                }
            }
            catch (LauncherException e) { return e.Message; }
            catch (Exception e) { Log.Error("xbox connect", e); return "Couldn't connect: " + e.Message; }
        }

        /// <summary>Forgets the console completely (address, user, password, certificate).</summary>
        public void ForgetXbox()
        {
            Settings.XboxHost = Settings.XboxUser = Settings.XboxPass = Settings.XboxCert = null;
            xboxPassword = null;
            XboxInstalled = null;
            XboxProblem = null;
            Settings.Save();
            XboxFire();
        }

        /// <summary>The newest Xbox build, and what's on the console (when it's set up).</summary>
        public async Task RefreshXbox(Game g)
        {
            if (g?.Entry.Xbox == null || XboxChecking) return;
            XboxChecking = true;
            XboxFire();
            try
            {
                var r = await Api.Get($"/launcher/xbox/build?game={Uri.EscapeDataString(g.Key)}&link=0" + (Settings.Nightly && NightlyAllowed ? "&channel=nightly" : ""));
                XboxLatest = r.Ok ? XboxBuild.From(r.Data) : null;
                // Don't poll the console while an install is uploading to it.
                if (XboxSetUp && XboxJob == null)
                    using (var p = Portal())
                        try { XboxInstalled = await p.Find(g.Entry.Xbox.Identity); XboxProblem = null; }
                        catch (LauncherException e) { XboxProblem = e.Message; }
            }
            catch (Exception e) { Log.Error("xbox refresh", e); }
            finally { XboxChecking = false; XboxFire(); }
        }

        /// <summary>Downloads the newest Xbox build and installs it on the console.</summary>
        /// <returns>True if it's on the console afterwards. Problems become toasts and <see cref="XboxProblem"/>.</returns>
        public async Task<bool> InstallOnXbox(Game g)
        {
            var x = g.Entry.Xbox;
            if (x == null || XboxJob != null || !XboxSetUp) return false;
            await CheckMe();   // testers only, checked live like every other test-build download
            if (g.Entry.TestersOnly && Access() != AccessLevel.Tester) { Toast(Online ? $"{g.Name}'s test builds are for testers only." : "Can't reach ParasiteGames right now."); return false; }
            XboxJob = new CancellationTokenSource();
            var ct = XboxJob.Token;
            XboxProblem = null;
            XboxProgress = new Progress { Stage = "download" };
            XboxFire();
            var progress = new Progress<Progress>(p => { XboxProgress = p; XboxFire(); });
            try
            {
                // The first request asks for signed links; Query() is reused to get fresh links if one expires mid-download.
                string Query() => $"/launcher/xbox/build?game={Uri.EscapeDataString(g.Key)}" + (Settings.Nightly && NightlyAllowed ? "&channel=nightly" : "");
                var r = await Api.Get(Query());
                if (!r.Ok) throw new LauncherException(r.Message);
                var b = XboxBuild.From(r.Data);
                XboxLatest = b;
                // the packages, one after another (the main one first), each checked; kept until the next build
                // Own folder per version under Downloads\xbox, so a finished download survives a retry and old versions are swept below.
                var folder = Path.Combine(Paths.Downloads, "xbox", b.Version);
                foreach (var old in Directory.Exists(Path.GetDirectoryName(folder)) ? Directory.GetDirectories(Path.GetDirectoryName(folder)) : new string[0])
                    if (!string.Equals(old, folder, StringComparison.OrdinalIgnoreCase)) try { Directory.Delete(old, true); } catch (Exception) { }
                var files = new List<string>();
                long before = 0, all = b.Size;
                foreach (var f in b.Files)
                {
                    var offset = before;
                    // Re-scale each file's progress into one bar across all files (verify steps keep their own label).
                    var each = new Progress<Progress>(p => ((IProgress<Progress>)progress).Report(new Progress
                    {
                        Stage = p.Stage == "verify" ? "verify" : "download", Done = offset + p.Done * f.Size / Math.Max(1, p.Total), Total = all, BytesPerSecond = p.BytesPerSecond,
                    }));
                    var bi = new BuildInfo { Version = b.Version, File = f.Name, Url = f.Url, Sha256 = f.Sha256, Size = f.Size };
                    files.Add(await PcGames.Download(bi, async () =>
                    {
                        var rr = await Api.Get(Query() + "&version=" + Uri.EscapeDataString(b.Version));
                        if (rr.Error == "not_tester" || rr.Error == "not_member") throw new LauncherException("Your tester access has ended, so the download stopped.");
                        var nb = rr.Ok ? XboxBuild.From(rr.Data) : null;
                        var nf = nb?.Files.FirstOrDefault(z => z.Name == f.Name);
                        return nf == null ? null : new BuildInfo { Version = b.Version, File = nf.Name, Url = nf.Url, Sha256 = nf.Sha256, Size = nf.Size };
                    }, each, ct, folder));
                    before += f.Size;
                }
                // to the console
                using (var p = Portal())
                {
                    await p.Install(files, progress, ct);
                    XboxInstalled = await p.Find(x.Identity);
                }
                if (XboxInstalled == null) throw new LauncherException("The Xbox said it was done, but the game isn't in its list of apps. Look in Dev Home.");
                Toast($"{g.Name} {XboxInstalled.Version} is on your Xbox. First time? In Dev Home, set its App type to Game.");
                if (Settings.Notifications) Noted?.Invoke($"{g.Name} is on your Xbox", $"Version {XboxInstalled.Version}. Start it from Dev Home or from here.");
                Sound.Play("done");
                Log.Write($"xbox: installed {g.Key} {XboxInstalled.Version}");
                return true;
            }
            catch (OperationCanceledException) { XboxProblem = null; Toast("Stopped. Press Install on Xbox again to carry on where it stopped."); return false; }
            catch (LauncherException e) { XboxProblem = e.Message; Toast(e.Message); return false; }
            catch (Exception e) { Log.Error("xbox install", e); XboxProblem = "Something went wrong: " + e.Message; Toast(XboxProblem); return false; }
            finally
            {
                XboxJob?.Dispose();
                XboxJob = null;
                XboxProgress = null;
                XboxFire();
            }
        }

        /// <summary>Cancels the Xbox install in progress.</summary>
        public void StopXbox() => XboxJob?.Cancel();

        /// <summary>Starts the installed game on the console.</summary>
        public async Task<bool> StartOnXbox(Game g)
        {
            if (g.Entry.Xbox == null || !XboxSetUp) return false;
            try
            {
                using (var p = Portal())
                {
                    var app = await p.Find(g.Entry.Xbox.Identity) ?? throw new LauncherException($"{g.Name} isn't on the Xbox yet.");
                    await p.Launch(app);
                    XboxInstalled = app;
                }
                Toast($"{g.Name} is starting on your Xbox.");
                return true;
            }
            catch (LauncherException e) { Toast(e.Message); return false; }
            catch (Exception e) { Log.Error("xbox start", e); Toast("Couldn't start it: " + e.Message); return false; }
            finally { XboxFire(); }
        }
    }
}
