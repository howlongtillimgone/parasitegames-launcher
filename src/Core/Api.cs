// The launcher's connection to the ParasiteGames bot (launcher_api.py), plus one helper for public JSON such as Roblox's.
// The launcher holds no secrets of its own: the only credential it ever sends is the player's own session token.
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ParasiteGames.Launcher.Core
{
    /// <summary>What the bot answered: the HTTP status and its JSON body. Callers check Ok, Offline and Error instead of catching exceptions.</summary>
    public class ApiResult
    {
        public int Status;                          // 0: couldn't reach the bot at all
        /// <summary>The JSON object in the reply, or null when there was none (or it wasn't valid JSON).</summary>
        public Dictionary<string, object> Data;
        /// <summary>A 2xx answer with a JSON body.</summary>
        public bool Ok => Status >= 200 && Status < 300 && Data != null;
        /// <summary>The bot couldn't be reached, or a proxy in front of it reported it down (502/503/504). Not the same as "no".</summary>
        public bool Offline => Status == 0 || Status == 502 || Status == 503 || Status == 504;
        /// <summary>The bot's short error code (for example "not_tester"), or "offline" / "http_NNN" when it gave none.</summary>
        public string Error => Data.Str("error") ?? (Status == 0 ? "offline" : "http_" + Status);
        /// <summary>A sentence safe to show the player: the bot's own message, or a generic one.</summary>
        public string Message => Data.Str("message") ?? (Status == 0 ? "Can't reach ParasiteGames right now." : $"Something went wrong ({Status}).");
    }

    /// <summary>Talks to the bot's launcher API (launcher_api.py). The session token goes in the Authorization header only.</summary>
    public class Api
    {
        /// <summary>The bot's address without a trailing slash.</summary>
        public readonly string Base;
        /// <summary>The launcher session token (the player's login), sent as a Bearer header. Empty when signed out.</summary>
        public string Token;
        /// <summary>One shared HttpClient for the whole launcher (also used for downloads and pictures), as Microsoft recommends.</summary>
        public static readonly HttpClient Http;
        /// <summary>Sent on every request so the bot (and Roblox) can see which launcher version is asking.</summary>
        public static string UserAgent => "ParasiteGamesLauncher/" + App.Version;

        static Api()
        {
            // .NET Framework 4.7.2 doesn't turn TLS 1.2 on by itself everywhere, and the bot's HTTPS needs it.
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            Http = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate })
            { Timeout = TimeSpan.FromSeconds(25) };
            Http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
            Slow = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
            Slow.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        }

        /// <param name="baseUrl">The bot's address, for example https://launcher.parasitegames.studio.</param>
        /// <param name="token">The session token, or null when signed out.</param>
        public Api(string baseUrl, string token)
        {
            Base = baseUrl.TrimEnd('/');
            Token = token;
        }

        /// <summary>GET a path on the bot, for example "/launcher/news".</summary>
        public Task<ApiResult> Get(string path, CancellationToken ct = default) => Send(HttpMethod.Get, path, null, ct);
        /// <summary>A second client for big uploads (a bug report with pictures): 3 minutes instead of 25 seconds.</summary>
        static readonly HttpClient Slow;

        /// <summary>POST a big JSON body (a bug report with pictures), with a longer timeout than the rest.</summary>
        public Task<ApiResult> PostLong(string path, object body) => Send(HttpMethod.Post, path, body, default, Slow);

        /// <summary>POST a JSON body (an empty object when none is given) to a path on the bot.</summary>
        public Task<ApiResult> Post(string path, object body = null, CancellationToken ct = default) => Send(HttpMethod.Post, path, body ?? new Dictionary<string, object>(), ct);

        // The one place requests are made. It never throws: a network failure becomes Status 0 so the UI can say "offline".
        async Task<ApiResult> Send(HttpMethod method, string path, object body, CancellationToken ct, HttpClient client = null)
        {
            var req = new HttpRequestMessage(method, Base + path);
            // The token goes in the Authorization header only, never in the URL, so it can't end up in logs or history.
            if (!string.IsNullOrEmpty(Token)) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
            if (body != null) req.Content = new StringContent(Json.Write(body), Encoding.UTF8, "application/json");
            try
            {
                using (var r = await (client ?? Http).SendAsync(req, ct).ConfigureAwait(false))
                {
                    var text = await r.Content.ReadAsStringAsync().ConfigureAwait(false);
                    var res = new ApiResult { Status = (int)r.StatusCode, Data = Json.Parse(text) };
                    // Only the path is logged (the query string is cut off), in case it carries a code or id.
                    if (!res.Ok) Log.Write($"api {method} {path.Split('?')[0]} -> {res.Status} {res.Data.Str("error")}");
                    return res;
                }
            }
            // A cancel the caller asked for is rethrown (so it can stop quietly); anything else, including a timeout, means offline.
            catch (Exception e) when (!(e is OperationCanceledException) || !ct.IsCancellationRequested)
            {
                Log.Write($"api {method} {path.Split('?')[0]} -> offline ({e.GetType().Name}: {e.Message})");
                return new ApiResult { Status = 0 };
            }
        }

        /// <summary>A plain GET of public JSON (Roblox's APIs). Null when it fails.</summary>
        public static async Task<object> GetPublicJson(string url, CancellationToken ct = default)
        {
            try
            {
                using (var r = await Http.GetAsync(url, ct).ConfigureAwait(false))
                {
                    if (!r.IsSuccessStatusCode) { Log.Write($"GET {new Uri(url).Host}{new Uri(url).AbsolutePath} -> {(int)r.StatusCode}"); return null; }
                    return Json.ParseAny(await r.Content.ReadAsStringAsync().ConfigureAwait(false));
                }
            }
            catch (Exception e) { Log.Write($"GET {url.Split('?')[0]} failed: {e.GetType().Name}"); return null; }
        }
    }
}
