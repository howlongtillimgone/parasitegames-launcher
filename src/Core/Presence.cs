// Discord Rich Presence ("Playing ParasiteGames" on the player's profile). This file speaks Discord's local IPC protocol
// directly over a named pipe, so no Discord library is needed. Frame format: 4 bytes opcode + 4 bytes length (both
// little-endian) + UTF-8 JSON. Opcode 0 = handshake, 1 = a command/frame, 2 = close, 3 = ping, 4 = pong.
// Used by the main window to show what the player is doing; it does nothing if the Discord desktop app isn't running.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ParasiteGames.Launcher.Core
{
    /// <summary>
    /// "Playing ParasiteGames" on the member's Discord profile: what they're doing in the launcher (browsing, downloading a
    /// build, playing). Discord's local connection (a named pipe the Discord app opens, discord-ipc-0..9) with the studio's
    /// Discord app id; nothing goes through the internet from here. Quietly does nothing when Discord isn't running.
    /// </summary>
    public sealed class Presence : IDisposable
    {
        /// <summary>The Discord application id (public; it only names the activity's app).</summary>
        public const string AppId = "1557149536147869696";   // the ParasiteGames app (the bot's): Discord shows its name
        NamedPipeClientStream pipe;
        Dictionary<string, object> wanted;   // the activity to show (null: none)
        string shown;                        // the JSON last accepted by Discord, to skip identical updates
        readonly SemaphoreSlim gate = new SemaphoreSlim(1, 1);   // one pipe conversation at a time (Set can be called quickly in a row)
        DateTime nextTry = DateTime.MinValue;   // when Discord was last missing we wait 60 s before trying again, so we don't hammer the pipes
        bool disposed;

        /// <summary>Shows an activity (or clears it with null). Sends only when it changed; reconnects when Discord comes back.</summary>
        /// <param name="details">The first line (null clears the activity).</param>
        /// <param name="state">The second line.</param>
        /// <param name="since">Shows an "elapsed" timer from this time.</param>
        /// <param name="image">The name of an image uploaded to the Discord app's assets, with imageText as its hover text.</param>
        /// <param name="button">An optional link button (Discord allows 31 characters in its label) pointing at buttonUrl.</param>
        public async void Set(string details, string state, DateTime? since = null, string image = null, string imageText = null, string button = null, string buttonUrl = null)
        {
            // async void because callers (UI code) just fire and forget; Push catches its own errors.
            if (details == null) { wanted = null; await Push(); return; }
            var activity = new Dictionary<string, object> { ["details"] = Cut(details), ["instance"] = false };
            if (state != null) activity["state"] = Cut(state);
            if (since != null) activity["timestamps"] = new Dictionary<string, object> { ["start"] = new DateTimeOffset(since.Value).ToUnixTimeSeconds() };
            var assets = new Dictionary<string, object>();
            if (image != null) { assets["large_image"] = image; assets["large_text"] = Cut(imageText ?? "ParasiteGames"); }
            if (assets.Count > 0) activity["assets"] = assets;
            if (button != null && buttonUrl != null) activity["buttons"] = new object[] { new Dictionary<string, object> { ["label"] = Cut(button, 31), ["url"] = buttonUrl } };
            wanted = activity;
            await Push();
        }

        // Discord wants every text field between 2 and 128 characters: cut long text, pad one-character text.
        static string Cut(string s, int n = 120) => s.Length > n ? s.Substring(0, n) : s.Length < 2 ? s + "  " : s;

        async Task Push()
        {
            if (disposed) return;
            var json = wanted == null ? "null" : Json.Write(wanted);
            if (json == shown && pipe != null && pipe.IsConnected) return;   // nothing new to say
            await gate.WaitAsync();
            try
            {
                if (!await Connect()) return;   // Discord isn't running (or isn't ready): try again on a later update
                // SET_ACTIVITY with our process id: Discord clears the activity by itself when that process ends.
                // A null "activity" clears it right away.
                var payload = new Dictionary<string, object>
                {
                    ["cmd"] = "SET_ACTIVITY", ["nonce"] = Guid.NewGuid().ToString(),
                    ["args"] = new Dictionary<string, object> { ["pid"] = Process.GetCurrentProcess().Id, ["activity"] = wanted },
                };
                await Send(1, Json.Write(payload));
                await Read();   // Discord's answer (an error just means it ignored the update)
                shown = json;
            }
            catch (Exception e)
            {
                // A broken pipe (Discord closed) lands here: drop the connection so the next update reconnects.
                Log.Write($"discord status: {e.GetType().Name}: {e.Message}");
                Close();
            }
            finally { gate.Release(); }
        }

        // Opens the pipe and does the handshake. Discord can be listening on discord-ipc-0..9 (more than one Discord
        // client can be running, each takes the next free number), so the first one that answers READY is used.
        async Task<bool> Connect()
        {
            if (pipe != null && pipe.IsConnected) return true;
            if (DateTime.Now < nextTry) return false;
            nextTry = DateTime.Now.AddSeconds(60);
            for (var i = 0; i < 10; i++)
            {
                var p = new NamedPipeClientStream(".", $"discord-ipc-{i}", PipeDirection.InOut, PipeOptions.Asynchronous);
                try
                {
                    await Task.Run(() => p.Connect(300));   // Connect is blocking; run it off the UI thread, 300 ms per pipe
                    pipe = p;
                    await Send(0, Json.Write(new Dictionary<string, object> { ["v"] = 1, ["client_id"] = AppId }));
                    var ready = await Read();
                    if (ready == null || !ready.Contains("READY")) { Close(); return false; }
                    Log.Write("discord status: connected");
                    return true;
                }
                catch (Exception) { p.Dispose(); pipe = null; }
            }
            return false;
        }

        // Writes one frame: opcode, length, then the JSON body (see the header comment).
        async Task Send(int op, string json)
        {
            var body = Encoding.UTF8.GetBytes(json);
            var frame = new byte[8 + body.Length];
            BitConverter.GetBytes(op).CopyTo(frame, 0);
            BitConverter.GetBytes(body.Length).CopyTo(frame, 4);
            body.CopyTo(frame, 8);
            await pipe.WriteAsync(frame, 0, frame.Length);
            await pipe.FlushAsync();
        }

        // Reads one frame and returns its JSON text. Null on a short or oversized frame (over 1 MB is not a real Discord reply).
        async Task<string> Read()
        {
            var head = new byte[8];
            if (await ReadExactly(head, 8) < 8) return null;
            var len = BitConverter.ToInt32(head, 4);
            if (len <= 0 || len > 1 << 20) return null;
            var body = new byte[len];
            return await ReadExactly(body, len) < len ? null : Encoding.UTF8.GetString(body);
        }

        // Pipes can deliver a frame in pieces, so loop until n bytes arrive. A 5 s timeout stops a silent Discord from hanging the launcher.
        async Task<int> ReadExactly(byte[] buf, int n)
        {
            var got = 0;
            using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
                while (got < n)
                {
                    var r = await pipe.ReadAsync(buf, got, n - got, cts.Token);
                    if (r <= 0) break;
                    got += r;
                }
            return got;
        }

        // Forgets the connection and what was shown, so the next Push reconnects and resends.
        void Close()
        {
            try { pipe?.Dispose(); } catch (Exception) { }
            pipe = null;
            shown = null;
        }

        /// <summary>Closes the pipe; Discord then drops the activity.</summary>
        public void Dispose()
        {
            disposed = true;
            Close();
        }
    }
}
