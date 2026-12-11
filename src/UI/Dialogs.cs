using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using ParasiteGames.Launcher.Core;

// Dialogs.cs: the "cards" that sit over the window and wait for an answer (they are not separate OS windows).
// Each method builds its controls and hands the finished card to MainWindow.ShowCard; CloseCard removes it.
// Buttons that talk to the bot disable themselves while the request runs, so a double click can't send twice.
namespace ParasiteGames.Launcher.UI
{
    /// <summary>The cards that sit over the window and wait for an answer: a crash to send, the feedback form.</summary>
    public static class Dialogs
    {
        // The shared look of a card: dark, 640 px wide, centred, with a short coloured bar at the top left.
        // The bar's colour says what kind of card it is (red: a problem, green: set-up, the game's colour: feedback).
        static Border Frame(string accent, params UIElement[] kids)
        {
            var sp = Ui.Stack(kids);
            var card = Ui.Card(sp, new Thickness(32, 28, 32, 28), "#FA181214", Ui.RL);
            card.Width = 640;
            card.BorderBrush = Ui.B(Ui.Line2);
            card.HorizontalAlignment = HorizontalAlignment.Center;
            card.VerticalAlignment = VerticalAlignment.Center;
            card.Effect = Ui.Shadow(40, 0.8);
            // Inserted at the top after the card is built, so callers only pass the body.
            sp.Children.Insert(0, new Border { Height = 3, Width = 52, CornerRadius = new CornerRadius(1.5), Background = Ui.B(accent), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 18) });
            return card;
        }

        // A text box in the app's "Field" style. The hint is its accessible name (for screen readers); it is not shown as a placeholder.
        static TextBox Field(string hint, int maxLength, double height)
        {
            var t = new TextBox { Style = (Style)Ui.R("Field"), Height = height, MaxLength = maxLength };
            System.Windows.Automation.AutomationProperties.SetName(t, hint);
            return t;
        }

        // A one-line text box (no Enter for new lines, no wrapping), up to 200 characters, pre-filled with the saved value.
        static TextBox Line(string hint, string text)
        {
            var t = Field(hint, 200, 40);
            t.AcceptsReturn = false;
            t.TextWrapping = TextWrapping.NoWrap;
            t.Text = text ?? "";
            return t;
        }

        /// <summary>
        /// The Xbox setup guide (1.7): the saved Xboxes (use one, forget one), then the steps for a new one or for changing
        /// this one: Developer Mode, Device Portal, finding the Xbox on the network (or typing its address), and signing in,
        /// checked step by step with what to do at the step that fails.
        /// </summary>
        /// <param name="g">The game whose Xbox build will be installed (used in the text).</param>
        public static void XboxSetup(MainWindow w, Game g)
        {
            var s = w.State;
            var st = s.Settings;
            g = g ?? s.XboxGame;
            var name = g?.Name ?? "the game";
            var adding = st.XboxHost == null;
            var host = Line("Your Xbox's address", st.XboxHost);
            var label = Line("A name for this Xbox", st.XboxName);
            var user = Line("Device Portal user name", st.XboxUser);
            // the password is only in memory while the card is open (on disk only if Remember is on, encrypted by the state)
            var pass = new PasswordBox { Style = (Style)Ui.R("PasswordField"), Height = 40 };
            System.Windows.Automation.AutomationProperties.SetName(pass, "Device Portal password");
            if (s.XboxPassword != null) pass.Password = s.XboxPassword;
            var remember = new CheckBox
            {
                Style = (Style)Ui.R("Switch"), IsChecked = st.XboxHost == null || !string.IsNullOrEmpty(st.XboxPass),
                Content = Ui.Stack(Ui.T("Remember the password", 14), Ui.T("Kept on this PC, encrypted for your Windows account. Off: asked again next time.", 12, Ui.Soft, wrap: true)),
            };
            System.Windows.Automation.AutomationProperties.SetName(remember, "Remember the password");

            // ---- the saved Xboxes ----
            var saved = new StackPanel();
            void DrawSaved()
            {
                saved.Children.Clear();
                if (s.XboxConsoles.Count == 0) return;
                saved.Children.Add(Ui.Label(s.XboxConsoles.Count == 1 ? "Your Xbox" : "Your Xboxes").M(0, 0, 0, 8));
                foreach (var c in s.XboxConsoles)
                {
                    var h = c.Str("host");
                    var current = string.Equals(h, st.XboxHost, StringComparison.OrdinalIgnoreCase);
                    var row = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
                    var acts = Ui.Row(8, current ? Ui.T("in use", 12, Ui.Green).M(0, 6, 4, 0) : Ui.Btn("SmallButton", "USE", () => { s.SwitchXbox(h); DrawSaved(); s.Toast($"Using {c.Str("name") ?? h}."); }),
                                         Ui.Btn("SmallButton", "FORGET", () => { if (s.AskYesNo($"Forget {c.Str("name") ?? h}? Its address and password go from this PC (the game stays on the Xbox).")) { s.ForgetXbox(h); DrawSaved(); } }));
                    DockPanel.SetDock(acts, Dock.Right);
                    row.Children.Add(acts);
                    row.Children.Add(Ui.Stack(Ui.T(string.IsNullOrEmpty(c.Str("name")) ? h : c.Str("name"), 15, Ui.Text, Ui.Oswald), Ui.T(h, 12, Ui.Dim)));
                    saved.Children.Add(row);
                }
                saved.Children.Add(Ui.Divider(8, 16));
            }
            DrawSaved();

            // ---- step 3: finding the Xbox ----
            var found = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            var findSaid = Ui.T("", 12.5, Ui.Soft, wrap: true);
            var find = Ui.Btn("SmallButton", Ui.IconText("", "FIND MY XBOX", 12), null, "Look for Xboxes in Developer Mode on this network");
            find.HorizontalAlignment = HorizontalAlignment.Left;
            find.Click += async (o, e) =>
            {
                find.IsEnabled = false;
                found.Children.Clear();
                findSaid.Foreground = Ui.B(Ui.Soft);
                findSaid.Text = "Looking on your network (about 5 seconds)…";
                var list = await XboxFinder.Look(XboxFinder.TestAddresses);
                find.IsEnabled = true;
                if (list.Count == 0)
                {
                    findSaid.Foreground = Ui.B("#FF8A80");
                    findSaid.Text = "No Xbox in Developer Mode answered. Is it on (not asleep), with Device Portal turned on (step 2), and on the same network as this PC? You can also type its address below: Dev Home shows it under Remote Access.";
                    return;
                }
                findSaid.Text = list.Count == 1 ? "Found one. It's filled in below." : $"Found {list.Count}. Pick yours:";
                foreach (var x in list)
                {
                    var addr = x.Address;
                    var pill = Ui.Pill(addr.Replace("https://", "").Replace(":11443", ""), host.Text.Trim() == addr, () => { host.Text = addr; foreach (var b in found.Children.OfType<Button>()) b.Tag = b.Uid == addr ? "on" : null; });
                    pill.Uid = addr;
                    pill.Margin = new Thickness(0, 0, 8, 8);
                    found.Children.Add(pill);
                }
                if (list.Count == 1) host.Text = list[0].Address;
            };

            // ---- step 4: check and connect ----
            var checks = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
            var said = Ui.T("", 12.5, "#FF8A80", wrap: true);
            var connect = Ui.Btn("PlayButton", "CHECK AND CONNECT", null);
            connect.Height = 44; connect.FontSize = 15; connect.Padding = new Thickness(22, 0, 22, 0);
            var close = Ui.Btn("SmallButton", "CLOSE", () => w.CloseCard());
            close.Height = 44;
            connect.Click += async (o, e) =>
            {
                if (host.Text.Trim().Length == 0 || user.Text.Trim().Length == 0 || pass.Password.Length == 0) { said.Text = "Fill in the address, the user name and the password."; return; }
                connect.IsEnabled = false;
                said.Text = "";
                checks.Children.Clear();
                checks.Children.Add(Ui.T("Checking…", 12.5, Ui.Soft));
                var pinned = s.XboxConsoles.FirstOrDefault(c => string.Equals(XboxPortal.Address(c.Str("host") ?? ""), XboxPortal.Address(host.Text.Trim()), StringComparison.OrdinalIgnoreCase))?.Str("cert");
                var steps = await XboxFinder.Check(host.Text.Trim(), user.Text.Trim(), pass.Password, pinned);
                checks.Children.Clear();
                foreach (var step in steps.Where(x => !string.IsNullOrEmpty(x.Text) || !x.Ok))
                    checks.Children.Add(Ui.Row(10, Ui.Glyph(step.Ok ? "" : "", 12, step.Ok ? Ui.Green : "#FF8A80"),
                                               Ui.Stack(Ui.T(step.Name, 13.5, Ui.Text, bold: true), Ui.T(step.Text, 12.5, step.Ok ? Ui.Soft : "#FF8A80", wrap: true))).M(0, 0, 0, 8));
                if (steps.Any(x => !x.Ok)) { connect.IsEnabled = true; return; }
                var problem = await s.ConnectXbox(host.Text.Trim(), user.Text.Trim(), pass.Password, remember.IsChecked == true, g, label.Text);
                connect.IsEnabled = true;
                if (problem != null) { said.Text = problem; return; }
                w.CloseCard();
                s.Toast($"Connected to {s.XboxLabel}." + (s.XboxInstalled == null && s.XboxLatest != null ? " Press Install on Xbox." : ""));
                _ = s.RefreshXbox(g);
            };

            UIElement Step(int n, string title, string text, params UIElement[] more)
            {
                var badge = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Background = Ui.B(Ui.Panel2), Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Top,
                                         Child = new TextBlock { Text = n.ToString(), FontWeight = FontWeights.Bold, Foreground = Ui.B("#FFFFFF"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
                var dock = new DockPanel { Margin = new Thickness(0, 0, 0, 18) };
                DockPanel.SetDock(badge, Dock.Left);
                dock.Children.Add(badge);
                var body = Ui.Stack(new UIElement[] { Ui.T(title, 16, Ui.Text, Ui.Oswald), Ui.T(text, 13, Ui.Soft, wrap: true).M(0, 3, 0, 0) }.Concat(more).ToArray());
                dock.Children.Add(body);
                return dock;
            }

            var card = Frame(Ui.Green,
                Ui.Heading(adding ? "Set up your Xbox" : "Your Xbox", 30),
                Ui.T($"{name}'s Xbox test build installs on your own Xbox in Developer Mode, from this PC, over your home network.", 13.5, Ui.Soft, wrap: true).M(0, 6, 0, 18),
                saved,
                Ui.Label(adding ? "Four steps" : "Add another Xbox, or change this one").M(0, 0, 0, 12),
                Step(1, "Developer Mode", "On the Xbox, get the Xbox Dev Mode app from the Microsoft Store and follow it (it needs a developer account on Microsoft's Partner Center). The Xbox then starts in Dev Home."),
                Step(2, "Device Portal", "In Dev Home, open Remote Access Settings: turn on Enable Xbox Device Portal, and under Set up credentials choose a user name and password (just for Device Portal, not your Microsoft account)."),
                Step(3, "Find your Xbox", "With the Xbox on and in Dev Home, on the same network as this PC:", find.M(0, 10, 0, 0), findSaid.M(0, 8, 0, 0), found,
                     Ui.Label("Or its address (like 192.168.1.20)").M(0, 8, 0, 6), host),
                Step(4, "Sign in", "With the user name and password from step 2.",
                     Ui.Label("User name").M(0, 10, 0, 6), user, Ui.Label("Password").M(0, 10, 0, 6), pass,
                     Ui.Label("A name for this Xbox (optional, like Living room)").M(0, 10, 0, 6), label, remember.M(0, 12, 0, 0)),
                checks, said.M(0, 6),
                Ui.Row(10, connect, close).M(0, 12),
                Ui.T($"After the first install: in Dev Home, select {name}, then View details, and set App type to Game, so it gets the console's full power.", 11.5, Ui.Dim, wrap: true).M(0, 16));
            card.Width = 700;
            var inner = (UIElement)card.Child;
            card.Child = new ScrollViewer { Content = inner, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = Math.Max(420, w.ActualHeight - 90), Padding = new Thickness(0, 0, 8, 0) };
            w.ShowCard(card);
            (st.XboxHost == null ? (UIElement)find : pass).Focus();
        }

        /// <summary>Settings > About > Credits (1.7.2): the other creators whose work is in our games, with links to their Roblox
        /// profiles and the packs. The same list as the website's /credits/ page; shown from the last copy (or the built-in one)
        /// when the bot can't be reached.</summary>
        public static async void Credits(MainWindow w)
        {
            var body = Ui.Stack(Ui.T("Loading the credits…", 13, Ui.Soft));
            var close = Ui.Btn("SmallButton", "CLOSE", () => w.CloseCard());
            close.Height = 44;
            var card = Frame(Ui.Red,
                Ui.Heading("Credits", 30),
                Ui.T("Some of our games use work made by other creators. They deserve the credit, so here it is: who made it, where it came from " +
                     "and what it's used for.", 13.5, Ui.Soft, wrap: true).M(0, 6, 0, 18),
                body,
                Ui.Row(10, close).M(0, 20));
            card.Width = 700;
            var inner = (UIElement)card.Child;
            card.Child = new ScrollViewer { Content = inner, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = Math.Max(420, w.ActualHeight - 90), Padding = new Thickness(0, 0, 8, 0) };
            System.Windows.Automation.AutomationProperties.SetName(card, "Credits");
            w.ShowCard(card);
            var text = Core.Credits.Text(await Core.Credits.Load(w.State.Api));
            body.Children.Clear();
            body.Children.Add(string.IsNullOrEmpty(text)
                ? Ui.T("The credits can't be shown right now. They're also on home.parasitegames.studio/credits/.", 13, Ui.Soft, wrap: true)
                : (UIElement)Ui.Rich(text, 13.5, lineHeight: 21));
        }

        /// <summary>The game crashed: say so, ask what they were doing, send it (or not).</summary>
        /// <param name="g">The game that crashed.</param>
        /// <param name="c">What was found about the crash (build, minutes played, error text). Sent only if the player agrees.</param>
        public static void Crash(MainWindow w, Game g, CrashReport c)
        {
            var what = Field("What were you doing when it crashed?", 900, 92);
            var send = Ui.Btn("PlayButton", "SEND THE REPORT", null);
            send.Height = 44; send.FontSize = 15; send.Padding = new Thickness(22, 0, 22, 0);
            var later = Ui.Btn("SmallButton", "NOT NOW", () => w.CloseCard());
            later.Height = 44;
            // Nothing leaves the PC until this button is pressed. On failure the button comes back so they can try again.
            send.Click += async (s, e) =>
            {
                send.IsEnabled = false;
                if (await w.State.SendCrash(c, what.Text.Trim())) w.CloseCard(); else send.IsEnabled = true;
            };
            w.ShowCard(Frame(Ui.Red,
                Ui.Heading($"{g.Name} crashed", 30),
                Ui.T($"Build {c.Version}, after {c.Minutes} min. Sorry about that! Sending it helps get it fixed: the game's log and error, and your " +
                     "PC's basics (Windows, CPU, graphics card, memory). Your user and PC names are taken out first.", 13.5, Ui.Soft, wrap: true).M(0, 6, 0, 16),
                Ui.Label("What were you doing? (optional)").M(0, 0, 0, 6),
                what,
                c.Error != null ? Ui.T("Error: " + (c.Error.Length > 160 ? c.Error.Substring(0, 160) + "…" : c.Error), 11.5, Ui.Dim, wrap: true).M(0, 10) : null,
                Ui.Row(10, send, later).M(0, 20)));
            what.Focus();
            // The "wrong" sound as the card appears.
            Sound.Play("wrong");
        }

        /// <summary>The bug report form (1.6): which game, what's wrong, how to make it happen again, pictures, and for a PC
        /// game the end of its log. It's filed like the Discord /report form and tracked: the player hears in the report's
        /// thread when it's fixed. Pictures come from a file (or dropped on the form), the clipboard, or the screen.</summary>
        /// <param name="g">The game to start on (null: the first one the player has).</param>
        public static void BugReport(MainWindow w, Game g = null)
        {
            var s = w.State;
            if (s.Api.Token == null) { s.Toast("Sign in with Discord to send a bug report: you'll hear when it's fixed."); w.OpenAccountMenu(); return; }
            // (with nothing installed: the first game that isn't paused, so a report doesn't land on RNG Quest while it's being rebuilt)
            var d = new BugDraft { Game = g ?? s.Games.FirstOrDefault(x => x.Entry.IsPc && PcGames.Detect(x.Entry.Install) != null) ?? s.Games.FirstOrDefault(x => !x.Entry.Paused) ?? s.Games.First(), WithLog = true };
            var title = Line("What's wrong, in a few words", "");
            title.MaxLength = 90;
            var what = Field("What happened?", 1800, 96);
            var steps = Field("How to make it happen again", 1000, 64);
            var where = Line("Where in the game", "");
            var send = Ui.Btn("PlayButton", "SEND THE REPORT", null);
            send.Height = 44; send.FontSize = 15; send.Padding = new Thickness(22, 0, 22, 0);
            var cancel = Ui.Btn("SmallButton", "CANCEL", () => w.CloseCard());
            cancel.Height = 44;
            var goes = Ui.T("", 13.5, Ui.Soft, wrap: true);
            var games = new WrapPanel { Margin = new Thickness(0, 6, 0, 12) };
            var logRow = new CheckBox { Style = (Style)Ui.R("Switch"), IsChecked = true,
                Content = Ui.Stack(Ui.T("Send the game's log too", 14), Ui.T("The end of the last session's log. Your user and PC names are taken out first.", 12, Ui.Soft, wrap: true)) };
            System.Windows.Automation.AutomationProperties.SetName(logRow, "Send the game's log too");
            Button xboxPic = null;   // (made below, with the other picture buttons)
            logRow.Checked += (o, e) => d.WithLog = true;
            logRow.Unchecked += (o, e) => d.WithLog = false;
            var pics = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
            var picHint = Ui.T("", 12, Ui.Dim, wrap: true);

            void Ready() => send.IsEnabled = title.Text.Trim().Length >= 4 && what.Text.Trim().Length >= 10;
            title.TextChanged += (o, e) => Ready();
            what.TextChanged += (o, e) => Ready();
            Ready();

            void PickGame(Game x)
            {
                d.Game = x;
                foreach (var b in games.Children.OfType<Button>()) b.Tag = b.Uid == x.Key ? "on" : null;
                goes.Text = $"It goes to {s.BugChannelFor(x)} in the ParasiteGames Discord with your name on it, and you'll hear in its thread when it's fixed.";
                logRow.Visibility = x.Entry.IsPc && PlaySession.LastLog() != null || x.Entry.IsXbox && s.XboxInstalled != null ? Visibility.Visible : Visibility.Collapsed;
                ((TextBlock)((StackPanel)logRow.Content).Children[0]).Text = x.Entry.IsXbox ? "Send the game's log from your Xbox" : "Send the game's log too";
                xboxPic.Visibility = s.XboxSetUp ? Visibility.Visible : Visibility.Collapsed;
            }
            foreach (var x in s.Games)
            {
                var label = s.FamilyOf(x)?.Many == true ? $"{x.Name} · {x.Entry.Edition}" : x.Name;
                var b = Ui.Pill(label, false, () => PickGame(x));
                b.Uid = x.Key;
                b.Margin = new Thickness(0, 0, 8, 8);
                games.Children.Add(b);
            }

            void ShowPictures()
            {
                pics.Children.Clear();
                foreach (var p in d.Pictures.ToList())
                {
                    var img = new Image { Source = p.Thumb, Stretch = System.Windows.Media.Stretch.UniformToFill, Width = 128, Height = 72 };
                    var cell = new Grid { Width = 128, Height = 72, Margin = new Thickness(0, 0, 8, 8), ClipToBounds = true };
                    cell.Children.Add(new Border { CornerRadius = new CornerRadius(Ui.RS), Child = img, BorderBrush = Ui.B(Ui.Line2), BorderThickness = new Thickness(1) });
                    var x = Ui.Btn("LinkButton", Ui.Glyph("\uE711", 10, "#FFFFFF"), () => { d.Pictures.Remove(p); ShowPictures(); }, "Take this picture off");
                    x.Width = 24; x.Height = 24;
                    x.Background = Ui.B("#C8000000");
                    x.HorizontalAlignment = HorizontalAlignment.Right; x.VerticalAlignment = VerticalAlignment.Top;
                    System.Windows.Automation.AutomationProperties.SetName(x, "Remove picture");
                    cell.Children.Add(x);
                    pics.Children.Add(cell);
                }
                picHint.Text = d.Pictures.Count >= BugPictures.Max ? $"That's {BugPictures.Max}, the most a report takes."
                             : d.Pictures.Count == 0 ? "A picture says a lot: add one, paste one (Ctrl+V), drop one here, or take one of your screen."
                             : $"{d.Pictures.Count} of {BugPictures.Max}. Add more, paste (Ctrl+V) or drop them here.";
            }
            bool Add(BugPicture p, string what1)
            {
                if (p == null) { s.Toast($"Couldn't read {what1} as a picture."); return false; }
                if (d.Pictures.Count >= BugPictures.Max) { s.Toast($"A report takes {BugPictures.Max} pictures at most."); return false; }
                d.Pictures.Add(p);
                ShowPictures();
                return true;
            }
            var addFile = Ui.Btn("SmallButton", Ui.IconText("\uE8B9", "ADD PICTURES", 12), () =>
            {
                var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Pictures for the bug report", Multiselect = true,
                                                               Filter = "Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|All files|*.*" };
                if (dlg.ShowDialog(w) == true) foreach (var f in dlg.FileNames) if (!Add(BugPictures.FromFile(f), System.IO.Path.GetFileName(f))) break;
            }, "Add pictures from your PC");
            var paste = Ui.Btn("SmallButton", Ui.IconText("\uE77F", "PASTE", 12), () => Add(BugPictures.FromClipboard(), "the clipboard"), "Paste a picture");
            // a picture of the Xbox's screen, through Device Portal (when an Xbox is set up)
            xboxPic = Ui.Btn("SmallButton", Ui.IconText("", "PICTURE FROM MY XBOX", 12), null, "Take a picture of what's on the Xbox's screen now");
            xboxPic.Click += async (o, e) =>
            {
                if (d.Pictures.Count >= BugPictures.Max) { s.Toast($"A report takes {BugPictures.Max} pictures at most."); return; }
                xboxPic.IsEnabled = false;
                var pic = await s.XboxScreenshot();
                xboxPic.IsEnabled = true;
                if (pic != null) Add(pic, "the Xbox's screen");
            };
            var grab = Ui.Btn("SmallButton", Ui.IconText("\uE722", "PICTURE OF THE SCREEN", 12), null, "Hide the launcher for 3 seconds and take a picture of the screen");
            grab.Click += async (o, e) =>
            {   // hide, give them 3 seconds to bring the game up, take the picture, come back
                if (d.Pictures.Count >= BugPictures.Max) { s.Toast($"A report takes {BugPictures.Max} pictures at most."); return; }
                w.Hide();
                await Task.Delay(3000);
                var p = BugPictures.FromScreen();
                w.ShowFromTray();
                Add(p, "the screen");
            };

            send.Click += async (o, e) =>
            {
                send.IsEnabled = false;
                send.Content = d.Pictures.Count > 0 ? "SENDING THE PICTURES…" : "SENDING…";
                d.Title = title.Text.Trim(); d.What = what.Text.Trim(); d.Steps = steps.Text.Trim(); d.Where = where.Text.Trim();
                var inst = d.Game.Entry.IsPc ? PcGames.Detect(d.Game.Entry.Install) : null;
                d.Version = d.Game.Entry.IsXbox ? s.XboxInstalled?.Version ?? "" : inst?.Version ?? "";
                d.Platform = d.Game.Entry.IsRoblox ? "Roblox" : d.Game.Entry.IsXbox ? "Xbox" : "PC";
                d.WithLog = d.WithLog && logRow.Visibility == Visibility.Visible;
                if (await s.SendBug(d)) w.CloseCard();
                else { send.Content = "SEND THE REPORT"; Ready(); }
            };

            var body = Frame(Ui.Red,
                Ui.Heading("Report a bug", 30),
                goes.M(0, 6, 0, 14),
                Ui.Label("Which game").M(0, 0, 0, 0),
                games,
                Ui.Label("What's wrong, in a few words").M(0, 0, 0, 6), title,
                Ui.Label("What happened?").M(0, 14, 0, 6), what,
                Ui.Label("How to make it happen again (optional)").M(0, 14, 0, 6), steps,
                Ui.Label("Where in the game (optional)").M(0, 14, 0, 6), where,
                Ui.Label("Pictures").M(0, 18, 0, 8),
                new WrapPanel { Children = { addFile.M(0, 0, 8, 8), paste.M(0, 0, 8, 8), grab.M(0, 0, 8, 8), xboxPic.M(0, 0, 8, 8) } },
                pics.M(0, 10, 0, 0),
                picHint,
                logRow.M(0, 14, 0, 0),
                Ui.Row(10, send, cancel).M(0, 20));
            body.Width = 700;
            // Taller than most windows: the form scrolls inside the card.
            var inner = (UIElement)body.Child;
            body.Child = new ScrollViewer { Content = inner, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = Math.Max(420, w.ActualHeight - 90), Padding = new Thickness(0, 0, 8, 0) };
            body.AllowDrop = true;
            body.DragOver += (o, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
            body.Drop += (o, e) =>
            {
                if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
                    foreach (var f in files) if (!Add(BugPictures.FromFile(f), System.IO.Path.GetFileName(f))) break;
            };
            body.PreviewKeyDown += (o, e) =>
            {   // Ctrl+V with a picture (and no text) on the clipboard adds the picture, wherever the cursor is
                if (e.Key == System.Windows.Input.Key.V && System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Control
                    && !Clipboard.ContainsText() && (Clipboard.ContainsImage() || Clipboard.ContainsData("PNG") || Clipboard.ContainsFileDropList()))
                {
                    Add(BugPictures.FromClipboard(), "the clipboard");
                    e.Handled = true;
                }
            };
            PickGame(d.Game);
            ShowPictures();
            w.ShowCard(body);
            title.Focus();
        }

        /// <summary>The same five questions as the Give feedback form under each build in Discord.</summary>
        /// <param name="g">The game the build belongs to (its colour and name are used).</param>
        /// <param name="version">The build the player is giving feedback on.</param>
        /// <remarks>async void because it is started from a UI event and nobody waits for it. The questions (and any earlier answer) come from the bot.</remarks>
        public static async void Feedback(MainWindow w, Game g, string version)
        {
            // The bot sends the questions, their answer options, and the player's earlier answer for this build (if any).
            var info = await w.State.GetFeedback(version);
            if (info == null) { w.State.Toast("Can't reach ParasiteGames for the feedback form right now."); return; }
            var q = info.Obj("questions");
            var old = info.Obj("answer");
            // The chosen option for each question (null = not answered yet), pre-filled from an earlier answer.
            // Send stays disabled until all four pick-questions have an answer; the note is optional.
            var picks = new Dictionary<string, string>
            {
                ["fun"] = old.Str("fun"), ["scary"] = old.Str("scary"), ["ran"] = old.Str("ran"), ["crash"] = old.Str("crash"),
            };
            var rows = new StackPanel();
            Button send = null;
            // One question: a label and a wrapping row of pills, one per option. Clicking a pill clears the others (Tag = "on" lights it).
            void Row(string key, string label)
            {
                var opts = q.Obj(key) ?? new Dictionary<string, object>();
                var wrap = new WrapPanel { Margin = new Thickness(0, 6, 0, 14) };
                foreach (var kv in opts)
                {
                    var k = kv.Key;
                    var text = key == "fun" || key == "scary" ? $"{k} · {kv.Value}" : kv.Value?.ToString();
                    Button b = null;   // declared first so the click handler can refer to its own button
                    b = Ui.Pill(text, picks[key] == k, () =>
                    {
                        picks[key] = k;
                        foreach (var x in wrap.Children.OfType<Button>()) x.Tag = null;
                        b.Tag = "on";
                        send.IsEnabled = picks.Values.All(v => v != null);
                    });
                    b.Margin = new Thickness(0, 0, 8, 8);
                    wrap.Children.Add(b);
                }
                rows.Children.Add(Ui.Label(label, Ui.Soft));
                rows.Children.Add(wrap);
            }
            send = Ui.Btn("PlayButton", "SEND", null);
            send.Height = 44; send.FontSize = 15; send.Padding = new Thickness(26, 0, 26, 0);
            Row("fun", "How fun was it?");
            Row("scary", "How scary was it?");
            Row("ran", "How did it run?");
            Row("crash", "Did it crash or freeze?");
            var note = Field("Anything else?", 1000, 80);
            note.Text = old.Str("note") ?? "";
            send.IsEnabled = picks.Values.All(v => v != null);
            // "fun" and "scary" are numbers (1-5) in the picks; "ran" and "crash" are words.
            send.Click += async (s, e) =>
            {
                send.IsEnabled = false;
                if (await w.State.SendFeedback(version, int.Parse(picks["fun"]), int.Parse(picks["scary"]), picks["ran"], picks["crash"], note.Text.Trim())) w.CloseCard();
                else send.IsEnabled = true;
            };
            var later = Ui.Btn("SmallButton", "LATER", () => w.CloseCard());
            later.Height = 44;
            w.ShowCard(Frame(g.Entry.Accent ?? Ui.Red,
                Ui.Heading(version.EndsWith("-Xbox") ? $"How was {g.Name} {version.Substring(0, version.Length - 5)} on Xbox?" : $"How was {g.Name} {version}?", 28),
                Ui.T(old != null ? "You've answered for this build: change anything and send it again." :
                     "Five quick questions. Only the studio sees your answers. Bugs still go in /report.", 13.5, Ui.Soft, wrap: true).M(0, 6, 0, 18),
                rows,
                Ui.Label("Anything else? (optional)", Ui.Soft).M(0, 0, 0, 6),
                note,
                Ui.Row(10, send, later).M(0, 20)));
        }
    }
}
