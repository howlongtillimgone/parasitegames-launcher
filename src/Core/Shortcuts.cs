// Taskbar and desktop shortcuts (1.6). Right-clicking the launcher's taskbar button (or its Start menu entry) shows a
// list of tasks: play a game, open RNG Quest's codes, the news, your profile, check for updates. Each task starts the
// launcher with "--open <what>"; when the launcher is already running, App.xaml.cs hands the request over through the
// same request file and wake-up message a game's shortcut uses (PlayRequest, in Tickets.cs), and
// MainWindow.TakePlayRequest carries it out. A game's page can also put a shortcut to it on the desktop.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Shell;

namespace ParasiteGames.Launcher.Core
{
    public static class Shortcuts
    {
        /// <summary>The launcher's own program, which every task and shortcut starts.</summary>
        static string Exe => Process.GetCurrentProcess().MainModule?.FileName ?? Assembly.GetExecutingAssembly().Location;

        /// <summary>Rebuilds the taskbar's task list from what's installed and what the player may play.</summary>
        public static void UpdateJumpList(LauncherState s)
        {
            try
            {
                var exe = Exe;
                var tasks = new List<JumpTask>();
                JumpTask Task(string title, string args, string about, string iconFile = null) => new JumpTask
                {
                    Title = title, Arguments = args, Description = about, ApplicationPath = exe,
                    IconResourcePath = iconFile ?? exe, IconResourceIndex = 0, WorkingDirectory = Path.GetDirectoryName(exe),
                };
                foreach (var g in s.Games)
                {
                    if (g.Entry.IsPc)
                    {   // a PC build: only when it's installed and they're a tester (otherwise the task would only say no)
                        if (PcGames.Detect(g.Entry.Install) != null && s.HasAccess(g))
                            tasks.Add(Task($"Play {g.Name} ({g.Entry.Edition})", "--play " + g.Key, $"Start {g.Name}'s {g.Entry.Edition} through the launcher", IconFor(g)));
                    }
                    else if (g.Entry.IsXbox)
                    {   // the Xbox edition: when it's on the current Xbox
                        if (s.XboxInstalled != null && s.HasAccess(g))
                            tasks.Add(Task($"Play {g.Name} on Xbox", "--open play:" + g.Key, $"Start {g.Name} on {s.XboxLabel}", IconFor(g)));
                    }
                    else if (g.Entry.IsRoblox && g.Entry.Place > 0)
                        tasks.Add(Task($"Play {g.Name}" + (s.FamilyOf(g)?.Many == true ? $" ({g.Entry.Edition})" : ""), "--open play:" + g.Key, $"Open {g.Name} in Roblox", IconFor(g)));
                }
                var list = new JumpList { ShowFrequentCategory = false, ShowRecentCategory = false };
                foreach (var t in tasks) list.JumpItems.Add(t);
                if (s.Find("rngquest") != null && !s.RngQuestPaused) list.JumpItems.Add(Task("RNG Quest codes", "--open codes", "The live codes, ready to copy"));
                list.JumpItems.Add(Task("News", "--open news", "The latest news"));
                list.JumpItems.Add(Task("Notifications", "--open inbox", "Every alert and new build"));
                if (s.Api.Token != null) list.JumpItems.Add(Task("Your profile", "--open profile", "Your level, achievements and stats"));
                if (s.Api.Token != null) list.JumpItems.Add(Task("Report a bug", "--open bug", "With pictures: you'll hear when it's fixed"));
                list.JumpItems.Add(Task("Check for updates", "--open updates", "Games and the launcher"));
                JumpList.SetJumpList(Application.Current, list);
                list.Apply();
            }
            catch (Exception e) { Log.Error("taskbar tasks", e); }
        }

        /// <summary>An .ico for a game (its bundled picture), made once in the launcher's data folder: Windows wants .ico
        /// files for task and shortcut icons. Null if the game has no bundled icon.</summary>
        public static string IconFor(Game g)
        {
            try
            {
                var png = TryBundled($"icon_{g.Key}.png");
                if (png == null) return null;
                var dir = Path.Combine(Paths.Data, "icons");
                Directory.CreateDirectory(dir);
                var ico = Path.Combine(dir, g.Key + ".ico");
                if (!File.Exists(ico)) File.WriteAllBytes(ico, PngToIco(png));
                return ico;
            }
            catch (Exception e) { Log.Error("game icon", e); return null; }
        }

        static byte[] TryBundled(string name)
        {
            try
            {
                var info = Application.GetResourceStream(new Uri($"pack://application:,,,/Assets/{name}"));
                if (info == null) return null;
                using (var ms = new MemoryStream()) { info.Stream.CopyTo(ms); return ms.ToArray(); }
            }
            catch (IOException) { return null; }   // (no such picture)
        }

        /// <summary>An .ico holding one PNG (Windows Vista and later read PNG pictures inside .ico files as they are).</summary>
        static byte[] PngToIco(byte[] png)
        {
            int w = png[16] << 24 | png[17] << 16 | png[18] << 8 | png[19], h = png[20] << 24 | png[21] << 16 | png[22] << 8 | png[23];   // (the PNG's IHDR)
            using (var ms = new MemoryStream())
            using (var bw = new BinaryWriter(ms))
            {
                bw.Write((short)0); bw.Write((short)1); bw.Write((short)1);            // ICONDIR: reserved, type 1 (icon), one picture
                bw.Write((byte)(w >= 256 ? 0 : w)); bw.Write((byte)(h >= 256 ? 0 : h)); // ICONDIRENTRY: 0 means 256 or more
                bw.Write((byte)0); bw.Write((byte)0); bw.Write((short)1); bw.Write((short)32);
                bw.Write(png.Length); bw.Write(6 + 16);                                // its size, and where it starts
                bw.Write(png);
                return ms.ToArray();
            }
        }

        /// <summary>Puts a shortcut to a game on the desktop: it starts the launcher, which plays the game (a PC build with
        /// its launch pass, a Roblox game in Roblox). Returns the shortcut's path.</summary>
        public static string AddToDesktop(Game g)
        {
            var desk = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            var name = g.Name + (g.Entry.IsPc ? $" ({g.Entry.Edition})" : g.Entry.IsXbox ? " (Xbox)" : "");
            var lnk = Path.Combine(desk, string.Concat(name.Split(Path.GetInvalidFileNameChars())) + ".lnk");
            // Windows' own shortcut maker (WScript.Shell), through late binding: no extra references needed.
            var shellType = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("Windows' shortcut maker isn't available");
            var shell = Activator.CreateInstance(shellType);
            try
            {
                var sc = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
                var t = sc.GetType();
                void Set(string prop, object value) => t.InvokeMember(prop, BindingFlags.SetProperty, null, sc, new[] { value });
                Set("TargetPath", Exe);
                Set("Arguments", g.Entry.IsPc ? "--play " + g.Key : "--open play:" + g.Key);
                Set("WorkingDirectory", Path.GetDirectoryName(Exe));
                Set("Description", $"Play {name} (ParasiteGames)");
                Set("IconLocation", (IconFor(g) ?? Exe) + ",0");
                t.InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
            }
            finally { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell); }
            Log.Write("desktop shortcut: " + lnk);
            return lnk;
        }
    }
}
