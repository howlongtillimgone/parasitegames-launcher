// The notification inbox (1.6): every alert, new build, finished download, launcher update and news post in one list,
// behind the bell in the top bar, with unread counts. Pop-ups (tray notes and alerts) go through Notify/Alert, which
// always record here and only pop up when the player's switches allow it and it isn't their quiet hours.
// Kept in inbox.json in the launcher's data folder: the last 100 items, and which news posts have been seen.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ParasiteGames.Launcher.Core
{
    public class InboxItem
    {
        public string Id, Kind, Title, Text, Page;   // Kind: alert, build, news, launcher, xbox. Page: where a click goes (MainWindow.OpenTarget)
        public DateTime At;
        public bool Read;
    }

    public partial class LauncherState
    {
        public const int InboxMax = 100;
        public readonly List<InboxItem> Inbox = new List<InboxItem>();
        readonly HashSet<string> inboxNewsSeen = new HashSet<string>();
        bool inboxPrimed, inboxLoaded;

        /// <summary>The inbox changed (a new item, or read/cleared): the bell's count and the inbox page follow.</summary>
        public event Action InboxChanged;

        static string InboxFile => Path.Combine(Paths.Data, "inbox.json");

        public int UnreadInbox { get { LoadInbox(); return Inbox.Count(i => !i.Read); } }

        /// <summary>The inbox, newest first (loaded from disk the first time).</summary>
        public List<InboxItem> InboxItems { get { LoadInbox(); return Inbox; } }

        /// <summary>Quiet hours: between QuietFrom and QuietTo (local time, crossing midnight if From is later), nothing pops up.</summary>
        public bool QuietNow
        {
            get
            {
                if (!Settings.QuietHours || Settings.QuietFrom == Settings.QuietTo) return false;
                var h = Clock().Hour;
                return Settings.QuietFrom < Settings.QuietTo ? h >= Settings.QuietFrom && h < Settings.QuietTo
                                                             : h >= Settings.QuietFrom || h < Settings.QuietTo;
            }
        }

        void LoadInbox()
        {
            if (inboxLoaded) return;
            inboxLoaded = true;
            try
            {
                if (!File.Exists(InboxFile)) return;
                var d = Json.Parse(File.ReadAllText(InboxFile));
                if (d == null) return;
                foreach (var i in d.Arr("items"))
                    Inbox.Add(new InboxItem
                    {
                        Id = i.Str("id"), Kind = i.Str("kind"), Title = i.Str("title"), Text = i.Str("text"), Page = i.Str("page"),
                        At = DateTimeOffset.FromUnixTimeSeconds(i.Long("at")).LocalDateTime, Read = i.Bool("read"),
                    });
                if (d.Get("seen_news") is System.Collections.IEnumerable seen && !(d.Get("seen_news") is string))
                    foreach (var x in seen) if (x is string s) inboxNewsSeen.Add(s);
                inboxPrimed = d.Bool("primed");
            }
            catch (Exception e) { Log.Error("inbox", e); }
        }

        void SaveInbox()
        {
            if (SelfTest && Environment.GetEnvironmentVariable("PG_LAUNCHER_DATA") == null) return;
            try
            {
                Directory.CreateDirectory(Paths.Data);
                File.WriteAllText(InboxFile, Json.Write(new Dictionary<string, object>
                {
                    ["primed"] = inboxPrimed,
                    ["seen_news"] = inboxNewsSeen.Take(400).ToList(),
                    ["items"] = Inbox.Select(i => new Dictionary<string, object>
                    {
                        ["id"] = i.Id, ["kind"] = i.Kind, ["title"] = i.Title, ["text"] = i.Text, ["page"] = i.Page,
                        ["at"] = new DateTimeOffset(i.At).ToUnixTimeSeconds(), ["read"] = i.Read,
                    }).ToList(),
                }));
            }
            catch (Exception e) { Log.Error("inbox save", e); }
        }

        /// <summary>Adds an item (newest first). The same id twice is kept once.</summary>
        public void AddInbox(string kind, string title, string text, string page, string id = null)
        {
            LoadInbox();
            id = id ?? kind + ":" + title;
            if (Inbox.Any(i => i.Id == id)) return;
            Inbox.Insert(0, new InboxItem { Id = id, Kind = kind, Title = title, Text = text, Page = page, At = Clock() });
            while (Inbox.Count > InboxMax) Inbox.RemoveAt(Inbox.Count - 1);
            SaveInbox();
            InboxChanged?.Invoke();
        }

        /// <summary>A note about a build or download: always in the inbox; a tray note too when Build notes is on and it isn't quiet hours.</summary>
        public void Notify(string title, string text, string page, string kind = "build")
        {
            AddInbox(kind, title, text, page);
            if (Settings.Notifications && !QuietNow) Noted?.Invoke(title, text);
        }

        /// <summary>News posts the launcher hasn't seen go in the inbox (the very first look only learns what's there).</summary>
        void NewsToInbox()
        {
            LoadInbox();
            var fresh = News.Where(n => n.Id != null && !inboxNewsSeen.Contains(n.Id)).ToList();
            foreach (var n in fresh) inboxNewsSeen.Add(n.Id);
            if (inboxPrimed)
                foreach (var n in fresh.OrderBy(n => n.Date))
                    AddInbox("news", NewsTitle(n), n.Kind == "build" ? "A new test build: the notes are in the news." : null, "news:" + n.Id, "news:" + n.Id);
            inboxPrimed = true;
            SaveInbox();
        }

        static string NewsTitle(NewsItem n)
        {
            var t = (n.Title ?? "").Trim();
            if (t.Length == 0) t = (n.Body ?? "").Split('\n').FirstOrDefault()?.Trim() ?? "News";
            t = System.Text.RegularExpressions.Regex.Replace(t, @"[*_`#>]|<a?:\w+:\d+>", "").Trim();
            return t.Length > 90 ? t.Substring(0, 90) + "…" : t;
        }

        public void MarkInboxRead(InboxItem i = null)
        {
            LoadInbox();
            foreach (var x in i != null ? new[] { i } : Inbox.ToArray()) x.Read = true;
            SaveInbox();
            InboxChanged?.Invoke();
        }

        public void ClearInbox()
        {
            Inbox.Clear();
            SaveInbox();
            InboxChanged?.Invoke();
        }
    }
}
