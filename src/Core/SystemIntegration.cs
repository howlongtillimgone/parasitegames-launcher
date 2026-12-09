// Two small pieces of Windows integration: starting with Windows, and the icon by the clock (system tray).
using System;
using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace ParasiteGames.Launcher.Core
{
    /// <summary>Start with Windows (the user's Run key, no admin).</summary>
    public static class Autostart
    {
        // HKCU, not HKLM: it applies to this Windows user only and needs no administrator rights.
        const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string Name = "ParasiteGamesLauncher";
        static string Exe => Assembly.GetExecutingAssembly().Location;

        /// <summary>True when the Run entry exists and points at this very exe (a moved or reinstalled copy doesn't count).</summary>
        public static bool IsOn
        {
            get
            {
                try { using (var k = Registry.CurrentUser.OpenSubKey(Key)) return k?.GetValue(Name) is string s && s.Contains(Exe); }
                catch (Exception) { return false; }
            }
        }

        /// <summary>Turns start-with-Windows on or off. "minimised" adds --tray so it starts hidden by the clock. Failures are logged only.</summary>
        public static void Set(bool on, bool minimised)
        {
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(Key))
                {
                    if (on) k.SetValue(Name, $"\"{Exe}\"" + (minimised ? " --tray" : ""));
                    else k.DeleteValue(Name, false);
                }
                Log.Write($"start with Windows: {(on ? (minimised ? "on (tray)" : "on") : "off")}");
            }
            catch (Exception e) { Log.Error("start with Windows", e); }
        }
    }

    /// <summary>The icon by the clock: open, quit, and a short note when something happens while the window is hidden.</summary>
    public sealed class Tray : IDisposable
    {
        readonly Forms.NotifyIcon icon;
        /// <summary>Raised from the menu, a double-click or a click on a note. The owner shows the window or shuts down.</summary>
        public event Action Open, Quit;

        public Tray()
        {
            icon = new Forms.NotifyIcon
            {
                Icon = Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location),
                Text = "ParasiteGames",
                Visible = true,
                ContextMenuStrip = new Forms.ContextMenuStrip(),
            };
            icon.ContextMenuStrip.Items.Add("Open ParasiteGames", null, (s, e) => Open?.Invoke());
            icon.ContextMenuStrip.Items.Add(new Forms.ToolStripSeparator());
            icon.ContextMenuStrip.Items.Add("Quit", null, (s, e) => Quit?.Invoke());
            icon.DoubleClick += (s, e) => Open?.Invoke();
            icon.BalloonTipClicked += (s, e) => Open?.Invoke();
        }

        /// <summary>A balloon note for something that happened while the window was hidden. Failures are ignored (a note isn't worth a crash).</summary>
        public void Note(string title, string text)
        {
            try { icon.ShowBalloonTip(6000, title, text, Forms.ToolTipIcon.None); } catch (Exception) { }
        }

        /// <summary>The hover text of the icon. Windows cuts it off at 63 characters, so longer text is shortened first.</summary>
        public string Status { set { icon.Text = value.Length > 63 ? value.Substring(0, 63) : value; } }

        /// <summary>Hides the icon first: otherwise a ghost icon stays in the tray until the mouse passes over it.</summary>
        public void Dispose()
        {
            icon.Visible = false;
            icon.Dispose();
        }
    }
}
