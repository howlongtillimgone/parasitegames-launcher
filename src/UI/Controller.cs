// Controller mode (1.6): an Xbox (XInput) controller drives the launcher. The D-pad or left stick moves a glowing ring
// between anything clickable (buttons, cards, rows, fields); A presses it, B goes back (closes a card, the picture
// viewer, a menu, or returns to the library or home), LB/RB switch tabs, the right stick or triggers scroll, Menu opens
// the account menu, View opens the notifications, Y switches big screen on and off. Big screen fills the screen and makes
// everything bigger, for a TV across the room; Settings can turn it on whenever a controller is used.
// Only while the launcher is the active window, so a controller in a game never drives it. The ring hides as soon as
// the mouse moves. The self-test drives it with Press().
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using ParasiteGames.Launcher.Core;

namespace ParasiteGames.Launcher.UI
{
    public sealed class Controller
    {
        // ---- XInput ------------------------------------------------------------------------------------------------------
        [StructLayout(LayoutKind.Sequential)]
        struct Pad { public ushort Buttons; public byte LeftTrigger, RightTrigger; public short LX, LY, RX, RY; }
        [StructLayout(LayoutKind.Sequential)]
        struct PadState { public uint Packet; public Pad Pad; }
        [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")] static extern uint GetState14(uint user, out PadState s);
        [DllImport("xinput9_1_0.dll", EntryPoint = "XInputGetState")] static extern uint GetState910(uint user, out PadState s);
        static int dll;   // 0: try 1_4, 1: use 9_1_0, 2: none

        static bool Read(uint user, out PadState s)
        {
            s = default;
            try
            {
                if (dll == 0) return GetState14(user, out s) == 0;
                if (dll == 1) return GetState910(user, out s) == 0;
            }
            catch (DllNotFoundException) { dll++; }
            catch (EntryPointNotFoundException) { dll++; }
            return false;
        }

        public const ushort Up = 0x0001, Down = 0x0002, Left = 0x0004, Right = 0x0008, Menu = 0x0010, View = 0x0020,
                            LB = 0x0100, RB = 0x0200, A = 0x1000, B = 0x2000, X = 0x4000, Y = 0x8000;
        const int Dead = 12000;

        // ---- state -------------------------------------------------------------------------------------------------------
        readonly MainWindow w;
        readonly DispatcherTimer timer = new DispatcherTimer(DispatcherPriority.Input);
        int pad = -1;                    // the connected controller's slot, -1 when none
        DateTime nextLook;               // when to look for a controller again (once a second while there's none)
        ushort held;                     // buttons (and stick directions as D-pad bits) down at the last poll
        DateTime repeatAt;               // when a held direction moves again
        FrameworkElement selected;
        readonly Border ring;
        Point lastMouse;

        /// <summary>A controller is plugged in (or the self-test is driving).</summary>
        public bool Connected => pad >= 0;
        /// <summary>The ring is showing: the controller was the last thing used.</summary>
        public bool Active { get; private set; }
        public FrameworkElement Selected => selected;
        public event Action ActiveChanged;

        public Controller(MainWindow w)
        {
            this.w = w;
            ring = new Border
            {
                // the website's focus ring: gold, a little outside the element, with corners between a button's and a card's
                BorderBrush = Ui.B(Ui.GoldHi), BorderThickness = new Thickness(2.5), CornerRadius = new CornerRadius(12), IsHitTestVisible = false,
                Effect = new DropShadowEffect { Color = Color.FromRgb(0xF0, 0xC2, 0x4A), BlurRadius = 16, ShadowDepth = 0, Opacity = 0.55 },
                Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            };
            Panel.SetZIndex(ring, 9999);
            w.Root.Children.Add(ring);
            timer.Interval = TimeSpan.FromMilliseconds(16);
            timer.Tick += (s, e) => Poll();
            timer.Start();
            w.PreviewMouseMove += (s, e) =>
            {   // the mouse took over: hide the ring (small jitters don't count)
                var p = e.GetPosition(w);
                if (Active && (Math.Abs(p.X - lastMouse.X) > 3 || Math.Abs(p.Y - lastMouse.Y) > 3)) SetActive(false);
                lastMouse = p;
            };
        }

        public void Stop() => timer.Stop();

        void SetActive(bool on)
        {
            if (Active == on) return;
            Active = on;
            ring.Visibility = on && selected != null ? Visibility.Visible : Visibility.Collapsed;
            ActiveChanged?.Invoke();
        }

        void Poll()
        {
            if (!w.State.Settings.ControllerOn) { if (pad >= 0) { pad = -1; ActiveChanged?.Invoke(); } return; }
            if (Active) PlaceRing();   // (the ring follows its target through scrolling, resizing and big screen)
            if (!w.IsActive) { held = 0; return; }
            if (pad < 0)
            {
                if (DateTime.Now < nextLook) return;
                nextLook = DateTime.Now.AddSeconds(1);
                for (uint i = 0; i < 4 && pad < 0; i++) if (Read(i, out _)) pad = (int)i;
                if (pad < 0) return;
                Log.Write($"controller connected (slot {pad})");
                ActiveChanged?.Invoke();
            }
            if (!Read((uint)pad, out var s)) { Log.Write("controller disconnected"); pad = -1; held = 0; ActiveChanged?.Invoke(); return; }
            var p = s.Pad;
            var now = p.Buttons;
            // the left stick as a D-pad
            if (p.LY > Dead) now |= Up; else if (p.LY < -Dead) now |= Down;
            if (p.LX > Dead) now |= Right; else if (p.LX < -Dead) now |= Left;
            var pressed = (ushort)(now & ~held);
            var dirs = (ushort)(now & (Up | Down | Left | Right));
            if (pressed != 0) { Handle(pressed); repeatAt = DateTime.Now.AddMilliseconds(380); }
            else if (dirs != 0 && DateTime.Now >= repeatAt) { Handle(dirs); repeatAt = DateTime.Now.AddMilliseconds(110); }
            held = now;
            // the right stick and the triggers scroll
            var scroll = (Math.Abs(p.RY) > Dead ? -p.RY / 32768.0 * 22 : 0) + (p.RightTrigger - p.LeftTrigger) / 255.0 * 28;
            if (Math.Abs(scroll) > 0.5) { Scroll(scroll); SetActive(true); }
        }

        /// <summary>One press (or several buttons at once): what the self-test calls, and what Poll calls on a new press.</summary>
        public void Press(ushort buttons) => Handle(buttons);

        void Handle(ushort b)
        {
            var wasActive = Active;
            SetActive(true);
            if (w.State.Settings.BigScreenAuto && !w.BigScreen) w.SetBigScreen(true);
            // a context menu (a game's "more" menu) has its own keys: send them
            if (Keyboard.FocusedElement is MenuItem || Keyboard.FocusedElement is ContextMenu)
            {
                var k = (b & Up) != 0 ? Key.Up : (b & Down) != 0 ? Key.Down : (b & A) != 0 ? Key.Enter : (b & B) != 0 ? Key.Escape : Key.None;
                if (k != Key.None) SendKey((IInputElement)Keyboard.FocusedElement, k);
                return;
            }
            if ((b & (Up | Down | Left | Right)) != 0)
            {
                if (selected is Slider sl && (b & (Left | Right)) != 0 && wasActive)
                {   // left and right move a slider (up and down leave it)
                    sl.Value = Math.Max(sl.Minimum, Math.Min(sl.Maximum, sl.Value + ((b & Right) != 0 ? 1 : -1) * Math.Max(sl.SmallChange, (sl.Maximum - sl.Minimum) / 20)));
                    return;
                }
                if (!wasActive || !Usable(selected)) Select(First());
                else Move((b & Up) != 0 ? 0 : (b & Down) != 0 ? 1 : (b & Left) != 0 ? 2 : 3);
            }
            if ((b & A) != 0) { if (!Usable(selected)) Select(First()); else Activate(selected); }
            if ((b & B) != 0) w.ControllerBack();
            if ((b & LB) != 0) w.NextTab(-1);
            if ((b & RB) != 0) w.NextTab(1);
            if ((b & Menu) != 0) w.OpenAccountMenu();
            if ((b & View) != 0) w.Navigate("inbox");
            if ((b & Y) != 0) w.SetBigScreen(!w.BigScreen);
            if ((b & (B | LB | RB | Menu | View | Y)) != 0) w.Dispatcher.BeginInvoke(new Action(() => { if (!Usable(selected)) Select(First()); }), DispatcherPriority.Loaded);
        }

        static void SendKey(IInputElement target, Key k)
        {
            var src = target is Visual v ? PresentationSource.FromVisual(v) : null;
            if (src == null) return;
            target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, src, 0, k) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, src, 0, k) { RoutedEvent = Keyboard.KeyDownEvent });
        }

        // ---- what can be picked ------------------------------------------------------------------------------------------
        /// <summary>Something a click does something on: a control, or anything with the hand cursor (cards, rows, tiles).</summary>
        static bool Clickable(DependencyObject d) =>
            d is ButtonBase || d is TextBoxBase || d is PasswordBox || d is ComboBox || d is Slider ||
            (d is FrameworkElement fe && fe.Cursor == Cursors.Hand && !(fe is TextBlock));

        bool Usable(FrameworkElement e) =>
            e != null && e.IsVisible && e.IsEnabled && e.ActualWidth > 2 && e.ActualHeight > 2 && PresentationSource.FromVisual(e) != null && IsInside(e, w.ControllerScope());

        static bool IsInside(DependencyObject e, DependencyObject scope)
        {
            for (var d = e; d != null; d = VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d))
                if (d == scope) return true;
            return false;
        }

        List<FrameworkElement> Candidates()
        {
            var list = new List<FrameworkElement>();
            void Walk(DependencyObject d)
            {
                var n = VisualTreeHelper.GetChildrenCount(d);
                for (var i = 0; i < n; i++)
                {
                    var c = VisualTreeHelper.GetChild(d, i);
                    if (c == ring || (c is UIElement u && (!u.IsVisible || u.Opacity < 0.05))) continue;
                    if (Clickable(c) && c is FrameworkElement fe && fe.IsEnabled && fe.ActualWidth > 2 && fe.ActualHeight > 2) { list.Add(fe); continue; }   // (not inside it)
                    Walk(c);
                }
            }
            Walk(w.ControllerScope());
            return list;
        }

        /// <summary>An element's box in screen pixels (works across popups, scaling and scrolling).</summary>
        static Rect ScreenRect(FrameworkElement e)
        {
            try
            {
                var a = e.PointToScreen(new Point(0, 0));
                var b = e.PointToScreen(new Point(e.ActualWidth, e.ActualHeight));
                return new Rect(a, b);
            }
            catch (InvalidOperationException) { return Rect.Empty; }
        }

        /// <summary>Where to start: the first thing on the page (or the card), top left first, below the top bar.</summary>
        FrameworkElement First()
        {
            var c = Candidates();
            if (c.Count == 0) return null;
            var top = ScreenRect((FrameworkElement)w.ControllerScope()).Top;
            var inPage = w.ControllerScope() == w.Root ? c.Where(e => IsInside(e, w.Current)).ToList() : c;
            return (inPage.Count > 0 ? inPage : c).Select(e => (e, r: ScreenRect(e))).Where(x => !x.r.IsEmpty)
                   .OrderBy(x => Math.Round((x.r.Top - top) / 40)).ThenBy(x => x.r.Left).Select(x => x.e).FirstOrDefault();
        }

        /// <summary>Picks the nearest thing in a direction (0 up, 1 down, 2 left, 3 right): close along it, lined up across it.</summary>
        void Move(int dir)
        {
            var from = ScreenRect(selected);
            if (from.IsEmpty) { Select(First()); return; }
            FrameworkElement best = null;
            var bestScore = double.MaxValue;
            foreach (var c in Candidates())
            {
                if (c == selected) continue;
                var r = ScreenRect(c);
                if (r.IsEmpty) continue;
                double along, across;
                var vertical = dir < 2;
                if (vertical)
                {
                    along = dir == 0 ? from.Top - r.Bottom : r.Top - from.Bottom;
                    across = Math.Max(0, Math.Max(r.Left - from.Right, from.Left - r.Right));
                    var centre = dir == 0 ? from.Top + from.Height / 2 - (r.Top + r.Height / 2) : r.Top + r.Height / 2 - (from.Top + from.Height / 2);
                    if (centre <= 4) continue;
                    if (along < -from.Height / 2) continue;
                }
                else
                {
                    along = dir == 2 ? from.Left - r.Right : r.Left - from.Right;
                    across = Math.Max(0, Math.Max(r.Top - from.Bottom, from.Top - r.Bottom));
                    var centre = dir == 2 ? from.Left + from.Width / 2 - (r.Left + r.Width / 2) : r.Left + r.Width / 2 - (from.Left + from.Width / 2);
                    if (centre <= 4) continue;
                    if (along < -from.Width / 2) continue;
                }
                var score = Math.Max(0, along) + across * 3 + (across > 0 && vertical ? Math.Abs((r.Left + r.Width / 2) - (from.Left + from.Width / 2)) * 0.2 : 0);
                if (score < bestScore) { bestScore = score; best = c; }
            }
            if (best != null) Select(best);
            else if (dir == 0) w.ScrollPageTo(0);   // (nothing above: show the top of the page)
        }

        public void Select(FrameworkElement e)
        {
            selected = e;
            if (e == null) { ring.Visibility = Visibility.Collapsed; return; }
            e.BringIntoView();
            if (e.Focusable && (e is TextBoxBase || e is PasswordBox || e is ComboBox || e is Slider || e is ButtonBase)) e.Focus();
            ring.Visibility = Active ? Visibility.Visible : Visibility.Collapsed;
            w.Dispatcher.BeginInvoke(new Action(PlaceRing), DispatcherPriority.Render);
            Sound.Play("hover");
        }

        void PlaceRing()
        {
            if (selected == null || !Usable(selected)) { ring.Visibility = Visibility.Collapsed; return; }
            var r = ScreenRect(selected);
            if (r.IsEmpty) return;
            Point a, b;
            try { a = w.Root.PointFromScreen(r.TopLeft); b = w.Root.PointFromScreen(r.BottomRight); }
            catch (InvalidOperationException) { return; }
            ring.Margin = new Thickness(a.X - 4, a.Y - 4, 0, 0);
            ring.Width = Math.Max(8, b.X - a.X + 8);
            ring.Height = Math.Max(8, b.Y - a.Y + 8);
            ring.Visibility = Active ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>A press on the picked thing: a button's click, a switch's toggle, a field's focus, a card's click.</summary>
        void Activate(FrameworkElement e)
        {
            Sound.Play("click");
            switch (e)
            {
                case ToggleButton t when !(t.TemplatedParent is ComboBox):
                    t.IsChecked = !(t.IsChecked ?? false);
                    return;
                case ButtonBase btn:
                    // ButtonBase.OnClick is what a real click calls: it raises Click and runs the button's command
                    OnClick.Invoke(btn, null);
                    return;
                case ComboBox cb:
                    if (cb.Items.Count > 0) cb.SelectedIndex = (cb.SelectedIndex + 1) % cb.Items.Count;
                    return;
                case TextBoxBase _:
                case PasswordBox _:
                    e.Focus();
                    return;
            }
            // a clickable card: the mouse's down and up, as its handlers expect
            foreach (var ev in new[] { UIElement.PreviewMouseLeftButtonDownEvent, UIElement.MouseLeftButtonDownEvent, UIElement.PreviewMouseLeftButtonUpEvent, UIElement.MouseLeftButtonUpEvent })
            {
                if (!e.IsVisible) break;   // (the first one may have moved on already)
                e.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = ev, Source = e });
            }
        }

        static readonly System.Reflection.MethodInfo OnClick =
            typeof(ButtonBase).GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

        void Scroll(double dy)
        {
            var sv = Ancestor<ScrollViewer>(selected) ?? Find<ScrollViewer>(w.ControllerScope() == w.Root ? (DependencyObject)w.Current : w.ControllerScope());
            sv?.ScrollToVerticalOffset(sv.VerticalOffset + dy);
        }

        static T Ancestor<T>(DependencyObject d) where T : DependencyObject
        {
            for (d = d == null ? null : VisualTreeHelper.GetParent(d); d != null; d = VisualTreeHelper.GetParent(d))
                if (d is T t) return t;
            return null;
        }

        static T Find<T>(DependencyObject d) where T : DependencyObject
        {
            if (d == null) return null;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                var c = VisualTreeHelper.GetChild(d, i);
                if (c is T t && (!(c is UIElement u) || u.IsVisible)) return t;
                var deeper = Find<T>(c);
                if (deeper != null) return deeper;
            }
            return null;
        }
    }
}
