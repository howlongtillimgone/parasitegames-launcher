// The program's entry point (WPF's App). It reads the command line, makes sure only one launcher runs, wires up the
// main window, and in --selftest mode hands over to Core/SelfTest.cs instead of showing a normal window.
//   --api URL        use another bot (the test bot)        --data DIR   use another data folder (scratch copy)
//   --selftest DIR   run the automatic checks, pictures into DIR
//   --tray           start hidden by the clock (when the setting allows)     --play KEY   a game's shortcut handing over
//   --make-delta     publishing tool for smaller updates (see Core/Delta)
using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using ParasiteGames.Launcher.Core;

namespace ParasiteGames.Launcher
{
    /// <summary>The application object: startup, the single-instance rule and the version number.</summary>
    public partial class App : Application
    {
        /// <summary>The launcher's version, from the build's informational version (set by make_installer.ps1).</summary>
        public static string Version =>
            typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "1.0.0";

        static Mutex single;   // held for the whole run; a named mutex is how a second start finds out it is second

        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessage(string name);
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
        /// <summary>A window message a second launcher broadcasts to wake the first (even when it is hidden in the tray, where FindWindow can't see it).</summary>
        public static readonly uint ShowMeMessage = RegisterWindowMessage("ParasiteGamesLauncher.ShowMe");

        /// <summary>Parses the command line, enforces one instance, builds the state and window, and starts the app (or the self-test).</summary>
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            if (e.Args.Length > 0 && e.Args[0] == "--make-delta") { Shutdown(Delta.Tool(e.Args)); return; }   // (publishing: tools\publish.ps1)
            string api = null, selftest = null, play = null, open = null;
            var trayStart = false;
            for (var i = 0; i < e.Args.Length; i++)
            {
                var a = e.Args[i];
                if (a == "--api" && i + 1 < e.Args.Length) api = e.Args[++i];
                else if (a == "--selftest" && i + 1 < e.Args.Length) selftest = e.Args[++i];
                else if (a == "--data" && i + 1 < e.Args.Length) Environment.SetEnvironmentVariable("PG_LAUNCHER_DATA", e.Args[++i]);
                else if (a == "--tray") trayStart = true;
                else if (a == "--play" && i + 1 < e.Args.Length) play = e.Args[++i];   // a game handing over to us (its shortcut)
                else if (a == "--open" && i + 1 < e.Args.Length) open = e.Args[++i];   // a taskbar task or desktop shortcut: codes, news, play:<game>...
            }

            // One launcher at a time: a second start shows the first one (even from the tray). The self-test runs on its own.
            if (selftest == null)
            {
                single = new Mutex(true, @"Local\ParasiteGamesLauncher", out var first);
                if (play != null) PlayRequest.Put(play);
                else if (open != null) PlayRequest.Put("open:" + open);
                if (!first)
                {
                    PostMessage((IntPtr)0xffff, ShowMeMessage, IntPtr.Zero, IntPtr.Zero);   // (to every top-level window: only ours listens)
                    var h = FindWindow(null, "ParasiteGames");
                    if (h != IntPtr.Zero) { ShowWindow(h, 9); SetForegroundWindow(h); }
                    Shutdown();
                    return;
                }
            }
            // We shut down ourselves when the main window closes (below), so closing a dialog can never end the program early.
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            // A bug in a UI handler is logged and swallowed rather than crashing the launcher in front of the player.
            DispatcherUnhandledException += (s, x) =>
            {
                Log.Error("unhandled", x.Exception);
                x.Handled = true;
            };
            Log.Write($"--- launcher {Version} starting{(selftest != null ? " (self-test)" : trayStart ? " (tray)" : "")}");
            // The settings pick the bot's address (a --api override wins, for tests); the last argument turns on the self-test mode.
            var settings = Settings.Load();
            var state = new LauncherState(settings, Settings.ResolveApi(api, settings), selftest != null);
            var w = new MainWindow(state, selftest != null);
            MainWindow = w;
            w.Closed += (s, x) => Shutdown();
            if (selftest != null)
            {
                // Test mode: no focus steal, no taskbar button, and the window sits off-screen. Checks run once the UI is idle.
                w.ShowActivated = false;
                w.ShowInTaskbar = false;
                w.WindowStartupLocation = WindowStartupLocation.Manual;
                w.Left = -32000; w.Top = 0;   // drawn off-screen: the self-test takes its pictures from the window itself
                w.Show();
                Dispatcher.BeginInvoke(new Action(async () =>
                {
                    await w.Begin(false);
                    var code = await SelfTest.Run(w, selftest);
                    Shutdown(code);
                }), DispatcherPriority.ApplicationIdle);
                return;
            }
            // The wake-up message from a second launcher arrives here (it is a broadcast, not addressed to a window handle we know).
            System.Windows.Interop.ComponentDispatcher.ThreadFilterMessage += (ref System.Windows.Interop.MSG msg, ref bool handled) =>
            {
                if (msg.message == ShowMeMessage) { w.ShowFromTray(); w.TakePlayRequest(); handled = true; }
            };
            // Start hidden only for the tray start-up and only if the player chose that; a --play request always shows the window.
            var hidden = trayStart && settings.StartMinimised;
            new System.Windows.Interop.WindowInteropHelper(w).EnsureHandle();   // (so a second start can wake it from the tray)
            var asked = play != null || open != null;
            if (!hidden || asked) w.Show();
            Start(w, !hidden || asked);
        }

        // async void on purpose: it is an event-style fire-and-forget from OnStartup; failures are logged by the handler above.
        static async void Start(MainWindow w, bool splash)
        {
            await w.Begin(showSplash: splash);
            w.TakePlayRequest();
        }
    }
}
