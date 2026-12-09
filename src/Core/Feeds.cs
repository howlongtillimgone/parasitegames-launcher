// The data shapes behind the News and Community pages, built from the bot's JSON (/launcher/news, /launcher/community).
// Dates arrive as Unix seconds (UTC) and are turned into the player's local time here.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace ParasiteGames.Launcher.Core
{
    /// <summary>One item on the News page (or a live drop on the Community page).</summary>
    public class NewsItem
    {
        /// <summary>Game is the news source: "rngquest", "blackthorn", "launcher" or "studio". Kind: update, build, launcher, preview, drop, challenge or announcement.
        /// Body keeps Discord's formatting (the UI renders it).</summary>
        public string Id, Game, Kind, Title, Body, Url, Image, Author;
        /// <summary>Local time.</summary>
        public DateTime Date;

        /// <summary>Reads one item. Null in gives null out (a missing optional object).</summary>
        public static NewsItem From(Dictionary<string, object> d) => d == null ? null : new NewsItem
        {
            Id = d.Str("id"), Game = d.Str("game", "studio"), Kind = d.Str("kind", "announcement"), Title = d.Str("title", ""),
            Body = d.Str("body", ""), Url = d.Str("url"), Image = d.Str("image"), Author = d.Str("author"),
            Date = DateTimeOffset.FromUnixTimeSeconds(d.Long("date")).LocalDateTime,
        };

        /// <summary>The small caps tag on the item's card.</summary>
        public string KindLabel =>
            Kind == "update" ? "UPDATE" : Kind == "build" ? "TEST BUILD" : Kind == "launcher" ? "LAUNCHER" : Kind == "preview" ? "SNEAK PEEK"
            : Kind == "drop" ? "LIVE DROP" : Kind == "challenge" ? "WEEKLY CHALLENGE" : "ANNOUNCEMENT";

        /// <summary>The game's name for the card (Blackthorn's editions share one).</summary>
        public string GameLabel => Game == "rngquest" ? "RNG QUEST" : Game == "blackthorn" || Game == "blackthorn-pc" || Game == "blackthorn-roblox" ? "BLACKTHORN"
            : Game == "launcher" ? "LAUNCHER" : "PARASITEGAMES";

        /// <summary>The card's colour as text: gold for RNG Quest, grey for the studio and launcher, Blackthorn red otherwise.</summary>
        public string Accent => Game == "rngquest" ? "#d4a52c" : Game == "launcher" || Game == "studio" ? "#9c8f88" : "#ba1c18";

        /// <summary>Does this item belong on a game's page?</summary>
        public bool IsAbout(GameEntry g) =>
            Game == g.Key || (g.Key.StartsWith("blackthorn") && Game == "blackthorn") || (g.Key == "rngquest" && Game == "rngquest");
    }

    /// <summary>A Discord scheduled event. End is null when it has none; Live is true while it runs; Interested counts the members who marked it.</summary>
    public class CommunityEvent
    {
        public string Name, About, Where, Url, Image;
        public DateTime Start;
        public DateTime? End;
        public bool Live;
        public long Interested;
    }

    /// <summary>One world-boss spawn in RNG Quest. Duo marks the hours when it needs two players.</summary>
    public class BossTime
    {
        public DateTime At;
        public bool Duo;
    }

    /// <summary>The Community page: the server, its events, RNG Quest's world boss, live drops and the weekly challenge.</summary>
    public class CommunityInfo
    {
        public string Server, Invite, Icon;
        /// <summary>Online is -1 when the bot doesn't know.</summary>
        public long Members, Online;
        public List<CommunityEvent> Events = new List<CommunityEvent>();
        public List<NewsItem> Drops = new List<NewsItem>();
        public NewsItem Challenge;
        /// <summary>The boss is out right now (and until when, and whether it is a duo one).</summary>
        public bool BossOut, BossOutDuo;
        public DateTime? BossOutUntil;
        /// <summary>The coming spawns, as the bot lists them.</summary>
        public List<BossTime> Boss = new List<BossTime>();

        // Unix seconds -> the player's local time zone.
        static DateTime Local(long unix) => DateTimeOffset.FromUnixTimeSeconds(unix).LocalDateTime;

        /// <summary>Reads the bot's /launcher/community reply. Missing parts stay empty.</summary>
        public static CommunityInfo From(Dictionary<string, object> d)
        {
            var c = new CommunityInfo
            {
                Server = d.Str("server", "ParasiteGames"), Invite = d.Str("invite", "https://discord.gg/7FPT94V4gB"), Icon = d.Str("icon"),
                Members = d.Long("members"), Online = d.Long("online", -1), Challenge = NewsItem.From(d.Obj("challenge")),
            };
            foreach (var e in d.Arr("events"))
                c.Events.Add(new CommunityEvent
                {
                    Name = e.Str("name"), About = e.Str("about"), Where = e.Str("where"), Url = e.Str("url"), Image = e.Str("image"),
                    Start = Local(e.Long("start")), End = e.Long("end") > 0 ? Local(e.Long("end")) : (DateTime?)null, Live = e.Bool("live"),
                    Interested = e.Long("interested"),
                });
            foreach (var x in d.Arr("drops")) c.Drops.Add(NewsItem.From(x));
            var boss = d.Obj("boss");
            if (boss != null)
            {
                c.BossOut = boss.Bool("out_now");
                c.BossOutDuo = boss.Bool("out_duo");
                if (boss.Long("out_until") > 0) c.BossOutUntil = Local(boss.Long("out_until"));
                foreach (var b in boss.Arr("coming")) c.Boss.Add(new BossTime { At = Local(b.Long("at")), Duo = b.Bool("duo") });
            }
            return c;
        }

        /// <summary>The world boss times worked out on this PC (the game's own rule), so the countdown keeps going offline.</summary>
        public static List<BossTime> BossFrom(DateTime nowUtc, int count)
        {
            // The boss spawns on every hour; the next one is the coming full hour. Every third hour is a duo hour.
            // The rule is copied from the game so it keeps counting down when the bot can't be reached.
            var unix = new DateTimeOffset(nowUtc).ToUnixTimeSeconds();
            var next = unix - unix % 3600 + 3600;
            return Enumerable.Range(0, count).Select(i => new BossTime
            {
                At = Local(next + i * 3600L), Duo = ((next + i * 3600L) / 3600) % 3 == 2,
            }).ToList();
        }
    }

    /// <summary>One tile of a game's gallery: a picture (small and full-size address) or a video link.</summary>
    public class GalleryItem
    {
        public string Thumb, Full, Caption, Link;   // Link: a video, opened in the browser
        public bool NeedsSession;                   // a testers-only game's picture: fetched with the session
        /// <summary>Videos open in the browser instead of the picture viewer.</summary>
        public bool IsVideo => Link != null;
    }

    /// <summary>Roblox's media list for a game (used to decide whether to show a "watch the video" tile).</summary>
    public static class RobloxMedia
    {
        /// <summary>Does the Roblox game have a preview video? (Roblox's media API; it plays on the game's page.)</summary>
        public static async Task<bool> HasVideo(long universe)
        {
            var j = await Api.GetPublicJson($"https://games.roblox.com/v2/games/{universe}/media").ConfigureAwait(false);
            return (j as Dictionary<string, object>).Arr("data").Any(x => (x.Str("assetType") ?? "").Contains("Video"));
        }
    }
}
