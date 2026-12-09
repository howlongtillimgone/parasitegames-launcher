using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

// SignIn.cs: "Sign in with Discord". See the README's "How sign-in and the tester check work". This file is the launcher's
// half: PKCE-style verifier/challenge, a one-shot web listener on 127.0.0.1, and the swap of the one-time code for a session.

namespace ParasiteGames.Launcher.Core
{
    /// <summary>
    /// Discord sign-in, the desktop-app way (RFC 8252): the launcher makes a secret "verifier", listens on 127.0.0.1 for the
    /// browser to come back, and sends only the verifier's SHA-256 out. The bot does the Discord part with its own secret and
    /// sends the browser back here with a one-time code; only this launcher can swap that code, because only it knows the
    /// verifier. Nothing secret is built into the launcher.
    /// </summary>
    public static class SignIn
    {
        /// <summary>The outcome of a sign-in: either a Token, or an Error code plus a Message fit to show the player.</summary>
        public class Result
        {
            /// <summary>The launcher session token (set only on success). Treat as a secret.</summary>
            public string Token;
            /// <summary>A short code: cancelled, timeout, discord, expired, offline and so on. Null on success.</summary>
            public string Error;     // cancelled, discord, expired, timeout, offline...
            /// <summary>Friendly text for the UI.</summary>
            public string Message;
        }

        /// <summary>Base64url without padding (RFC 4648 section 5), the form PKCE and URLs need.</summary>
        public static string B64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        /// <summary>Random bytes from the OS's cryptographic generator, base64url-encoded. Used for the verifier and the state.</summary>
        public static string RandomB64(int bytes)
        {
            var b = new byte[bytes];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(b);
            return B64Url(b);
        }

        /// <summary>The PKCE challenge: base64url(SHA-256(verifier)). Only this is sent out; the verifier stays on this PC
        /// until the final swap, so someone who catches the browser's redirect can't finish the sign-in.</summary>
        public static string Challenge(string verifier)
        {
            using (var sha = SHA256.Create()) return B64Url(sha.ComputeHash(Encoding.ASCII.GetBytes(verifier)));
        }

        /// <summary>Runs the whole sign-in: opens the browser, waits for it to come back, swaps the code for a session.
        /// Never throws for ordinary failures; they come back in <see cref="Result.Error"/>.</summary>
        /// <param name="api">The bot's API client.</param>
        /// <param name="open">opens the sign-in page (the default browser; the self-test follows it itself)</param>
        /// <param name="ct">Cancels the wait (the player pressed Cancel).</param>
        /// <param name="wait">How long to wait for the browser to return (default 10 minutes).</param>
        public static async Task<Result> Discord(Api api, Action<string> open, CancellationToken ct, TimeSpan? wait = null)
        {
            var verifier = RandomB64(32);   // secret, never leaves this PC until the final swap
            var state = RandomB64(16);      // echoed back by the bot: proves the return belongs to this sign-in (CSRF guard)
            // Loopback only (never reachable from the network), port 0 = any free port.
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                var port = ((IPEndPoint)listener.LocalEndpoint).Port;
                var url = $"{api.Base}/launcher/login?challenge={Challenge(verifier)}&port={port}&state={state}";
                Log.Write($"sign-in: waiting on 127.0.0.1:{port}");
                open(url);
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    timeout.CancelAfter(wait ?? TimeSpan.FromMinutes(10));
                    // AcceptTcpClientAsync can't take a token, so cancelling or timing out stops the listener,
                    // which makes the pending accept throw (caught below).
                    using (timeout.Token.Register(() => { try { listener.Stop(); } catch (Exception) { } }))
                    {
                        while (true)
                        {
                            TcpClient client;
                            try { client = await listener.AcceptTcpClientAsync().ConfigureAwait(false); }
                            catch (Exception) when (timeout.IsCancellationRequested)
                            {
                                return new Result { Error = ct.IsCancellationRequested ? "cancelled" : "timeout", Message = "Sign-in stopped." };
                            }
                            var q = await HandleOne(client, state).ConfigureAwait(false);
                            if (q == null) continue;   // something else knocked (a favicon, another tab): keep waiting
                            if (q.TryGetValue("error", out var e))
                                return new Result { Error = e, Message = e == "cancelled" ? "Sign-in was cancelled." : "Discord didn't let ParasiteGames check your account. Try again in a minute." };
                            if (!q.TryGetValue("code", out var code))
                                return new Result { Error = "bad_reply", Message = "That sign-in didn't work. Try again." };
                            // The swap: the one-time code plus the verifier. The bot hashes the verifier and compares it
                            // with the challenge it was given at the start, so a stolen code alone is useless.
                            var r = await api.Post("/launcher/token", new Dictionary<string, object>
                            {
                                ["code"] = code, ["verifier"] = verifier, ["device"] = "Windows launcher " + App.Version,
                            }, ct).ConfigureAwait(false);
                            if (r.Ok && r.Data.Str("token") is string tok) return new Result { Token = tok };
                            return new Result { Error = r.Error, Message = r.Message };
                        }
                    }
                }
            }
            finally
            {
                try { listener.Stop(); } catch (Exception) { }
            }
        }

        /// <summary>Reads one HTTP request; answers it with a small page. Returns the query of our /discord return, or null.
        /// Only a GET /discord?... whose "state" matches counts; anything else gets a 404 page and null.</summary>
        /// <param name="state">The random state this sign-in started with.</param>
        static async Task<Dictionary<string, string>> HandleOne(TcpClient client, string state)
        {
            using (client)
            {
                try
                {
                    client.ReceiveTimeout = 5000;
                    var stream = client.GetStream();
                    var buf = new byte[8192];
                    var sb = new StringBuilder();
                    // Read until the blank line that ends the HTTP headers (capped at 16 KB so a rogue local program can't flood us).
                    // ReceiveTimeout doesn't apply to async reads, hence the Task.Delay race.
                    while (!sb.ToString().Contains("\r\n\r\n") && sb.Length < 16384)
                    {
                        var readTask = stream.ReadAsync(buf, 0, buf.Length);
                        if (await Task.WhenAny(readTask, Task.Delay(5000)).ConfigureAwait(false) != readTask) return null;
                        var n = await readTask.ConfigureAwait(false);
                        if (n <= 0) break;
                        sb.Append(Encoding.ASCII.GetString(buf, 0, n));
                    }
                    var first = sb.ToString().Split(new[] { "\r\n" }, StringSplitOptions.None)[0];   // GET /discord?code=..&state=.. HTTP/1.1
                    var parts = first.Split(' ');
                    Dictionary<string, string> q = null;
                    if (parts.Length >= 2 && parts[0] == "GET" && parts[1].StartsWith("/discord?"))
                    {
                        q = ParseQuery(parts[1].Substring(parts[1].IndexOf('?') + 1));
                        if (!q.TryGetValue("state", out var st) || st != state) q = null;   // not the sign-in we started
                    }
                    // The page is plain inline HTML with fixed text: nothing from the query is echoed into it (no injection).
                    var ok = q != null && q.ContainsKey("code");
                    var title = q == null ? "Nothing to do here" : ok ? "Signed in" : "Not signed in";
                    var body = q == null ? "This page belongs to the ParasiteGames launcher."
                        : ok ? "You're signed in to the ParasiteGames launcher. You can close this tab."
                        : "Sign-in was stopped. You can close this tab and try again from the launcher.";
                    var html = $"<!doctype html><meta charset=utf-8><title>{title}</title><style>body{{background:#0d0b0b;color:#d9d4cf;" +
                               "font:16px/1.5 'Segoe UI',sans-serif;display:grid;place-items:center;min-height:100vh;margin:0}main{background:#171313;" +
                               $"border:1px solid #2a2222;border-top:4px solid {(ok ? "#3aa55d" : "#ba1c18")};border-radius:10px;padding:30px 36px;max-width:440px}}" +
                               $"h1{{color:#f2ede8;font-size:22px;margin:0 0 10px}}</style><main><h1>{title}</h1><p>{body}</p></main>";
                    var bytes = Encoding.UTF8.GetBytes(html);
                    var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {(q == null ? "404 Not Found" : "200 OK")}\r\nContent-Type: text/html; charset=utf-8\r\n" +
                                                       $"Content-Length: {bytes.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(head, 0, head.Length).ConfigureAwait(false);
                    await stream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
                    await stream.FlushAsync().ConfigureAwait(false);
                    return q;
                }
                catch (Exception e)
                {
                    Log.Error("sign-in return", e);
                    return null;
                }
            }
        }

        /// <summary>Splits "a=1&amp;b=2" into a dictionary, decoding %xx and "+" as a space. Later duplicates win.</summary>
        public static Dictionary<string, string> ParseQuery(string query)
        {
            var d = new Dictionary<string, string>();
            foreach (var pair in query.Split('&'))
            {
                if (pair.Length == 0) continue;
                var i = pair.IndexOf('=');
                var k = Uri.UnescapeDataString((i < 0 ? pair : pair.Substring(0, i)).Replace('+', ' '));
                var v = i < 0 ? "" : Uri.UnescapeDataString(pair.Substring(i + 1).Replace('+', ' '));
                d[k] = v;
            }
            return d;
        }

        /// <summary>Opens a web address in the default browser.</summary>
        public static void OpenBrowser(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception e) { Log.Error("opening the browser", e); }
        }
    }
}
