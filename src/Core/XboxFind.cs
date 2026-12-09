// Finding an Xbox in Developer Mode on the home network, and checking a connection step by step (1.7).
//
// Finding: Device Portal answers on port 11443. Two ways, at once:
//   - asking the network (mDNS, the way printers and TVs are found) for Windows Device Portal ("_wdp._tcp"): anything
//     that answers is a candidate;
//   - knocking on port 11443 of every address on this PC's own home networks (each /24, at most a few hundred
//     addresses, a third of a second each, many at a time).
// A candidate counts when https://ADDRESS:11443/api/os/info answers like Device Portal does without a password (401
// asking for one, or 200). Nothing is sent anywhere else, and no password is tried during the search.
//
// Checking: reach the address, find Device Portal there, the certificate (the same one as before, if known), the user
// name and password, and the list of apps; each step says what to do when it fails.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ParasiteGames.Launcher.Core
{
    /// <summary>An Xbox that answered the search: its Device Portal address, and how it was found.</summary>
    public class XboxFound
    {
        public string Address, Via;
    }

    /// <summary>One step of the connection check, with what to do if it failed.</summary>
    public class XboxCheckStep
    {
        public string Name, Text;
        public bool Ok;
    }

    public static class XboxFinder
    {
        const int Port = 11443;

        /// <summary>More addresses the search always tries (the self-test's pretend Xbox).</summary>
        public static List<string> TestAddresses = new List<string>();
        /// <summary>Off in the self-test: it never asks or knocks on the real network, only tries <see cref="TestAddresses"/>.</summary>
        public static bool SearchNetwork = true;

        /// <summary>Looks for Xboxes in Developer Mode: mDNS and a quick knock on 11443 across this PC's home networks.
        /// extra: more addresses to try as they are (the self-test's pretend Xbox). Takes about 5 seconds.</summary>
        public static async Task<List<XboxFound>> Look(IEnumerable<string> extra = null, CancellationToken ct = default)
        {
            var candidates = new Dictionary<string, string>();   // address -> how it was found
            var mdns = SearchNetwork ? Mdns(ct) : Task.FromResult(new List<string>());
            var scan = SearchNetwork ? Scan(ct) : Task.FromResult(new List<string>());
            foreach (var a in await mdns) candidates[a] = "the network";
            foreach (var a in await scan) if (!candidates.ContainsKey(a)) candidates[a] = "a search";
            foreach (var a in extra ?? Enumerable.Empty<string>()) candidates[a] = "the address given";
            // keep the ones where Device Portal really answers
            var checks = candidates.Select(async kv => (kv, await IsDevicePortal(kv.Key, ct))).ToList();
            var found = new List<XboxFound>();
            foreach (var c in checks)
            {
                var (kv, yes) = await c;
                if (yes) found.Add(new XboxFound { Address = kv.Key, Via = kv.Value });
            }
            Log.Write($"xbox search: {candidates.Count} candidates, {found.Count} Device Portal");
            return found.OrderBy(f => f.Address).ToList();
        }

        /// <summary>Does Device Portal answer at this address (401 asking for a password, or 200)? Any certificate is
        /// accepted here: no password is sent, and the real connection pins the certificate.</summary>
        public static async Task<bool> IsDevicePortal(string address, CancellationToken ct = default)
        {
            try
            {
                using (var h = new HttpClientHandler { ServerCertificateCustomValidationCallback = (m, c, ch, e) => true })
                using (var http = new HttpClient(h) { Timeout = TimeSpan.FromSeconds(4) })
                using (var r = await http.GetAsync(XboxPortal.Address(address) + "/api/os/info", ct))
                    return r.StatusCode == HttpStatusCode.Unauthorized || r.StatusCode == HttpStatusCode.OK;
            }
            catch (Exception) { return false; }
        }

        /// <summary>Asks the network for Windows Device Portal (mDNS, "_wdp._tcp.local"). Returns the addresses that answered.</summary>
        static async Task<List<string>> Mdns(CancellationToken ct)
        {
            var found = new HashSet<string>();
            try
            {
                using (var udp = new UdpClient(new IPEndPoint(IPAddress.Any, 0)))
                {
                    var q = Query("_wdp._tcp.local");
                    await udp.SendAsync(q, q.Length, new IPEndPoint(IPAddress.Parse("224.0.0.251"), 5353));
                    var until = DateTime.UtcNow.AddSeconds(2.5);
                    while (DateTime.UtcNow < until && !ct.IsCancellationRequested)
                    {
                        var wait = Task.Delay(until - DateTime.UtcNow, ct);
                        var got = udp.ReceiveAsync();
                        if (await Task.WhenAny(got, wait) != got) break;
                        var res = await got;
                        if (Encoding.ASCII.GetString(res.Buffer).Contains("_wdp")) found.Add(res.RemoteEndPoint.Address.ToString());
                    }
                }
            }
            catch (Exception e) { Log.Write("xbox mdns: " + e.GetType().Name); }
            return found.ToList();
        }

        /// <summary>An mDNS question for PTR records of a name, asking for a reply straight back to us (the QU bit).</summary>
        public static byte[] Query(string name)
        {
            var b = new List<byte> { 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0 };   // id 0, flags 0, one question
            foreach (var label in name.Split('.'))
            {
                b.Add((byte)label.Length);
                b.AddRange(Encoding.ASCII.GetBytes(label));
            }
            b.AddRange(new byte[] { 0, 0, 12, 0x80, 1 });   // end of name, type PTR (12), class IN (1) with the unicast-response bit
            return b.ToArray();
        }

        /// <summary>This PC's home networks' addresses (each IPv4 /24 it's on, not counting itself).</summary>
        public static List<IPAddress> Neighbours()
        {
            var list = new List<IPAddress>();
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var ua in nic.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    var b = ua.Address.GetAddressBytes();
                    // home networks only (10/8, 172.16/12, 192.168/16): never knock across the internet
                    var home = b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168);
                    if (!home) continue;
                    for (var i = 1; i < 255; i++)
                        if (i != b[3]) list.Add(new IPAddress(new byte[] { b[0], b[1], b[2], (byte)i }));
                }
            }
            return list.Distinct().Take(1024).ToList();
        }

        /// <summary>Knocks on port 11443 of every neighbour (a third of a second each, 64 at a time).</summary>
        static async Task<List<string>> Scan(CancellationToken ct)
        {
            var open = new List<string>();
            var gate = new SemaphoreSlim(64);
            var tasks = Neighbours().Select(async ip =>
            {
                await gate.WaitAsync(ct);
                try
                {
                    using (var c = new TcpClient())
                    {
                        var connect = c.ConnectAsync(ip, Port);
                        if (await Task.WhenAny(connect, Task.Delay(350, ct)) == connect && c.Connected)
                            lock (open) open.Add(ip.ToString());
                    }
                }
                catch (Exception) { }
                finally { gate.Release(); }
            }).ToList();
            try { await Task.WhenAll(tasks); } catch (Exception) { }
            return open;
        }

        /// <summary>Checks a connection step by step and says plainly what to do at the first step that fails.</summary>
        public static async Task<List<XboxCheckStep>> Check(string address, string user, string password, string pinned, CancellationToken ct = default)
        {
            var steps = new List<XboxCheckStep>();
            bool Add(string name, bool ok, string text) { steps.Add(new XboxCheckStep { Name = name, Ok = ok, Text = text }); return ok; }
            var url = new Uri(XboxPortal.Address(address));
            // 1. something answers at that address and port
            var reach = false;
            try
            {
                using (var c = new TcpClient())
                {
                    var connect = c.ConnectAsync(url.Host, url.Port);
                    reach = await Task.WhenAny(connect, Task.Delay(3000, ct)) == connect && c.Connected;
                }
            }
            catch (Exception) { }
            if (!Add("Reach the Xbox", reach, reach ? $"Something answers at {url.Host}." :
                     $"Nothing answers at {url.Host}. Is the Xbox on (not asleep), with Dev Home open, and on the same network as this PC? Dev Home shows its address under Remote Access."))
                return steps;
            // 2. it's Device Portal
            var portal = await IsDevicePortal(address, ct);
            if (!Add("Device Portal", portal, portal ? "Device Portal is on." :
                     "Something answers there, but not Device Portal. In Dev Home, open Remote Access Settings and turn on Enable Xbox Device Portal."))
                return steps;
            // 3-5. the certificate, the password, the apps
            using (var p = new XboxPortal(address, user ?? "", password ?? "", pinned))
            {
                try
                {
                    var info = await p.Hello(ct);
                    Add("Certificate", true, pinned == null ? "Its certificate is remembered from now on." : "The same certificate as before.");
                    Add("Sign in", true, $"Signed in{(info.Str("ComputerName") is string n ? " to " + n : "")}.");
                }
                catch (LauncherException e)
                {
                    if (e.Message.Contains("certificate")) { Add("Certificate", false, e.Message); return steps; }
                    Add("Certificate", true, "");
                    Add("Sign in", false, e.Message.Contains("user name or password") ?
                        "The user name or password is wrong. They're the ones in Dev Home > Remote Access Settings > Set up credentials (not your Microsoft account)." : e.Message);
                    return steps;
                }
                try { await p.Find("ParasiteGames.check", ct); Add("Apps", true, "It lists its apps, so installing will work."); }
                catch (LauncherException e) { Add("Apps", false, e.Message); }
            }
            return steps;
        }
    }
}
