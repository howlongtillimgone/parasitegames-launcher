// The launcher's one window, built mostly in code (MainWindow.xaml only holds the frame and the Root grid). It owns the
// moving backdrop, the top bar, the page switching, and the overlays (toast, picture viewer, cards, start-up reveal), and
// it forwards the LauncherState's events (Core/State.cs) to whatever page is open. The pages themselves are in UI/.
// Everything here runs on the UI thread; State raises its events there too.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shell;
using System.Windows.Threading;
using ParasiteGames.Launcher.Core;
using ParasiteGames.Launcher.UI;
using Page = ParasiteGames.Launcher.UI.Page;

namespace ParasiteGames.Launcher
{
    /// <summary>
    /// The window: the moving backdrop, the top bar (pages, the download, the account, settings), the open page, and the
    /// things that sit over it (the picture viewer, short messages, the start-up reveal). Lives in the tray when closed.
    /// </summary>
    public partial class MainWindow : Window
    {
        /// <summary>The app's brain: sign-in, access, downloads, installs and feeds. The window only shows it.</summary>
        public readonly LauncherState State;
        readonly bool selfTest;   // running the automatic checks: no tray, no sound, no animation, no real dialogs
        readonly Backdrop backdrop = new Backdrop();
        readonly Grid pageHost = new Grid();
        readonly Dictionary<string, Page> pages = new Dictionary<string, Page>();
        /// <summary>The page being shown (home, library, game, news, community, settings or profile).</summary>
        public Page Current { get; private set; }
        readonly Dictionary<string, Button> nav = new Dictionary<string, Button>();
        Border newsBadge, downloadChip, updateBanner, toast;
        TextBlock newsBadgeText, downloadText, updateText, inboxBadgeText;
        Border inboxBadge;
        Border downloadFill;
        Button accountChip, maxButton;
        Popup accountPopup;
        Grid lightbox, splash;
        Tray tray;
        bool quitting, trayNoted;
        string alertPage;   // the page the last alert by the clock was about (opened when it's clicked)
        DateTime presenceAt;   // when the Discord status last followed a download (limited to one update per 5 s)
        Grid cardHost;
        // Ticks the open page once a second (countdowns, "x minutes ago", the download bar).
        readonly DispatcherTimer second = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        DispatcherTimer toastTimer;

        /// <summary>Builds the window and connects it to the state. Nothing is fetched yet: Begin() does that once the window exists.</summary>
        /// <param name="selfTest">True for --selftest runs (see Core/SelfTest.cs).</param>
        public MainWindow(LauncherState state, bool selfTest)
        {
            InitializeComponent();
            State = state;
            this.selfTest = selfTest;
            Ui.Motion = !state.Settings.ReduceMotion && !selfTest;
            Sound.Enabled = !selfTest;
            Sound.Volume = state.Settings.MusicVolume / 100.0;
            Sound.UiSounds = state.Settings.UiSounds;
            Sound.Muted = state.Settings.Muted;
            IsVisibleChanged += (s, e) => QuietWhenAway();
            Ui.OpenUrl = u => State.OpenUrl(u);
            // The state asks for dialogs through these hooks, so it never touches WPF windows itself (and tests can replace them).
            State.AskTerms = e => ShowTerms(e, false);
            State.AskYesNo = q => MessageBox.Show(this, q, "ParasiteGames", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
            // State events -> the window: Changed = anything about games/access changed; ProgressChanged = download numbers moved;
            // Toasted = a short message; Noted = a note for the tray when the window is hidden.
            State.Changed += OnChanged;
            State.ProgressChanged += () => { Current?.Progress(); UpdateDownloadChip(); };
            State.Toasted += ShowToast;
            State.InboxChanged += () => Dispatcher.BeginInvoke(new Action(() => { UpdateTopBar(); if (Current?.Key == "inbox") Current.Refresh(); }));
            State.Noted += (t, x) => { if (!IsVisible || WindowState == WindowState.Minimized) tray?.Note(t, x); };
            // live alerts: by the clock when the window is away (a click opens the page), in the window when it's open
            State.Alerted += (t, x, page) =>
            {
                if (!IsVisible || WindowState == WindowState.Minimized) { alertPage = page; tray?.Note(t, x); }
                else State.Toast(t + ". " + x);
            };
            State.ProgressChanged += () =>
            {   // (the Discord status follows a download, but not on every tick)
                if ((DateTime.Now - presenceAt).TotalSeconds > 5) { presenceAt = DateTime.Now; State.UpdatePresence(); }
            };
            State.CrashCaught += (g, c) =>
            {   // a game ended badly: ask the player whether to send the report (the note by the clock is just to get their attention)
                if (!IsVisible || WindowState == WindowState.Minimized) tray?.Note($"{g.Name} crashed", "Open ParasiteGames to send the crash report.");
                Dialogs.Crash(this, g, c);
            };
            State.FeedbackWanted += (g, v) => Dialogs.Feedback(this, g, v);

            // Layers, bottom to top: the backdrop, the bar + page, the toast; later the viewer, cards and start-up reveal.
            Root.Children.Add(backdrop);
            var layout = new Grid();
            layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(64) });
            layout.RowDefinitions.Add(new RowDefinition());
            layout.Children.Add(TopBar());
            Grid.SetRow(pageHost, 1);
            layout.Children.Add(pageHost);
            Root.Children.Add(layout);
            Root.Children.Add(Toast());

            // One page object per page, created once and reused (they refresh themselves when shown).
            pages["home"] = new HomePage(this);
            pages["library"] = new LibraryPage(this);
            pages["game"] = new GamePage(this);
            pages["news"] = new NewsPage(this);
            pages["community"] = new CommunityPage(this);
            pages["settings"] = new SettingsPage(this);
            pages["profile"] = new ProfilePage(this);
            pages["inbox"] = new InboxPage(this);

            // Controller mode (1.6): a gamepad drives the window; the hint bar shows its buttons while it's in use
            Root.Children.Add(PadHints());
            Pad = new Controller(this);
            Pad.ActiveChanged += () => { padHints.Visibility = Pad.Active || BigScreen ? Visibility.Visible : Visibility.Collapsed; if (Current?.Key == "settings") Current.Refresh(); };

            StateChanged += (s, e) =>
            {   // the glyph flips between maximise/restore; a maximised borderless window overhangs the screen, hence the thick frame
                maxButton.Content = WindowState == WindowState.Maximized ? "" : "";
                Frame.BorderThickness = new Thickness(WindowState == WindowState.Maximized ? 7 : 1);
                QuietWhenAway();
            };
            Activated += async (s, e) =>
            {   // back after a while (from the browser, or a game): check again
                if (!selfTest && State.Api.Token != null && DateTimeOffset.UtcNow.ToUnixTimeSeconds() - State.Settings.LastCheck > 60) await State.CheckMe();
            };
            Closing += OnClosing;
            KeyDown += (s, e) =>
            {
                if (lightbox != null && (e.Key == Key.Escape || e.Key == Key.Left || e.Key == Key.Right)) { LightboxKey(e.Key); e.Handled = true; }
            };
            second.Tick += (s, e) => Current?.Tick();
            second.Start();
            Navigate("home");
        }

        /// <summary>After the window exists: the tray, the reveal, then everything from the bot and Roblox.</summary>
        /// <param name="showSplash">Play the start-up reveal (skipped for a tray start, and when Reduce motion is on).</param>
        public async Task Begin(bool showSplash)
        {
            if (!selfTest)
            {
                tray = new Tray();
                // A click on the tray note (or icon) shows the window, and if the note was an alert it opens the page it was about.
                tray.Open += () =>
            {
                ShowFromTray();
                var page = alertPage;
                alertPage = null;
                if (page != null) OpenTarget(page);
            };
                tray.Quit += () => { quitting = true; Close(); };
            }
            if (showSplash && Ui.Motion) Splash();
            if (!selfTest) State.Discord = new Presence();   // Discord's "Playing ParasiteGames" status (never in tests)
            State.UpdatePresence();
            await State.RefreshAll();    // catalog, Roblox numbers, news, and the access check: the slow network part
            State.StartTimers();         // then the periodic re-checks (access, news, alerts)
            await State.RefreshPlaytime();
        }

        // The state says something changed: redraw the page, the top bar and the Discord status.
        void OnChanged()
        {
            Current?.Refresh();
            UpdateTopBar();
            State.UpdatePresence();
            QuietWhenAway();
            UpdateJumpListIfChanged();
        }

        string jumpSig;

        /// <summary>The taskbar's tasks follow what's installed, the role and sign-in; rebuilt only when those change.</summary>
        void UpdateJumpListIfChanged()
        {
            if (selfTest) return;
            var sig = string.Join(",", State.Games.Select(g => g.Key + (g.Entry.IsPc && PcGames.Detect(g.Entry.Install) != null || g.Entry.IsXbox && State.XboxInstalled != null ? "+" : "") + (State.HasAccess(g) ? "a" : ""))) + "|" + (State.Api.Token != null);
            if (sig == jumpSig) return;
            jumpSig = sig;
            Shortcuts.UpdateJumpList(State);
        }

        /// <summary>Opens what a notification is about: rngquest, codes, community, news:&lt;id&gt;, game:&lt;key&gt;, launcher-update,
        /// or a page's own key. Used by the inbox and by a click on a tray note.</summary>
        public void OpenTarget(string page)
        {
            if (string.IsNullOrEmpty(page)) Navigate("inbox");
            else if (page == "rngquest") OpenGame("rngquest");
            else if (page == "codes") OpenGame("rngquest", "codes");
            else if (page.StartsWith("news:")) Navigate("news", page.Substring(5));
            else if (page.StartsWith("game:")) OpenGame(page.Substring(5));
            else if (page == "launcher-update") Navigate("settings");
            else Navigate(page);
        }

        /// <summary>Carries out a taskbar task or desktop shortcut ("--open what"): play:&lt;game&gt;, game:&lt;game&gt;, codes, news,
        /// community, profile, inbox or updates.</summary>
        public async Task OpenRequest(string what)
        {
            Log.Write("open request: " + what);
            if (what.StartsWith("play:") || what.StartsWith("game:"))
            {
                var g = State.Find(what.Substring(5));
                if (g == null) return;
                OpenGame(g.Key);
                if (what.StartsWith("play:") && State.ActionFor(g).Kind == ActionKind.Play) await State.Do(g);
                return;
            }
            switch (what)
            {
                case "codes": OpenGame("rngquest", "codes"); break;
                case "news": Navigate("news"); break;
                case "community": Navigate("community"); break;
                case "profile": Navigate("profile"); break;
                case "inbox": Navigate("inbox"); break;
                case "bug": Dialogs.BugReport(this, Current is GamePage gp ? State.Find(gp.GameKey) : null); break;
                case "updates":
                    State.Toast("Checking for updates…");
                    await State.RefreshAll();
                    await State.CheckLauncherUpdate();
                    var games = State.Games.Where(x => State.ActionFor(x).Kind == ActionKind.Update).Select(x => x.Name).ToList();
                    State.Toast(games.Count == 0 && State.LauncherUpdate == null ? "Everything's up to date."
                        : string.Join(" ", new[] { games.Count > 0 ? $"An update for {string.Join(" and ", games)} is out." : null,
                                                   State.LauncherUpdate != null ? $"Launcher {State.LauncherUpdate.Version} is out." : null }.Where(x => x != null)));
                    break;
            }
        }

        /// <summary>Music pauses while a game runs, or the launcher is hidden or minimised.</summary>
        void QuietWhenAway() => Sound.Pause(!IsVisible || WindowState == WindowState.Minimized || State.Running != null);

        /// <summary>A card over everything that waits for an answer (a crash to send, the feedback form).</summary>
        // (the card is on top of everything, so the window is raised if it was hidden in the tray)
        public void ShowCard(UIElement card)
        {
            CloseCard();
            cardHost = new Grid { Background = Ui.B("#D90B0809") };
            cardHost.Children.Add(card);
            Root.Children.Add(cardHost);
            Ui.Animate(cardHost, OpacityProperty, 1, 200);
            if (!IsVisible && !selfTest) ShowFromTray();
        }

        // ===================================================================================== controller mode (1.6)
        /// <summary>The controller (UI/Controller.cs).</summary>
        public Controller Pad { get; private set; }
        Border padHints;
        public bool BigScreen { get; private set; }
        Rect normalBounds;
        WindowState normalState;

        /// <summary>Where the controller's ring can go: the open card, the picture viewer, the account menu, or the whole window.</summary>
        public FrameworkElement ControllerScope() =>
            cardHost ?? lightbox ?? (accountPopup?.IsOpen == true ? accountPopup.Child as FrameworkElement : null) ?? (FrameworkElement)Root;

        /// <summary>B: close what's on top, else back to the library (from a game) or home.</summary>
        public void ControllerBack()
        {
            if (cardHost != null) { CloseCard(); return; }
            if (lightbox != null) { CloseLightbox(); return; }
            if (accountPopup?.IsOpen == true) { accountPopup.IsOpen = false; return; }
            if (Current is GamePage) Navigate("library");
            else if (Current?.Key != "home") Navigate("home");
        }

        static readonly string[] Tabs = { "home", "library", "news", "community" };

        /// <summary>LB/RB: the next tab along (a game's page counts as LIBRARY).</summary>
        public void NextTab(int dir)
        {
            if (cardHost != null || lightbox != null) return;
            var i = Array.IndexOf(Tabs, Current is GamePage ? "library" : Current?.Key);
            Navigate(Tabs[((i < 0 ? (dir > 0 ? -1 : 0) : i) + dir + Tabs.Length) % Tabs.Length]);
        }

        /// <summary>Scrolls the page's list back to the top.</summary>
        public void ScrollPageTo(double y)
        {
            ScrollViewer Find(DependencyObject d)
            {
                for (var i = 0; d != null && i < VisualTreeHelper.GetChildrenCount(d); i++)
                {
                    var c = VisualTreeHelper.GetChild(d, i);
                    if (c is ScrollViewer sv && sv.IsVisible) return sv;
                    var deeper = Find(c);
                    if (deeper != null) return deeper;
                }
                return null;
            }
            Find(Current)?.ScrollToVerticalOffset(y);
        }

        /// <summary>Big screen: the whole screen (over the taskbar) with everything bigger, for a TV. Y on the controller.</summary>
        public void SetBigScreen(bool on)
        {
            if (on == BigScreen) return;
            BigScreen = on;
            if (on)
            {
                normalState = WindowState;
                normalBounds = new Rect(Left, Top, Width, Height);
                var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                var px = System.Windows.Forms.Screen.FromHandle(hwnd).Bounds;
                var m = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
                var tl = m.Transform(new Point(px.Left, px.Top));
                var br = m.Transform(new Point(px.Right, px.Bottom));
                WindowState = WindowState.Normal;
                Left = tl.X; Top = tl.Y; Width = br.X - tl.X; Height = br.Y - tl.Y;
                Frame.BorderThickness = new Thickness(0);
                var scale = Math.Max(1.0, Math.Min(1.35, Math.Min(Width / 1320.0, Height / 800.0)));
                Root.LayoutTransform = new ScaleTransform(scale, scale);
                Log.Write($"big screen on ({scale:0.00}x)");
            }
            else
            {
                Root.LayoutTransform = Transform.Identity;
                Frame.BorderThickness = new Thickness(1);
                Left = normalBounds.Left; Top = normalBounds.Top; Width = normalBounds.Width; Height = normalBounds.Height;
                WindowState = normalState;
                Log.Write("big screen off");
            }
            padHints.Visibility = Pad.Active || BigScreen ? Visibility.Visible : Visibility.Collapsed;
            if (Current?.Key == "settings") Current.Refresh();
        }

        // The buttons, at the bottom, while the controller is in use or in big screen.
        FrameworkElement PadHints()
        {
            UIElement Hint(string button, string colour, string what)
            {
                var badge = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Background = Ui.B(colour), Margin = new Thickness(0, 0, 7, 0),
                                         Child = new TextBlock { Text = button, FontSize = button.Length > 1 ? 8.5 : 11.5, FontWeight = FontWeights.Bold, Foreground = Ui.B("#FFFFFF"),
                                                                 HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
                return Ui.Row(0, badge, Ui.T(what, 12.5, Ui.Soft)).M(0, 0, 22, 0);
            }
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            row.Children.Add(Hint("A", "#3E9B4F", "Select"));
            row.Children.Add(Hint("B", "#B8342C", "Back"));
            row.Children.Add(Hint("LB", "#3A3434", "RB  Tabs"));
            row.Children.Add(Hint("Y", "#B8922C", "Big screen"));
            row.Children.Add(Hint("☰", "#3A3434", "Account"));
            row.Children.Add(Hint("⧉", "#3A3434", "Notifications"));
            padHints = new Border
            {
                Child = row, Padding = new Thickness(18, 8, 0, 8), Margin = new Thickness(0, 0, 0, 14), CornerRadius = new CornerRadius(20),
                Background = Ui.B("#F0181214"), BorderBrush = Ui.B(Ui.Line2), BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false,
                Visibility = Visibility.Collapsed,
            };
            Panel.SetZIndex(padHints, 9000);
            return padHints;
        }

        /// <summary>Removes the card shown by ShowCard (if any).</summary>
        public void CloseCard()
        {
            if (cardHost == null) return;
            Root.Children.Remove(cardHost);
            cardHost = null;
        }

        /// <summary>True while a card is up (pages use it to hold back their own pop-ups).</summary>
        public bool CardOpen => cardHost != null;

        // ===================================================================================== navigation
        /// <summary>Opens a page by key: home, library, game, news, community, settings or profile. "focus" is a news item id to scroll to.</summary>
        public void Navigate(string key, string focus = null)
        {
            if (!pages.TryGetValue(key, out var page)) return;
            if (page is NewsPage np) np.FocusId = focus;
            Show(page);
        }

        /// <summary>A test build's shortcut handed over to us ("--play blackthorn-pc"): open its page and start it with a
        /// launch ticket, if they may (PlayPc checks the role). An update waiting doesn't stop it: the installed build
        /// starts, and the page says the new one is out.</summary>
        public async void TakePlayRequest()
        {
            // PlayRequest is a hand-over file/slot written by a second launcher start (--play); null when there is nothing waiting.
            var key = PlayRequest.Take();
            if (key != null && key.StartsWith("open:")) { await OpenRequest(key.Substring(5)); return; }   // a taskbar task or desktop shortcut
            var g = key != null ? State.Find(key) : null;
            if (g == null || !g.Entry.IsPc) return;
            Log.Write("play request from " + key + "'s shortcut");
            OpenGame(g.Key);
            if (State.Running != null && !State.Running.HasExited) return;   // (already playing)
            // Offline and Update still play the installed copy: the shortcut should start the game, not nag about updates.
            var a = State.ActionFor(g);
            if (a.Kind == ActionKind.Play || a.Kind == ActionKind.Update || a.Kind == ActionKind.Offline)
            {
                if (await State.PlayPc(g) && a.Kind == ActionKind.Update && State.Builds.TryGetValue(g.Key, out var b))
                    State.Toast($"{g.Name} {b.Version} is out: update it when you're done.");
            }
            else if (a.Kind == ActionKind.SignIn) State.Toast($"Sign in with Discord to play {g.Name}'s test build.");
        }

        /// <summary>Opens a game's page on a tab (overview, gallery, news, build...). A family key opens that family's starting edition.</summary>
        public void OpenGame(string key, string tab = "overview")
        {
            var gp = (GamePage)pages["game"];
            if (State.Find(key) == null && State.FindFamily(key) is GameFamily f) key = State.EditionFor(f)?.Key ?? key;   // a game, not one edition of it
            gp.Open(key, tab);
            Show(gp);
        }

        // The one place pages are swapped: tell the old page it is hidden, put the new one in, then update backdrop, music,
        // the highlighted tab and the Discord status. A game page highlights LIBRARY.
        void Show(Page page)
        {
            CloseLightbox();
            var old = Current;
            old?.Hidden();
            Current = page;
            pageHost.Children.Clear();
            pageHost.Children.Add(page);
            if (Ui.Motion && old != null) pageHost.BeginAnimation(OpacityProperty, new DoubleAnimation(0.35, 1, TimeSpan.FromMilliseconds(220)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
            ShowBackdrop(page);
            Sound.Music(page.Music);
            if (old != null) Sound.Play("page");
            page.Shown();
            foreach (var kv in nav) kv.Value.Tag = kv.Key == (page.Key == "game" ? "library" : page.Key) ? "on" : null;
            UpdateTopBar();
            RefreshPresence();
        }

        /// <summary>"Looking at Blackthorn (PC test build)" and so on, on their Discord profile.</summary>
        public void RefreshPresence()
        {
            var page = Current;
            if (page == null) return;
            State.SetPresencePage(page.Key == "game" ? $"Looking at {PresenceName(State.Find(((GamePage)page).GameKey))}"
                : page.Key == "home" ? "On the home page" : page.Key == "library" ? "Browsing the library" : page.Key == "news" ? "Reading the news"
                : page.Key == "community" ? "On the community page" : page.Key == "inbox" ? "Reading their notifications" : page.Key == "profile" ? "Looking at their profile" : "In the settings");
        }

        string PresenceName(Game g) => g == null ? null : State.FamilyOf(g)?.Many == true ? $"{g.Name} ({g.Entry.Edition})" : g.Name;

        /// <summary>Applies a page's look (theme, video, picture, darkness, veins). Ignored if that page is no longer the open one,
        /// because a page may ask after its picture loads, by which time the player may have moved on.</summary>
        public void ShowBackdrop(Page page)
        {
            if (page != Current) return;
            backdrop.SetTheme(page.Theme);
            backdrop.ShowVideo(page.Video);
            backdrop.Show(page.BackdropImage, page.Darkness, page.Veins);
        }

        /// <summary>Settings > Reduce motion: still the backdrop and the animations.</summary>
        public void SetMotion(bool on)
        {
            Ui.Motion = on;
            backdrop.SetMotion(on);
        }

        // ===================================================================================== the top bar
        // The window has no Windows title bar (WindowChrome), so the bar also holds minimise/maximise/close. Controls on it must be
        // marked hit-testable in the chrome, or Windows treats the click as a window drag.
        FrameworkElement TopBar()
        {
            var bar = new Grid { Background = new LinearGradientBrush(Color.FromArgb(0xE6, 11, 8, 9), Color.FromArgb(0x00, 11, 8, 9), 90) };
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            bar.ColumnDefinitions.Add(new ColumnDefinition());
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var brand = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(22, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            brand.Children.Add(new Image { Source = Images.Bundled("emblem.png"), Width = 38, Height = 38, OpacityMask = Ui.RoundMask() });
            var word = new TextBlock { FontFamily = Ui.Elite, FontSize = 21, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 2, 0, 0) };
            word.Inlines.Add(new System.Windows.Documents.Run("Parasite") { Foreground = Ui.B(Ui.Text) });
            word.Inlines.Add(new System.Windows.Documents.Run("GAMES") { Foreground = Ui.B(Ui.RedHi) });
            brand.Children.Add(word);
            bar.Children.Add(brand);

            var tabs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(34, 0, 0, 0) };
            foreach (var (k, label) in new[] { ("home", "HOME"), ("library", "LIBRARY"), ("news", "NEWS"), ("community", "COMMUNITY") })
            {
                var b = Ui.Btn("NavButton", label, () => Navigate(k));
                b.Height = 64;
                WindowChrome.SetIsHitTestVisibleInChrome(b, true);
                nav[k] = b;
                if (k == "news")
                {
                    newsBadgeText = Ui.T("", 10, "#FFFFFF", bold: true);
                    newsBadge = new Border { Background = Ui.B(Ui.Red), CornerRadius = new CornerRadius(8), Padding = new Thickness(5, 0, 5, 1), MinWidth = 16,
                                             Child = newsBadgeText, Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(-12, -14, 0, 0) };
                    newsBadgeText.HorizontalAlignment = HorizontalAlignment.Center;
                    tabs.Children.Add(b);
                    tabs.Children.Add(newsBadge);
                }
                else tabs.Children.Add(b);
            }
            Grid.SetColumn(tabs, 1);
            bar.Children.Add(tabs);

            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
            // the launcher's own update
            updateText = Ui.T("", 12.5, Ui.Text);
            var updateBtn = Ui.Btn("LinkButton", Ui.T("Update now", 12, "#FFFFFF", bold: true), UpdateLauncher);
            System.Windows.Automation.AutomationProperties.SetName(updateBtn, "Update now");
            updateBanner = new Border
            {
                Margin = new Thickness(0, 16, 12, 0), Height = 34, CornerRadius = new CornerRadius(Ui.RS), Background = Ui.B("#E62A1012"), BorderBrush = Ui.B("#8A2C26"),
                BorderThickness = new Thickness(1), Padding = new Thickness(10, 0, 4, 0), Visibility = Visibility.Collapsed,
                Child = Ui.Row(6, updateText.M(0, 0, 0, 0), updateBtn),
            };
            ((StackPanel)updateBanner.Child).VerticalAlignment = VerticalAlignment.Center;
            WindowChrome.SetIsHitTestVisibleInChrome(updateBanner, true);
            right.Children.Add(updateBanner);
            // a download going
            downloadText = Ui.T("", 12.5);
            downloadFill = new Border { Height = 3, Background = Ui.B(Ui.RedHi), HorizontalAlignment = HorizontalAlignment.Left, Width = 0, VerticalAlignment = VerticalAlignment.Bottom, CornerRadius = new CornerRadius(1.5), Margin = new Thickness(0, 0, 0, 3) };
            downloadChip = new Border
            {
                Margin = new Thickness(0, 16, 12, 0), Height = 34, CornerRadius = new CornerRadius(Ui.RS), Background = Ui.B("#E6181214"), BorderBrush = Ui.B(Ui.Line2),
                BorderThickness = new Thickness(1), Padding = new Thickness(10, 0, 10, 0), Visibility = Visibility.Collapsed, Cursor = Cursors.Hand, Width = 190,
                Child = new Grid { Children = { Ui.Row(8, Ui.Glyph("", 12, Ui.Red), downloadText), downloadFill } },
            };
            ((StackPanel)((Grid)downloadChip.Child).Children[0]).VerticalAlignment = VerticalAlignment.Center;
            downloadChip.MouseLeftButtonUp += (s, e) => { var k = State.JobGame ?? State.BgGame; if (k != null) OpenGame(k); };
            WindowChrome.SetIsHitTestVisibleInChrome(downloadChip, true);
            right.Children.Add(downloadChip);
            // the account
            accountChip = Ui.Btn("LinkButton", null, ToggleAccount, "Your accounts");
            accountChip.Margin = new Thickness(0, 14, 6, 0);
            accountChip.Height = 36;
            System.Windows.Automation.AutomationProperties.SetName(accountChip, "Accounts");
            WindowChrome.SetIsHitTestVisibleInChrome(accountChip, true);
            right.Children.Add(accountChip);
            Button mute = null;
            mute = Ui.Btn("LinkButton", Ui.Glyph(State.Settings.Muted ? "" : "", 15, Ui.Soft), () =>
            {
                State.Settings.Muted = !State.Settings.Muted;
                State.Settings.Save();
                Sound.SetMuted(State.Settings.Muted);
                mute.Content = Ui.Glyph(State.Settings.Muted ? "" : "", 15, Ui.Soft);
                State.Toast(State.Settings.Muted ? "Sound off." : "Sound on.");
            }, "Music and sounds on or off");
            mute.Margin = new Thickness(0, 14, 0, 0);
            mute.Height = 36;
            mute.Width = 40;
            System.Windows.Automation.AutomationProperties.SetName(mute, "Mute");
            WindowChrome.SetIsHitTestVisibleInChrome(mute, true);
            right.Children.Add(mute);
            // the notification inbox: a bell with the unread count (1.6)
            inboxBadgeText = Ui.T("", 9.5, "#FFFFFF", bold: true);
            inboxBadgeText.HorizontalAlignment = HorizontalAlignment.Center;
            inboxBadge = new Border { Background = Ui.B(Ui.Red), CornerRadius = new CornerRadius(7), Padding = new Thickness(4, 0, 4, 1), MinWidth = 14,
                                      Child = inboxBadgeText, Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Right,
                                      VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 2, 0), IsHitTestVisible = false };
            var bellBox = new Grid { Width = 40, Height = 36 };
            var bellGlyph = Ui.Glyph("", 15, Ui.Soft);
            bellGlyph.HorizontalAlignment = HorizontalAlignment.Center;
            bellGlyph.VerticalAlignment = VerticalAlignment.Center;
            bellBox.Children.Add(bellGlyph);
            bellBox.Children.Add(inboxBadge);
            var bell = Ui.Btn("LinkButton", bellBox, () => Navigate("inbox"), "Notifications");
            bell.Margin = new Thickness(0, 14, 2, 0);
            bell.Height = 36;
            bell.Width = 40;
            System.Windows.Automation.AutomationProperties.SetName(bell, "Notifications");
            WindowChrome.SetIsHitTestVisibleInChrome(bell, true);
            nav["inbox"] = bell;
            right.Children.Add(bell);
            var gear = Ui.Btn("LinkButton", Ui.Glyph("", 15, Ui.Soft), () => Navigate("settings"), "Settings");
            gear.Margin = new Thickness(0, 14, 10, 0);
            gear.Height = 36;
            gear.Width = 40;
            System.Windows.Automation.AutomationProperties.SetName(gear, "Settings");
            WindowChrome.SetIsHitTestVisibleInChrome(gear, true);
            nav["settings"] = gear;
            right.Children.Add(gear);
            foreach (var (glyph, tip, act, style) in new (string, string, Action, string)[]
            {
                ("", "Minimise", () => WindowState = WindowState.Minimized, "WinButton"),
                ("", "Maximise", () => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized, "WinButton"),
                ("", "Close", Close, "CloseButton"),
            })
            {
                var b = Ui.Btn(style, glyph, act, tip);
                WindowChrome.SetIsHitTestVisibleInChrome(b, true);
                if (tip == "Maximise") maxButton = b;
                right.Children.Add(b);
            }
            Grid.SetColumn(right, 2);
            bar.Children.Add(right);

            accountPopup = new Popup
            {
                PlacementTarget = accountChip, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true,
                PopupAnimation = PopupAnimation.Fade, HorizontalOffset = -250, VerticalOffset = 8,
            };
            return bar;
        }

        // Refreshes everything on the bar that depends on state: the news badge, the update banner, the download chip, the account chip.
        void UpdateTopBar()
        {
            var unread = State.UnreadNews;
            newsBadge.Visibility = unread > 0 && Current?.Key != "news" ? Visibility.Visible : Visibility.Collapsed;
            newsBadgeText.Text = unread > 9 ? "9+" : unread.ToString();
            var inboxUnread = State.UnreadInbox;
            inboxBadge.Visibility = inboxUnread > 0 ? Visibility.Visible : Visibility.Collapsed;
            inboxBadgeText.Text = inboxUnread > 9 ? "9+" : inboxUnread.ToString();
            updateBanner.Visibility = State.LauncherUpdate != null && !selfTest ? Visibility.Visible : Visibility.Collapsed;
            if (State.LauncherUpdate != null) updateText.Text = $"Launcher {State.LauncherUpdate.Version} is out.";
            UpdateDownloadChip();
            // the account chip: who's signed in (or a way to)
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            if (State.Api.Token == null)
            {
                sp.Children.Add(new Border
                {
                    Background = Ui.B(Ui.Discord), CornerRadius = new CornerRadius(Ui.RS), Padding = new Thickness(12, 6, 12, 7),
                    Child = Ui.IconText("", State.SigningIn ? "Waiting for your browser…" : "Sign in with Discord", 12.5, "#FFFFFF"),
                });
            }
            else
            {
                var user = State.Me.Obj("user");
                sp.Children.Add(AvatarCircle(user.Str("avatar"), 30));
                sp.Children.Add(Ui.Stack(Ui.T(user.Str("name", "Signed in"), 13, Ui.Text, bold: true), Ui.T(RoleLabel(), 10, RoleColour(), Ui.Oswald)).M(9, -1, 4, 0));
                sp.Children.Add(Ui.Glyph("", 9, Ui.Dim).M(4, 2));
            }
            accountChip.Content = sp;
            if (tray != null) tray.Status = $"ParasiteGames{(State.JobGame != null ? " · downloading" : "")}";
        }

        // The chip shows a foreground job, or a background pre-download of an update (dimmer, with a tooltip). Click goes to that game.
        void UpdateDownloadChip()
        {
            var bg = State.JobGame == null && State.BgGame != null;
            var g = State.JobGame != null ? State.Find(State.JobGame) : bg ? State.Find(State.BgGame) : null;
            downloadChip.Visibility = g != null ? Visibility.Visible : Visibility.Collapsed;
            if (g == null) return;
            var p = bg ? State.BgProgress : State.JobProgress;
            var f = p != null && p.Total > 0 ? Math.Min(1, (double)p.Done / p.Total) : 0;
            downloadChip.ToolTip = bg ? "Downloading the new build in the background: Update then installs it in seconds" : null;
            downloadChip.Opacity = bg ? 0.8 : 1;
            downloadText.Text = p?.Stage == "install" ? $"{g.Name}: installing…" : p?.Stage == "verify" ? $"{g.Name}: checking…"
                : bg ? $"{g.Name} update · {f * 100:0}%" : $"{g.Name} · {f * 100:0}%";
            downloadFill.Width = (downloadChip.Width - 22) * (p?.Stage == "install" ? 1 : f);
        }

        // The small line under the player's name. "OFFLINE" in the tester label means the bot can't be reached but the last check was recent enough.
        string RoleLabel()
        {
            var a = State.Access();
            return a == AccessLevel.Tester || a == AccessLevel.TesterOffline ? (State.Me.Bool("staff") ? "STAFF · TESTER ACCESS" : "BLACKTHORN TESTER") + (a == AccessLevel.TesterOffline ? " · OFFLINE" : "")
                : a == AccessLevel.NotTester ? (State.Me.Bool("staff") ? "STAFF" : "MEMBER") : a == AccessLevel.NotMember ? "NOT IN THE SERVER" : "OFFLINE";
        }

        string RoleColour()
        {
            var a = State.Access();
            return a == AccessLevel.Tester || a == AccessLevel.TesterOffline ? "#FF6A60" : a == AccessLevel.NotTester ? "#7BD08F" : a == AccessLevel.NotMember ? "#C9A88A" : Ui.Soft;
        }

        /// <summary>A round picture (loaded in the background; a dark disc until it arrives). Used for Discord avatars.</summary>
        public static FrameworkElement AvatarCircle(string url, double size)
        {
            var grid = new Grid { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
            grid.Children.Add(new System.Windows.Shapes.Ellipse { Fill = Ui.B(Ui.Panel2) });
            var pic = new System.Windows.Shapes.Ellipse();
            grid.Children.Add(pic);
            if (!string.IsNullOrEmpty(url)) Fill(pic, url);
            return grid;
        }

        // async void is fine here: it is a fire-and-forget "paint when ready" and Images.Get never throws.
        static async void Fill(System.Windows.Shapes.Ellipse e, string url)
        {
            var img = await Images.Get(url, 96);
            if (img != null) e.Fill = new ImageBrush(img) { Stretch = Stretch.UniformToFill };
        }

        // ===================================================================================== accounts
        // The account chip: signed out it starts the Discord sign-in at once; signed in it opens/closes the account menu.
        void ToggleAccount()
        {
            if (State.Api.Token == null) { _ = State.DoSignIn(); return; }
            accountPopup.Child = new Border
            {
                Width = 370, Background = Ui.B("#FA181214"), BorderBrush = Ui.B(Ui.Line2), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(Ui.RM),
                Padding = new Thickness(20, 18, 20, 18), Child = AccountPanel(compact: true), Effect = new DropShadowEffect { BlurRadius = 30, ShadowDepth = 6, Opacity = 0.6 },
                Margin = new Thickness(0, 0, 12, 12),
            };
            accountPopup.IsOpen = !accountPopup.IsOpen;
        }

        /// <summary>Opens the account menu (the profile page's Link Roblox button).</summary>
        public void OpenAccountMenu() { if (accountPopup != null && !accountPopup.IsOpen) ToggleAccount(); }

        /// <summary>Discord and Roblox: who's signed in and linked, and the buttons to change it (the account menu and Settings).</summary>
        public FrameworkElement AccountPanel(bool compact)
        {
            var sp = new StackPanel();
            void Close() { if (compact) accountPopup.IsOpen = false; }
            if (State.Api.Token == null)
            {
                sp.Children.Add(Ui.T("Sign in with Discord to unlock the Blackthorn PC test (for testers) and to link your Roblox account.", 13, Ui.Soft, wrap: true).M(0, 0, 0, 12));
                var b = Ui.Btn("DiscordButton", Ui.IconText("", State.SigningIn ? "Waiting for your browser…  (cancel)" : "Sign in with Discord", 13, "#FFFFFF"), async () => await State.DoSignIn());
                b.HorizontalAlignment = HorizontalAlignment.Left;
                b.Padding = new Thickness(18, 0, 18, 0);
                sp.Children.Add(b);
                return sp;
            }
            var user = State.Me.Obj("user");
            var discord = new DockPanel();
            var av = AvatarCircle(user.Str("avatar"), 46);
            DockPanel.SetDock(av, Dock.Left);
            discord.Children.Add(av);
            discord.Children.Add(Ui.Stack(Ui.T(user.Str("name", "Signed in"), 15, Ui.Text, bold: true),
                                          new Border { CornerRadius = new CornerRadius(999), Padding = new Thickness(8, 1, 8, 2), Background = Ui.B("#3A1413"), HorizontalAlignment = HorizontalAlignment.Left,
                                                       Margin = new Thickness(0, 4, 0, 0), Child = Ui.T(RoleLabel(), 10.5, RoleColour(), Ui.Oswald) }).M(12, 2));
            sp.Children.Add(Ui.Label("Discord").M(0, 0, 0, 10));
            sp.Children.Add(discord);
            sp.Children.Add(Ui.Row(8,
                Ui.Btn("SmallButton", "MY PROFILE", () => { Close(); Navigate("profile"); }),
                Ui.Btn("SmallButton", "CHECK ACCESS", async () => { await State.CheckMe(); State.Toast(State.Online ? "Checked: " + RoleLabel().ToLowerInvariant() + "." : "Can't reach ParasiteGames right now."); }),
                Ui.Btn("SmallButton", "SIGN OUT", async () => { Close(); await State.SignOut(); })).M(0, 12));
            sp.Children.Add(Ui.Divider(16, 14));
            sp.Children.Add(Ui.Label("Roblox").M(0, 0, 0, 10));
            var linked = State.Me.Obj("roblox");
            if (linked != null)
            {
                var row = new DockPanel();
                var head = new Grid { Width = 46, Height = 46 };
                head.Children.Add(new System.Windows.Shapes.Ellipse { Fill = Ui.B(Ui.Panel2) });
                var pic = new System.Windows.Shapes.Ellipse();
                head.Children.Add(pic);
                Headshot(pic, linked.Str("id"));
                DockPanel.SetDock(head, Dock.Left);
                row.Children.Add(head);
                row.Children.Add(Ui.Stack(Ui.T(linked.Str("display") ?? linked.Str("name"), 15, Ui.Text, bold: true), Ui.T($"@{linked.Str("name")} · linked", 12, Ui.Soft)).M(12, 4));
                sp.Children.Add(row);
                sp.Children.Add(Ui.Row(8, Ui.Btn("SmallButton", "PROFILE", () => State.OpenUrl($"https://www.roblox.com/users/{linked.Str("id")}/profile")),
                                       Ui.Btn("SmallButton", "UNLINK", async () => { Close(); await State.Unlink(); })).M(0, 12));
            }
            else
            {
                var conn = State.Me.Obj("discord_roblox");
                sp.Children.Add(Ui.T(State.RobloxWaiting ? "Finish signing in to Roblox in your browser…" : "Not linked. Linking gives you Verified Player and your game roles in the server, just like /link.",
                                     12.5, Ui.Soft, wrap: true));
                var buttons = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
                if (State.RobloxWaiting) buttons.Children.Add(Ui.Btn("SmallButton", "STOP WAITING", State.StopWaitingForRoblox).M(0, 0, 8, 6));
                else
                {
                    if (conn != null) buttons.Children.Add(Ui.Btn("SmallButton", $"LINK @{conn.Str("name").ToUpperInvariant()}", async () => await State.LinkViaDiscord()).M(0, 0, 8, 6));
                    if (State.Me.Bool("roblox_oauth")) buttons.Children.Add(Ui.Btn("SmallButton", "SIGN IN WITH ROBLOX", async () => await State.LinkViaRoblox()).M(0, 0, 8, 6));
                    if (conn == null && !State.Me.Bool("roblox_oauth"))
                        sp.Children.Add(Ui.T("Connect Roblox to Discord first (User Settings → Connections → Roblox), then sign out and in here.", 12, Ui.Dim, wrap: true).M(0, 8));
                }
                sp.Children.Add(buttons);
            }
            return sp;
        }

        // The linked Roblox account's headshot: ask Roblox for its address, then load it.
        static async void Headshot(System.Windows.Shapes.Ellipse e, string id)
        {
            var url = await RobloxInfo.Headshot(id);
            var img = await Images.Get(url, 96);
            if (img != null) e.Fill = new ImageBrush(img) { Stretch = Stretch.UniformToFill };
        }

        // ===================================================================================== over the page
        UIElement Toast()
        {
            toast = new Border
            {
                VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 70, 24, 0), MaxWidth = 440,
                Background = Ui.B("#F7201819"), BorderBrush = Ui.B(Ui.Line2), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(Ui.RM - 4),
                Padding = new Thickness(16, 11, 16, 12), Opacity = 0, IsHitTestVisible = false, Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Opacity = 0.6 },
                Child = Ui.T("", 13.5, Ui.Text, wrap: true),
            };
            return toast;
        }

        // A short message in the corner. The time on screen grows with the text length (at least 4 s); a new toast replaces the old.
        void ShowToast(string text)
        {
            ((TextBlock)toast.Child).Text = text;
            toast.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(160)));
            toastTimer?.Stop();
            toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Max(4, text.Length / 14.0)) };
            toastTimer.Tick += (s, e) => { toastTimer.Stop(); toast.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(400))); };
            toastTimer.Start();
        }

        // the picture viewer (the "lightbox"): a full-window overlay with previous/next, Esc to close
        List<GalleryItem> lbItems;
        int lbIndex;
        Image lbImage;
        TextBlock lbCaption;

        ImageSource lbDirect;   // a picture already in hand, for items with no address of their own

        /// <summary>Shows the pictures full-window, starting at "index". Left/Right/Esc work from the keyboard.</summary>
        /// <param name="direct">Used when an item has no Full address (for example a bundled picture).</param>
        public void ShowLightbox(List<GalleryItem> items, int index, ImageSource direct = null)
        {
            if (items.Count == 0) return;
            CloseLightbox();
            lbItems = items;
            lbDirect = direct;
            lbIndex = Math.Max(0, index);
            lightbox = new Grid { Background = Ui.B("#F50B0809") };
            lbImage = new Image { Stretch = Stretch.Uniform, Margin = new Thickness(90, 70, 90, 70) };
            RenderOptions.SetBitmapScalingMode(lbImage, BitmapScalingMode.HighQuality);
            lightbox.Children.Add(lbImage);
            lbCaption = Ui.T("", 13, Ui.Soft);
            lbCaption.HorizontalAlignment = HorizontalAlignment.Center;
            lbCaption.VerticalAlignment = VerticalAlignment.Bottom;
            lbCaption.Margin = new Thickness(0, 0, 0, 28);
            lightbox.Children.Add(lbCaption);
            var prev = Ui.Btn("GhostButton", Ui.Glyph("", 18), () => LightboxKey(Key.Left), "Previous");
            prev.HorizontalAlignment = HorizontalAlignment.Left; prev.Margin = new Thickness(20, 0, 0, 0); prev.Width = 56;
            var next = Ui.Btn("GhostButton", Ui.Glyph("", 18), () => LightboxKey(Key.Right), "Next");
            next.HorizontalAlignment = HorizontalAlignment.Right; next.Margin = new Thickness(0, 0, 20, 0); next.Width = 56;
            var close = Ui.Btn("CloseButton", "", CloseLightbox, "Close");
            close.HorizontalAlignment = HorizontalAlignment.Right; close.VerticalAlignment = VerticalAlignment.Top; close.Margin = new Thickness(0, 14, 14, 0);
            if (items.Count > 1) { lightbox.Children.Add(prev); lightbox.Children.Add(next); }
            lightbox.Children.Add(close);
            lightbox.MouseLeftButtonUp += (s, e) => { if (e.OriginalSource == lightbox) CloseLightbox(); };
            Root.Children.Add(lightbox);
            Ui.Animate(lightbox, OpacityProperty, 1, 200);
            ShowLightboxItem();
            Focus();
        }

        // Loads the current picture. Testers-only pictures are fetched with the session token (NeedsSession); the rest need none.
        async void ShowLightboxItem()
        {
            var index = lbIndex;
            var image = lbImage;
            var it = lbItems[index];
            lbCaption.Text = (it.Caption ?? "") + (lbItems.Count > 1 ? $"    {index + 1} / {lbItems.Count}" : "");
            var source = it.Full == null ? lbDirect : await Images.Get(it.Full, 0, it.NeedsSession ? State.Api.Token : null);
            // Quick Left/Right presses can finish out of order: a picture that arrives after the viewer has moved on
            // (another index, or a new viewer) is dropped, so a slow earlier one never covers the current one.
            if (index != lbIndex || image != lbImage) return;
            lbImage.Source = source;
        }

        // Esc closes; Left/Right step through, wrapping round at the ends.
        void LightboxKey(Key k)
        {
            if (lightbox == null) return;
            if (k == Key.Escape) { CloseLightbox(); return; }
            lbIndex = (lbIndex + (k == Key.Left ? -1 : 1) + lbItems.Count) % lbItems.Count;
            ShowLightboxItem();
        }

        /// <summary>Closes the picture viewer (if open).</summary>
        public void CloseLightbox()
        {
            if (lightbox == null) return;
            Root.Children.Remove(lightbox);
            lightbox = null;
        }

        /// <summary>True while the picture viewer is up.</summary>
        public bool LightboxOpen => lightbox != null;

        /// <summary>Shows the test-build terms. Returns true only when the player ticked "I agree" and pressed OK (always false when readOnly).</summary>
        public bool ShowTerms(GameEntry e, bool readOnly)
        {
            var dlg = new TermsWindow($"{e.Name} ({e.Subtitle})", e.Terms) { Owner = this };
            if (readOnly) dlg.ReadOnlyMode();
            return dlg.ShowDialog() == true && !readOnly;
        }

        /// <summary>The start-up reveal: the studio's mark fades up out of the dark with its veins glowing, then the launcher.</summary>
        /// <summary>The start-up screen (the self-test also shows it once, for its picture).</summary>
        internal void Splash()
        {
            // 1.8, the website's look: the gate (Blackthorn's key art) rises out of the dark behind the studio's mark, the
            // wordmark, a thin red line drawing in under it, and the website's line. Reduce motion shows it all at once.
            splash = new Grid { Background = Ui.B(Ui.Ink) };
            var art = new Image { Source = Images.Bundled("hero_default.jpg", 1600), Stretch = Stretch.UniformToFill, Opacity = 0, RenderTransformOrigin = new Point(0.5, 0.5) };
            var artZoom = new ScaleTransform(1.08, 1.08);
            art.RenderTransform = artZoom;
            splash.Children.Add(art);
            splash.Children.Add(new System.Windows.Shapes.Rectangle
            {
                Fill = new RadialGradientBrush(new GradientStopCollection
                {
                    new GradientStop(Color.FromArgb(0x99, 11, 8, 9), 0), new GradientStop(Color.FromArgb(0xF2, 11, 8, 9), 1),
                }) { RadiusX = 0.7, RadiusY = 0.8 },
            });
            var mark = new Image { Source = Images.Bundled("emblem_large.png"), Width = 170, Height = 170, RenderTransformOrigin = new Point(0.5, 0.5), Opacity = 0, OpacityMask = Ui.RoundMask() };
            var glow = new DropShadowEffect { Color = Color.FromRgb(0xDC, 0x2A, 0x22), BlurRadius = 0, ShadowDepth = 0, Opacity = 0.55 };
            mark.Effect = glow;
            var sc = new ScaleTransform(0.94, 0.94);
            mark.RenderTransform = sc;
            var word = new TextBlock { FontFamily = Ui.Elite, FontSize = 40, HorizontalAlignment = HorizontalAlignment.Center, Opacity = 0, Margin = new Thickness(0, 20, 0, 0) };
            word.Inlines.Add(new System.Windows.Documents.Run("Parasite") { Foreground = Ui.B(Ui.Text) });
            word.Inlines.Add(new System.Windows.Documents.Run("GAMES") { Foreground = Ui.B(Ui.RedHi) });
            var line = new Border { Height = 2, Width = 0, Background = Ui.B(Ui.RedHi), CornerRadius = new CornerRadius(1), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 16, 0, 14) };
            var motto = Ui.T(Ui.Spaced("Games that get under your skin"), 12, Ui.Soft, Ui.Oswald);
            motto.HorizontalAlignment = HorizontalAlignment.Center;
            motto.Opacity = 0;
            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Children = { mark, word, line, motto } };
            splash.Children.Add(sp);
            Root.Children.Add(splash);
            if (!Ui.Motion) { art.Opacity = 0.5; mark.Opacity = word.Opacity = motto.Opacity = 1; line.Width = 180; sc.ScaleX = sc.ScaleY = 1; }
            else
            {
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                art.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 0.5, TimeSpan.FromMilliseconds(1400)) { EasingFunction = ease });
                artZoom.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.08, 1.0, TimeSpan.FromMilliseconds(2600)) { EasingFunction = ease });
                artZoom.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.08, 1.0, TimeSpan.FromMilliseconds(2600)) { EasingFunction = ease });
                mark.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(500)));
                sc.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.94, 1, TimeSpan.FromMilliseconds(1700)) { EasingFunction = ease });
                sc.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.94, 1, TimeSpan.FromMilliseconds(1700)) { EasingFunction = ease });
                glow.BeginAnimation(DropShadowEffect.BlurRadiusProperty, new DoubleAnimation(0, 36, TimeSpan.FromMilliseconds(1500)) { AutoReverse = true });
                word.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(600)) { BeginTime = TimeSpan.FromMilliseconds(450) });
                line.BeginAnimation(WidthProperty, new DoubleAnimation(0, 180, TimeSpan.FromMilliseconds(700)) { BeginTime = TimeSpan.FromMilliseconds(800), EasingFunction = ease });
                motto.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(600)) { BeginTime = TimeSpan.FromMilliseconds(1150) });
            }
            var hold = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2300) };
            void End()
            {
                hold.Stop();
                if (splash == null) return;
                var s = splash;
                splash = null;
                var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(450));
                fade.Completed += (o, x) => Root.Children.Remove(s);
                s.IsHitTestVisible = false;
                s.BeginAnimation(OpacityProperty, fade);
            }
            hold.Tick += (s, e) => End();
            splash.MouseLeftButtonUp += (s, e) => End();
            hold.Start();
        }

        // ===================================================================================== closing, the tray, updating
        // The window's X: normally hides to the tray (so downloads carry on). A real quit (tray menu) asks first if a download is
        // running, then cancels the jobs, which keep their partial files so the next start resumes where they stopped.
        void OnClosing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (!quitting && !selfTest && State.Settings.CloseToTray && tray != null)
            {
                e.Cancel = true;
                Hide();
                if (!trayNoted) { trayNoted = true; tray.Note("ParasiteGames is still here", State.JobGame != null ? "Your download carries on. Open it from the tray icon." : "Open it again from the tray icon; quit from its menu."); }
                return;
            }
            if (State.Job != null && !selfTest &&
                MessageBox.Show(this, "A download is still going. Quit anyway? It carries on where it stopped next time.", "ParasiteGames",
                                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            {
                e.Cancel = true;
                quitting = false;
                return;
            }
            State.Job?.Cancel();
            State.BgJob?.Cancel();
            State.Discord?.Dispose();
            tray?.Dispose();
            tray = null;
        }

        /// <summary>Brings the window back from the tray or from minimised, and to the front.</summary>
        public void ShowFromTray()
        {
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
        }

        /// <summary>Downloads and runs the launcher's own update (the banner's "Update now"). On success the installer takes over and this process exits.</summary>
        public async void UpdateLauncher()
        {
            if (State.LauncherUpdate == null) return;
            updateText.Text = "Downloading the update…";
            var ok = await State.UpdateLauncher(new Progress<Progress>(p =>
                updateText.Text = p.Stage == "download" && p.Total > 0 ? $"Downloading the update · {100.0 * p.Done / p.Total:0}%" : "Checking the update…"));
            if (ok) { quitting = true; tray?.Dispose(); tray = null; Application.Current.Shutdown(); }
            else updateText.Text = "The update didn't download.";
        }
    }
}
