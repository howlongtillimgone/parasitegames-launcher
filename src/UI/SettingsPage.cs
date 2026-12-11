using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using ParasiteGames.Launcher.Core;
using Forms = System.Windows.Forms;

// SettingsPage.cs: the Settings page. Two columns of "sections" (cards): on the left how the launcher runs (General,
// Sound, Alerts, Downloads), on the right the account panel and About. Each option is a switch or a row of pills
// that writes straight to the saved settings (S.Settings) and redraws the page.
namespace ParasiteGames.Launcher.UI
{
    /// <summary>Settings: start-up and the tray, motion, downloads (where games go, a speed limit), accounts, and about.</summary>
    public class SettingsPage : Page
    {
        /// <param name="shell">The window that shows the page.</param>
        public SettingsPage(MainWindow shell) : base(shell) { }

        /// <inheritdoc/>
        public override string Key => "settings";

        /// <summary>Quite dark: this page is all text and switches.</summary>
        public override double Darkness => 0.88;

        /// <inheritdoc/>
        public override double Veins => 0;

        // Every setting the page shows goes in the signature, so a change made elsewhere (the tray menu, another
        // window) redraws the switches. A change made here redraws anyway through Refresh(true).
        protected override string Signature() => AccessSig + $"|{S.Settings.SpeedLimitKB}|{S.Settings.GamesFolder}|{S.Settings.ReduceMotion}|{S.Settings.CloseToTray}|" +
                                                 $"{S.Settings.StartMinimised}|{S.Settings.Notifications}|{Autostart.IsOn}|{S.RobloxWaiting}|" +
                                                 $"{S.Settings.BackgroundDownloads}|{S.Settings.SmallerUpdates}|{S.Settings.Nightly}|{S.Settings.DiscordStatus}|{S.Settings.AskFeedback}|{S.NightlyAllowed}|{S.Settings.MusicVolume}|{S.Settings.UiSounds}|{S.Settings.AlertBoss}|{S.Settings.AlertEvents}|{S.Settings.AlertCodes}|{S.Settings.QuietHours}|{S.Settings.QuietFrom}|{S.Settings.QuietTo}|{S.Settings.ShareAchievements}|{S.Settings.ControllerOn}|{S.Settings.BigScreenAuto}|{Shell.Pad?.Connected}|{Shell.BigScreen}|{S.Settings.XboxAhead}|{S.Settings.XboxAutoUpdate}|{S.XboxConsoles.Count}|{S.XboxLabel}";

        protected override void Build(bool entering)
        {
            // Less margin on the right than the left: the page scrolls, and the scrollbar sits in that gap.
            Margin = new Thickness(56, 26, 40, 0);
            var root = new DockPanel();
            var head = Header("Settings", $"ParasiteGames launcher {App.Version}", null, "Launcher");
            DockPanel.SetDock(head, Dock.Top);
            root.Children.Add(head);
            // two columns: how it runs and downloads on the left, accounts and about on the right
            // (equal star widths, each capped, so on a wide window the page stays left-aligned instead of stretching)
            var cols = new Grid { Margin = new Thickness(0, 0, 16, 30), HorizontalAlignment = HorizontalAlignment.Left, MaxWidth = 1500 };
            cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = 700 });
            cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = 640 });
            var col = new StackPanel { Margin = new Thickness(0, 0, 18, 0) };
            var col2 = new StackPanel();
            Grid.SetColumn(col2, 1);
            cols.Children.Add(col);
            cols.Children.Add(col2);
            var st = S.Settings;

            // General: each switch saves the setting and redraws. Some also do something at once (set the Windows
            // start-up entry, tell the window to still its motion, update the Discord status).
            // The last number in each Section call is the card's fade-in delay in ms (0, 30, 45, 60 down the left column).
            col.Children.Add(Section("General",
                Switch("Start with Windows", "Opens when you sign in to Windows, so updates are ready.", Autostart.IsOn,
                       on => { Autostart.Set(on, st.StartMinimised); Refresh(true); }),
                Switch("Start in the tray", "With Windows, start hidden by the clock instead of opening the window.", st.StartMinimised,
                       on => { st.StartMinimised = on; st.Save(); if (Autostart.IsOn) Autostart.Set(true, on); Refresh(true); }),
                Switch("Close to the tray", "The X hides the launcher; downloads carry on. Quit from the tray icon's menu.", st.CloseToTray,
                       on => { st.CloseToTray = on; st.Save(); Refresh(true); }),
                Switch("Build notes", "A note by the clock when a new build is out or a download finishes.", st.Notifications,
                       on => { st.Notifications = on; st.Save(); Refresh(true); }),
                Switch("Reduce motion", "Stills the slow zoom behind the pages, the smoke and veins on Blackthorn's pages, and the start-up reveal.", st.ReduceMotion,
                       on => { st.ReduceMotion = on; st.Save(); Shell.SetMotion(!on); Refresh(true); }),
                Switch("Show what I'm doing on Discord", "\"Playing ParasiteGames\" on your profile: browsing, downloading, or the game you're in.", st.DiscordStatus,
                       on => { st.DiscordStatus = on; st.Save(); S.UpdatePresence(); Refresh(true); }),
                Switch("Show my Blackthorn achievements on Discord", "Synced from the game's save: /achievements in the Discord and your profile on the website show them. Off: they're taken off.", st.ShareAchievements,
                       async on => { st.ShareAchievements = on; st.Save(); Refresh(true); if (on) await S.SyncAchievements(force: true); else await S.HideAchievements(); }),
                Switch("Ask for feedback after playing", "After a test session of 10 minutes or more, the build's five-question feedback form (once per build).", st.AskFeedback,
                       on => { st.AskFeedback = on; st.Save(); Refresh(true); }),
                Switch("Show me under \"playing now\"", "While you play a Blackthorn test build, other testers see your name in the launcher. Off: you're only counted.", st.SharePlaying,
                       async on => { st.SharePlaying = on; st.Save(); Refresh(true); await S.PlayingBeat(); })), entering, 0);

            // Games folder: where NEW PC games install (CHANGE opens a folder picker, DEFAULT only shows once a folder is set).
            var folder = new DockPanel();
            var change = Ui.Btn("SmallButton", "CHANGE", () =>
            {
                using (var dlg = new Forms.FolderBrowserDialog { Description = "Where new PC games install (a game already installed stays where it is)", SelectedPath = st.GamesFolder ?? "" })
                    if (dlg.ShowDialog() == Forms.DialogResult.OK) { st.GamesFolder = dlg.SelectedPath; st.Save(); Refresh(true); }
            });
            var reset = st.GamesFolder != null ? Ui.Btn("SmallButton", "DEFAULT", () => { st.GamesFolder = null; st.Save(); Refresh(true); }) : null;
            var buttons = Ui.Row(8, change, reset);
            DockPanel.SetDock(buttons, Dock.Right);
            folder.Children.Add(buttons);
            folder.Children.Add(Ui.Stack(Ui.T("Games folder", 14.5), Ui.T(st.GamesFolder ?? "The installer's own: your Programs folder (no admin needed)", 12.5, Ui.Soft, wrap: true)));
            // Speed limit pills (KB/s; 0 = no limit).
            var speeds = Ui.Row(0);
            foreach (var (kb, label) in new[] { (0, "No limit"), (1024, "1 MB/s"), (2048, "2 MB/s"), (5120, "5 MB/s"), (10240, "10 MB/s") })
                speeds.Children.Add(Ui.Pill(label, st.SpeedLimitKB == kb, () => { S.SetSpeedLimit(kb); Refresh(true); }));
            var cache = Ui.Row(8,
                Ui.Btn("SmallButton", "CLEAR PICTURE CACHE", () => { Images.ClearCache(); S.Toast("Pictures cleared: they come back from the internet as needed."); }),
                Ui.Btn("SmallButton", "OPEN DOWNLOADS", () => { Directory.CreateDirectory(Paths.Downloads); Process.Start("explorer.exe", $"\"{Paths.Downloads}\""); }));
            // Turning background downloads on starts one now if a build is waiting; turning it off stops the running one.
            var background = Switch("Download updates in the background", "A new build downloads by itself while you're here, so Update just installs it.", st.BackgroundDownloads,
                                    on => { st.BackgroundDownloads = on; st.Save(); if (on) S.MaybePredownload(); else _ = S.StopBackgroundDownload(); Refresh(true); });
            var smaller = Switch("Smaller updates", "Download only the parts of a new build that changed, and check the game's files the same way. Off: the whole installer each time.", st.SmallerUpdates,
                on => { st.SmallerUpdates = on; st.Save(); Refresh(true); });
            // Nightly builds: only shown to players the bot says may have them; switching re-checks access right away.
            var nightly = S.NightlyAllowed ? Switch("Nightly builds", "Get pre-release builds as soon as they're made: newer, and rougher. For the nightly group.", st.Nightly,
                                                    async on => { st.Nightly = on; st.Save(); await S.CheckMe(); Refresh(true); }) : null;
            // Music volume pills (percent); the sound system hears the change at once.
            var vols = Ui.Row(0);
            foreach (var (v, label) in new[] { (0, "Off"), (15, "Quiet"), (30, "Medium"), (55, "Loud") })
                vols.Children.Add(Ui.Pill(label, st.MusicVolume == v, () => { st.MusicVolume = v; st.Save(); Sound.SetVolume(v / 100.0); Refresh(true); }));
            col.Children.Add(Section("Sound", Ui.Stack(Ui.T("Music", 14.5), Ui.T("Each game's own theme, quietly, on its pages. It pauses while you play.", 12.5, Ui.Soft), vols.M(0, 10)),
                Switch("UI sounds", "Soft clicks, hovers and page turns.", st.UiSounds, on => { st.UiSounds = on; Sound.UiSounds = on; st.Save(); Refresh(true); })), entering, 30);
            col.Children.Add(Section("Alerts",
                Ui.T("By the clock while the launcher is in the tray, or in the window when it's open. Click one to open its page.", 12.5, Ui.Soft, wrap: true),
                S.RngQuestPaused ? null : Switch("World boss", $"A note {LauncherState.BossLeadMinutes} minutes before RNG Quest's world boss spawns (and when it's a duo).", st.AlertBoss,
                       on => { st.AlertBoss = on; st.Save(); Refresh(true); }),
                Switch("Discord events", $"When an event in our server is {LauncherState.EventLeadMinutes} minutes away, and when it starts.", st.AlertEvents,
                       on => { st.AlertEvents = on; st.Save(); Refresh(true); }),
                S.RngQuestPaused ? null : Switch("New RNG Quest codes", "As soon as a new code goes live, with what it gives.", st.AlertCodes,
                       on => { st.AlertCodes = on; st.Save(); Refresh(true); }),
                Switch("Quiet hours", "Nothing pops up at night: alerts and notes still go to the notifications (the bell, top right).", st.QuietHours,
                       on => { st.QuietHours = on; st.Save(); Refresh(true); }),
                st.QuietHours ? QuietTimes() : null), entering, 45);
            // (A null row, like Nightly builds for most players, is skipped by Section.)
            col.Children.Add(Section("Controller",
                Ui.T(Shell.Pad?.Connected == true ? "A controller is connected." : "No controller found. Plug in or pair an Xbox controller (or one that works like it).", 12.5, Shell.Pad?.Connected == true ? "#7BD08F" : Ui.Soft, wrap: true),
                Switch("Use a controller", "While the launcher is the window in front: the D-pad moves, A picks, B goes back, LB and RB switch tabs, the right stick scrolls.", st.ControllerOn,
                       on => { st.ControllerOn = on; st.Save(); Refresh(true); }),
                Switch("Big screen with a controller", "The whole screen with everything bigger, for a TV, as soon as a controller is used. Y switches it on and off any time.", st.BigScreenAuto,
                       on => { st.BigScreenAuto = on; st.Save(); Refresh(true); }),
                Ui.Btn("SmallButton", Shell.BigScreen ? "LEAVE BIG SCREEN" : "TRY BIG SCREEN", () => Shell.SetBigScreen(!Shell.BigScreen))), entering, 50);
            if (S.XboxGame is Game xg && S.HasAccess(xg))
                col.Children.Add(Section("Xbox",
                    Ui.T(!S.XboxSetUp ? "No Xbox set up yet: Blackthorn's Xbox test build installs on your own Xbox in Developer Mode."
                         : S.XboxConsoles.Count > 1 ? $"{S.XboxConsoles.Count} Xboxes set up; using {S.XboxLabel}." : $"Using {S.XboxLabel} ({st.XboxHost}).", 12.5, Ui.Soft, wrap: true),
                    Switch("Download Xbox builds ahead", "A new Xbox build downloads as soon as it's out, so installing it is just sending it to your Xbox.", st.XboxAhead,
                           on => { st.XboxAhead = on; st.Save(); Refresh(true); }),
                    Switch("Update my Xbox by itself", "When a new build is out and your Xbox is on (and not playing the game), it goes on by itself. You get a note when it's done.", st.XboxAutoUpdate,
                           on => { st.XboxAutoUpdate = on; st.Save(); Refresh(true); }),
                    Ui.Btn("SmallButton", S.XboxSetUp ? "YOUR XBOXES" : "SET UP YOUR XBOX", () => Dialogs.XboxSetup(Shell, xg))), entering, 55);
            col.Children.Add(Section("Downloads", background, smaller, nightly, folder, Ui.Stack(Ui.T("Speed limit", 14.5), Ui.T("So a download doesn't slow the rest of the house down.", 12.5, Ui.Soft), speeds.M(0, 10)), cache), entering, 60);

            // Right column: the same account panel as the top bar's menu (Discord and Roblox), in its roomy version.
            col2.Children.Add(Section("Accounts", Shell.AccountPanel(compact: false)), entering, 120);

            // About: the version, which server it talks to, and buttons for updates, the log folder, the Discord invite and the credits.
            var upd = S.LauncherUpdate;
            var about = Ui.Stack(
                Ui.T($"Launcher {App.Version}" + (upd != null ? $" · {upd.Version} is out" : " · up to date"), 14.5),
                Ui.T($"Talks to {S.Api.Base}" + (S.Online ? "" : " (can't reach it right now)"), 12.5, Ui.Soft),
                new WrapPanel
                {
                    Margin = new Thickness(0, 12, 0, 0),
                    Children =
                    {
                        (upd != null ? Ui.Btn("SmallButton", "UPDATE NOW", () => Shell.UpdateLauncher()) : Ui.Btn("SmallButton", "CHECK FOR UPDATES", async () =>
                        {
                            await S.CheckLauncherUpdate();
                            S.Toast(S.LauncherUpdate != null ? $"Launcher {S.LauncherUpdate.Version} is out." : "You have the newest launcher.");
                        })).M(0, 0, 8, 8),
                        Ui.Btn("SmallButton", "WEBSITE", () => S.OpenUrl(Ui.Site)).M(0, 0, 8, 8),
                        Ui.Btn("SmallButton", "DISCORD SERVER", () => S.OpenUrl(S.Invite)).M(0, 0, 8, 8),
                        Ui.Btn("SmallButton", "OPEN LOG FOLDER", () => Process.Start("explorer.exe", $"\"{Paths.Data}\"")).M(0, 0, 8, 8),
                        Ui.Btn("SmallButton", "CREDITS", () => Dialogs.Credits(Shell)).M(0, 0, 8, 8),
                    },
                });
            col2.Children.Add(Section("About", about), entering, 180);
            // The columns scroll under the fixed header.
            root.Children.Add(new ScrollViewer { Content = cols, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            Children.Add(root);
        }

        // A card with a small title and its rows, a thin divider between rows. Null rows are skipped.
        static Border Section(string title, params UIElement[] rows)
        {
            var sp = new StackPanel();
            sp.Children.Add(Ui.Eyebrow(title).M(0, 0, 0, 14));
            for (var i = 0; i < rows.Length; i++)
            {
                if (rows[i] == null) continue;
                if (i > 0) sp.Children.Add(Ui.Divider(12, 12));
                sp.Children.Add(rows[i]);
            }
            var card = Ui.Card(sp, new Thickness(24, 20, 24, 22));
            card.Margin = new Thickness(0, 0, 0, 18);
            return card;
        }

        // Adds a card to a column and, on first open, fades it in after a delay. (Not used now: the SettingsExt.Add
        // extension below does the same for the calls above.)
        static void Add(StackPanel col, Border card, bool entering, int delay)
        {
            col.Children.Add(card);
            if (entering) Ui.Enter(card, delay);
        }

        // A switch row: a bold-ish title with a grey explanation under it. <set> gets the new value when it is clicked.
        // (Click, not Checked, so a redraw that sets IsChecked doesn't call it again.)
        /// <summary>Quiet hours' from and to, a whole hour each (local time; from later than to crosses midnight).</summary>
        UIElement QuietTimes()
        {
            var st = S.Settings;
            ComboBox Hours(int value, Action<int> set, string name)
            {
                var cb = new ComboBox { Width = 92, Margin = new Thickness(8, 0, 8, 0) };
                for (var h = 0; h < 24; h++) cb.Items.Add(new ComboBoxItem { Content = $"{h:00}:00", Tag = h });
                cb.SelectedIndex = Math.Max(0, Math.Min(23, value));
                System.Windows.Automation.AutomationProperties.SetName(cb, name);
                cb.SelectionChanged += (s, e) => { if (cb.SelectedItem is ComboBoxItem it) { set((int)it.Tag); st.Save(); Refresh(true); } };
                return cb;
            }
            var row = Ui.Row(0, Ui.T("From", 13.5, Ui.Soft), Hours(st.QuietFrom, v => st.QuietFrom = v, "Quiet from"),
                                Ui.T("to", 13.5, Ui.Soft), Hours(st.QuietTo, v => st.QuietTo = v, "Quiet to"));
            row.Margin = new Thickness(46, -4, 0, 4);
            return row;
        }

        static UIElement Switch(string title, string detail, bool on, Action<bool> set)
        {
            var cb = new CheckBox { Style = (Style)Ui.R("Switch"), IsChecked = on, Content = Ui.Stack(Ui.T(title, 14.5), Ui.T(detail, 12.5, Ui.Soft, wrap: true)) };
            System.Windows.Automation.AutomationProperties.SetName(cb, title);
            cb.Click += (s, e) => set(cb.IsChecked == true);
            return cb;
        }
    }

    /// <summary>Lets <c>col.Children.Add(card, entering, delay)</c> add a settings card and fade it in on first open.</summary>
    static class SettingsExt
    {
        /// <summary>Adds the card, and when <paramref name="entering"/> is set, fades it in after <paramref name="delay"/> ms.</summary>
        public static void Add(this UIElementCollection c, Border card, bool entering, int delay)
        {
            c.Add(card);
            if (entering) Ui.Enter(card, delay);
        }
    }
}
