// Bug reports with pictures (1.6). The form is Dialogs.BugReport; this file has what it sends and how pictures get in:
// from a file (or dropped on the form), pasted from the clipboard, or a picture of the screen taken while the launcher
// hides for a moment. Every picture is made into a fresh JPEG here (at most 2560 px wide), so nothing hidden in the
// original file (where a photo was taken, which camera) leaves the PC; the bot saves it again too. The report goes to
// the bot's POST /launcher/bug (launcher_bugs.py), which files it like the Discord /report form and tracks it.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ParasiteGames.Launcher.Core
{
    /// <summary>One picture on a bug report: the JPEG that gets sent, and a small copy for the form.</summary>
    public class BugPicture
    {
        public byte[] Jpeg;
        public BitmapSource Thumb;
        public int Width, Height;
    }

    /// <summary>A bug report as the form fills it in.</summary>
    public class BugDraft
    {
        public Game Game;
        public string Title, What, Steps, Where, Version, Platform;
        public bool WithLog;
        public readonly List<BugPicture> Pictures = new List<BugPicture>();
    }

    public static class BugPictures
    {
        public const int Max = 4;
        const int Longest = 2560;
        const long MaxFile = 40L * 1024 * 1024;

        /// <summary>Any picture -> a BugPicture (fresh JPEG without the file's metadata). Null if it isn't a picture we can read.</summary>
        public static BugPicture From(BitmapSource src)
        {
            if (src == null || src.PixelWidth < 8 || src.PixelHeight < 8) return null;
            // Bgr24 drops the alpha channel: a pasted screenshot often has an empty one, which would come out black.
            BitmapSource bmp = new FormatConvertedBitmap(src, PixelFormats.Bgr24, null, 0);
            var scale = Math.Min(1.0, (double)Longest / Math.Max(bmp.PixelWidth, bmp.PixelHeight));
            if (scale < 1) bmp = new TransformedBitmap(bmp, new ScaleTransform(scale, scale));
            var enc = new JpegBitmapEncoder { QualityLevel = 90 };
            enc.Frames.Add(BitmapFrame.Create(bmp));   // (no metadata passed: none is written)
            byte[] jpeg;
            using (var ms = new MemoryStream()) { enc.Save(ms); jpeg = ms.ToArray(); }
            var t = Math.Min(1.0, 240.0 / bmp.PixelWidth);
            var thumb = (BitmapSource)new TransformedBitmap(bmp, new ScaleTransform(t, t));
            thumb = new WriteableBitmap(thumb);   // (a plain copy, so the form doesn't keep the big picture alive)
            thumb.Freeze();
            return new BugPicture { Jpeg = jpeg, Thumb = thumb, Width = bmp.PixelWidth, Height = bmp.PixelHeight };
        }

        /// <summary>A PNG, JPEG, BMP, GIF or WebP (if Windows has the codec) file. Null if it isn't one.</summary>
        public static BugPicture FromFile(string path)
        {
            try
            {
                if (new FileInfo(path).Length > MaxFile) return null;
                using (var f = File.OpenRead(path))
                {
                    var frame = BitmapFrame.Create(f, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
                    return From(frame);
                }
            }
            catch (Exception e) { Log.Write($"bug picture {Path.GetExtension(path)}: {e.GetType().Name}"); return null; }
        }

        /// <summary>The picture on the clipboard (a PNG first, which keeps its colours; else the bitmap). Null if there isn't one.</summary>
        public static BugPicture FromClipboard()
        {
            try
            {
                if (Clipboard.ContainsData("PNG") && Clipboard.GetData("PNG") is MemoryStream png)
                    using (png) return From(BitmapFrame.Create(png, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad));
                if (Clipboard.ContainsFileDropList())
                {
                    var file = Clipboard.GetFileDropList().Cast<string>().FirstOrDefault();
                    if (file != null) return FromFile(file);
                }
                return Clipboard.ContainsImage() ? From(Clipboard.GetImage()) : null;
            }
            catch (Exception e) { Log.Write("bug picture from the clipboard: " + e.GetType().Name); return null; }
        }

        /// <summary>A picture of the screen the mouse is on, right now (the caller hides the launcher first).</summary>
        public static BugPicture FromScreen()
        {
            try
            {
                var screen = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position).Bounds;
                using (var bmp = new System.Drawing.Bitmap(screen.Width, screen.Height, System.Drawing.Imaging.PixelFormat.Format24bppRgb))
                {
                    using (var g = System.Drawing.Graphics.FromImage(bmp))
                        g.CopyFromScreen(screen.Left, screen.Top, 0, 0, screen.Size, System.Drawing.CopyPixelOperation.SourceCopy);
                    using (var ms = new MemoryStream())
                    {
                        bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                        ms.Position = 0;
                        return From(BitmapFrame.Create(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad));
                    }
                }
            }
            catch (Exception e) { Log.Error("screen picture", e); return null; }
        }
    }

    public partial class LauncherState
    {
        /// <summary>The signed-in player's bug reports and their status (from the bot's tracker), once loaded.</summary>
        public List<Dictionary<string, object>> MyBugs;
        public int MyBugsOpen;

        /// <summary>Where a report would go for this game, so the form can say so: the testers' channel or the public one.</summary>
        public string BugChannelFor(Game g) => g.Entry.Family == "blackthorn" && Access() == AccessLevel.Tester ? "the testers' bug channel" : "the public bug channel";

        /// <summary>Sends the report. On success the form closes and "your reports" is loaded again.</summary>
        public async Task<bool> SendBug(BugDraft d)
        {
            var body = new Dictionary<string, object>
            {
                ["game"] = d.Game.Entry.Family, ["title"] = d.Title ?? "", ["what"] = d.What ?? "", ["steps"] = d.Steps ?? "", ["where"] = d.Where ?? "",
                ["version"] = d.Version ?? "", ["platform"] = d.Platform ?? (d.Game.Entry.IsRoblox ? "Roblox" : d.Game.Entry.IsXbox ? "Xbox" : "PC"),
                ["pictures"] = d.Pictures.Select((p, i) => new Dictionary<string, object> { ["name"] = $"bug_{i + 1}.jpg", ["data"] = Convert.ToBase64String(p.Jpeg) }).ToList(),
            };
            if (d.Game.Entry.IsPc) body["pc"] = PlaySession.PcInfo();
            if (d.WithLog && d.Game.Entry.IsPc) body["log"] = PlaySession.LastLog() ?? "";
            if (d.WithLog && d.Game.Entry.IsXbox) body["log"] = await XboxLog(d.Game) ?? "";   // (from the console, if it hands it over)
            var r = await Api.PostLong("/launcher/bug", body);
            if (r.Ok)
            {
                var skipped = r.Data.Long("skipped");
                Toast("Bug report sent: thank you! It's tracked, and you'll hear in its thread when it's fixed." +
                      (skipped > 0 ? $" ({skipped} picture{(skipped == 1 ? "" : "s")} couldn't be read.)" : ""));
                _ = LoadMyBugs();
            }
            else Toast(r.Offline ? "Can't reach ParasiteGames right now: your report is still in the form." : r.Message);
            return r.Ok;
        }

        /// <summary>Loads "your bug reports" (signed in only).</summary>
        public async Task LoadMyBugs()
        {
            if (Api.Token == null) { MyBugs = null; return; }
            var r = await Api.Get("/launcher/bugs/mine");
            if (!r.Ok) return;
            MyBugs = r.Data.Arr("reports");
            MyBugsOpen = (int)r.Data.Long("open");
            Fire();
        }
    }
}
