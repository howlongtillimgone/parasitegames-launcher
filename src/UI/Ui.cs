using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using ParasiteGames.Launcher.Core;

// Ui.cs: the shared building blocks of every page. Colours are plain hex strings ("#RRGGBB" or "#AARRGGBB")
// so pages and the game catalog can use them directly. Helpers return ready-made WPF elements (text, buttons,
// chips, cards, the game card) so the pages stay short and look the same. Also here: the small animations
// (Animate, Grow, Enter) and the Discord-style text renderer (Rich).
namespace ParasiteGames.Launcher.UI
{
    /// <summary>The launcher's building blocks, made in code so every page looks the same.</summary>
    public static class Ui
    {
        /// <summary>Opens a link in the browser. A field, so the self-test can swap it for something that doesn't open a real browser.</summary>
        public static Action<string> OpenUrl = SignIn.OpenBrowser;

        /// <summary>False when "Reduce motion" is on: the animations here then jump straight to their end value.</summary>
        public static bool Motion = true;

        // Brushes by colour string. Frozen brushes are cheaper to render and safe to share between elements.
        static readonly Dictionary<string, SolidColorBrush> Brushes = new Dictionary<string, SolidColorBrush>();

        /// <summary>A shared, frozen brush for a hex colour. A null or unreadable colour gives the launcher's red.</summary>
        public static SolidColorBrush B(string hex)
        {
            if (hex == null) hex = "#BA1C18";
            if (Brushes.TryGetValue(hex, out var b)) return b;
            try { b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); }
            catch (Exception) { b = new SolidColorBrush(Color.FromRgb(0xBA, 0x1C, 0x18)); }
            b.Freeze();
            return Brushes[hex] = b;
        }

        /// <summary>A hex colour as a <see cref="Color"/>.</summary>
        public static Color C(string hex) => B(hex).Color;

        /// <summary>Looks up an application resource (a style or font) by key.</summary>
        public static object R(string key) => Application.Current.FindResource(key);

        /// <summary>The heading font (Oswald), bundled with the launcher.</summary>
        public static FontFamily Oswald => (FontFamily)R("Oswald");

        /// <summary>The typewriter-style font (Elite) used for detail lines.</summary>
        public static FontFamily Elite => (FontFamily)R("Elite");

        /// <summary>The icon font: glyphs are private-use characters.</summary>
        public static FontFamily Icons => (FontFamily)R("Icons");

        /// <summary>The palette: normal text, softer text, dim text, the launcher's red, gold, and a "good" green.</summary>
        public const string Text = "#ECE6E0", Soft = "#A79E98", Dim = "#6F6662", Red = "#BA1C18", Gold = "#D4A52C", Green = "#3AA55D";

        /// <summary>True for a bright colour (so text on it should be dark). Uses the usual perceived-brightness weights.</summary>
        public static bool IsLight(string hex)
        {
            var c = C(hex);
            return 0.299 * c.R + 0.587 * c.G + 0.114 * c.B > 150;
        }

        // ---- text ----

        /// <summary>A text block. Long text is wrapped when <paramref name="wrap"/> is set, otherwise it is cut off with "...".</summary>
        public static TextBlock T(string text, double size = 13, string colour = Text, FontFamily font = null, bool bold = false, bool wrap = false)
        {
            var t = new TextBlock { Text = text ?? "", FontSize = size, Foreground = B(colour) };
            if (font != null) t.FontFamily = font;
            if (bold) t.FontWeight = FontWeights.Bold;
            if (wrap) t.TextWrapping = TextWrapping.Wrap; else t.TextTrimming = TextTrimming.CharacterEllipsis;
            return t;
        }

        /// <summary>A bold, capitalised heading in the heading font.</summary>
        public static TextBlock Heading(string text, double size, string colour = "#FFFFFF") =>
            T(text?.ToUpperInvariant(), size, colour, Oswald, bold: true);

        /// <summary>A small, letter-spaced capitals label (see <see cref="Spaced"/>).</summary>
        public static TextBlock Label(string text, string colour = Dim, double size = 11.5) => T(Spaced(text), size, colour, Oswald);

        /// <summary>Letter-spaced capitals (WPF has no tracking): thin spaces between the letters.</summary>
        public static string Spaced(string s) => string.Join(" ", (s ?? "").ToUpperInvariant().ToCharArray());

        /// <summary>One icon from the icon font, vertically centred.</summary>
        /// <param name="code">The glyph's character in the icon font.</param>
        public static TextBlock Glyph(string code, double size = 14, string colour = Text) =>
            new TextBlock { Text = code, FontFamily = Icons, FontSize = size, Foreground = B(colour), VerticalAlignment = VerticalAlignment.Center };

        /// <summary>A short number for stats: 1,234 stays as is, from 10,000 it becomes 12.3K, then M and B.</summary>
        public static string Compact(long n) =>
            n >= 1_000_000_000 ? $"{n / 1e9:0.#}B" : n >= 1_000_000 ? $"{n / 1e6:0.#}M" : n >= 10_000 ? $"{n / 1e3:0.#}K" : n.ToString("N0");

        /// <summary>A moment in the past as friendly text ("just now", "5 min ago", "3 days ago", then a date). A future time is passed on to <see cref="In"/>.</summary>
        public static string Ago(DateTime when)
        {
            var d = DateTime.Now - when;
            if (d.TotalSeconds < 0) return In(when);
            if (d.TotalSeconds < 60) return "just now";
            if (d.TotalMinutes < 60) return $"{(int)d.TotalMinutes} min ago";
            if (d.TotalHours < 24) return $"{(int)d.TotalHours} h ago";
            if (d.TotalDays < 30) return $"{(int)d.TotalDays} day{((int)d.TotalDays == 1 ? "" : "s")} ago";
            return when.ToString("d MMM yyyy", CultureInfo.InvariantCulture);
        }

        /// <summary>A moment in the future as friendly text ("in 5 min", "in 2 h 10 min", "in 3 days"); "now" if it has passed.</summary>
        public static string In(DateTime when)
        {
            var d = when - DateTime.Now;
            if (d.TotalSeconds <= 0) return "now";
            if (d.TotalMinutes < 60) return $"in {Math.Max(1, (int)Math.Ceiling(d.TotalMinutes))} min";
            if (d.TotalHours < 24) return $"in {(int)d.TotalHours} h {d.Minutes} min";
            return $"in {(int)Math.Round(d.TotalDays)} day{((int)Math.Round(d.TotalDays) == 1 ? "" : "s")}";
        }

        /// <summary>A date and time in the local clock, like "Fri 5 Dec, 18:30" (invariant culture, so it reads the same on every PC).</summary>
        public static string When(DateTime t) => t.ToString("ddd d MMM, HH:mm", CultureInfo.InvariantCulture);

        // ---- Discord-flavoured text: **bold**, *italic*, `code`, ~~strike~~, links, <t:…> times, mentions ----

        // One regex finds every kind of markup; the named groups say which one matched:
        // b bold, u underline, s strike, c code, lt/lu [text](url), t/tf Discord time (+ format letter), e custom emoji,
        // url a bare link, i/i2 italic (*x* or _x_). The unnamed groups are mentions (<@&role>, <@member>, <#channel>).
        // Order matters: ** must be tried before *, and _ italics only count at word edges (so snake_case stays).
        static readonly Regex Token = new Regex(
            @"(\*\*(?<b>.+?)\*\*)|(__(?<u>.+?)__)|(~~(?<s>.+?)~~)|(`(?<c>[^`]+)`)|(\[(?<lt>[^\]]+)\]\((?<lu>https?://[^)\s]+)\))" +
            @"|(<t:(?<t>\d+)(?::(?<tf>[tTdDfFR]))?>)|(<@&\d+>)|(<@!?\d+>)|(<#\d+>)|(<a?:(?<e>\w+):\d+>)|(?<url>https?://[^\s)>]+)" +
            @"|(\*(?<i>[^*\s][^*]*?)\*)|((?<![\w])_(?<i2>[^_\s][^_]*?)_(?![\w]))", RegexOptions.Compiled);

        /// <summary>Shows Discord-style text (bold, italic, code, links, headings, bullets, quotes, times) as a wrapping text block.</summary>
        /// <param name="lineHeight">Fixed line height, or 0 for the font's own.</param>
        public static TextBlock Rich(string text, double size = 13, string colour = "#C9C0B9", double lineHeight = 0)
        {
            var tb = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = size, Foreground = B(colour) };
            if (lineHeight > 0) tb.LineHeight = lineHeight;
            var lines = (text ?? "").Replace("\r", "").Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                if (i > 0) tb.Inlines.Add(new LineBreak());
                // Block-level markup is decided per line, from its first characters: #, ##, ### headings, bullets and quotes.
                var bold = false;
                double scale = 1;
                if (line.StartsWith("### ")) { line = line.Substring(4); bold = true; }
                else if (line.StartsWith("## ")) { line = line.Substring(3); bold = true; scale = 1.12; }
                else if (line.StartsWith("# ")) { line = line.Substring(2); bold = true; scale = 1.25; }
                else if (line.StartsWith("- ") || line.StartsWith("* ") || line.StartsWith("• ")) line = "• " + line.Substring(2);
                else if (line.StartsWith("> ")) { tb.Inlines.Add(new Run("▏ ") { Foreground = B(Red) }); line = line.Substring(2); }
                var span = new Span { FontSize = size * scale };
                if (bold) span.FontWeight = FontWeights.SemiBold;
                AddInlines(span.Inlines, line);
                tb.Inlines.Add(span);
            }
            return tb;
        }

        // Walks the matches of Token through one line: plain text between matches becomes a Run, each match
        // becomes its styled inline. Bold and underline recurse so *italic* or a link can sit inside them.
        static void AddInlines(InlineCollection into, string s)
        {
            var at = 0;
            foreach (Match m in Token.Matches(s))
            {
                if (m.Index > at) into.Add(new Run(s.Substring(at, m.Index - at)));
                at = m.Index + m.Length;
                if (m.Groups["b"].Success) { var b = new Bold(); AddInlines(b.Inlines, m.Groups["b"].Value); b.Foreground = B(Text); into.Add(b); }
                else if (m.Groups["u"].Success) { var u = new Underline(); AddInlines(u.Inlines, m.Groups["u"].Value); into.Add(u); }
                else if (m.Groups["s"].Success) into.Add(new Run(m.Groups["s"].Value) { TextDecorations = TextDecorations.Strikethrough });
                else if (m.Groups["c"].Success) into.Add(new Run(m.Groups["c"].Value) { FontFamily = new FontFamily("Consolas"), Foreground = B("#E8C9A0") });
                else if (m.Groups["lt"].Success) into.Add(Link(m.Groups["lt"].Value, m.Groups["lu"].Value));
                else if (m.Groups["t"].Success)
                {
                    // <t:UNIX:format>: shown in the player's own clock. R = relative ("in 5 min"), t/T = time, d/D = date, else date and time.
                    var t = DateTimeOffset.FromUnixTimeSeconds(long.Parse(m.Groups["t"].Value)).LocalDateTime;
                    var f = m.Groups["tf"].Value;
                    var txt = f == "R" ? (t > DateTime.Now ? In(t) : Ago(t)) : f == "t" ? t.ToString("HH:mm") : f == "T" ? t.ToString("HH:mm:ss")
                        : f == "d" ? t.ToString("d MMM yyyy", CultureInfo.InvariantCulture) : f == "D" ? t.ToString("d MMMM yyyy", CultureInfo.InvariantCulture) : When(t);
                    into.Add(new Run(txt) { Foreground = B(Text) });
                }
                else if (m.Value.StartsWith("<@&")) into.Add(new Run("@role") { Foreground = B("#C9A0FF") });
                else if (m.Value.StartsWith("<@")) into.Add(new Run("@member") { Foreground = B("#AAB4FF") });
                else if (m.Value.StartsWith("<#")) into.Add(new Run("#channel") { Foreground = B("#AAB4FF") });
                else if (m.Groups["e"].Success) { }   // a custom emoji: no picture here
                else if (m.Groups["url"].Success) into.Add(Link(m.Groups["url"].Value, m.Groups["url"].Value));
                else if (m.Groups["i"].Success) into.Add(new Italic(new Run(m.Groups["i"].Value)));
                else if (m.Groups["i2"].Success) into.Add(new Italic(new Run(m.Groups["i2"].Value)));
            }
            if (at < s.Length) into.Add(new Run(s.Substring(at)));
        }

        // A clickable link that opens in the browser through OpenUrl; underlined only while the mouse is over it.
        static Hyperlink Link(string text, string url)
        {
            var h = new Hyperlink(new Run(text)) { Foreground = B("#E06A5E"), TextDecorations = null, Cursor = Cursors.Hand };
            h.Click += (o, e) => OpenUrl(url);
            h.MouseEnter += (o, e) => h.TextDecorations = TextDecorations.Underline;
            h.MouseLeave += (o, e) => h.TextDecorations = null;
            return h;
        }

        // ---- buttons ----

        /// <summary>A button with one of the app's styles (by resource key). Plays the click sound, except for top-bar nav buttons.</summary>
        /// <param name="content">A string, or any element (for example from <see cref="IconText"/>).</param>
        /// <param name="tip">Optional tooltip.</param>
        public static Button Btn(string style, object content, Action click, string tip = null)
        {
            var b = new Button { Style = (Style)R(style), Content = content };
            if (tip != null) b.ToolTip = tip;
            if (content is string s) System.Windows.Automation.AutomationProperties.SetName(b, s);
            b.Click += (o, e) => { if (style != "NavButton") Sound.Play("click"); click?.Invoke(); };
            return b;
        }

        /// <summary>An optional icon followed by a line of text, side by side (button content).</summary>
        public static FrameworkElement IconText(string glyph, string text, double size = 14, string colour = null)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            if (!string.IsNullOrEmpty(glyph)) { var g = Glyph(glyph, size * 0.95, colour ?? Text); g.Margin = new Thickness(0, 1, 10, 0); sp.Children.Add(g); }
            var t = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center };
            if (colour != null) t.Foreground = B(colour);
            sp.Children.Add(t);
            return sp;
        }

        /// <summary>The big game button, coloured by the game.</summary>
        /// <param name="a">What the button does right now (label, icon, colour, enabled): Play, Install, Update, Testers only...</param>
        /// <param name="accent">The game's colour, used when the action has none of its own.</param>
        public static Button ActionButton(GameAction a, string accent, Action click, double height = 58, double fontSize = 20)
        {
            var colour = a.Colour ?? accent ?? Red;
            var b = Btn("PlayButton", IconText(a.Icon, a.Label, fontSize * 0.85), click);
            b.Height = height;
            b.FontSize = fontSize;
            b.Background = B(colour);
            // Dark text on a bright button colour, white on a dark one.
            b.Foreground = IsLight(colour) ? B("#1A1208") : B("#FFFFFF");
            b.IsEnabled = a.Enabled;
            System.Windows.Automation.AutomationProperties.SetName(b, a.Label);
            b.MouseEnter += (o, e) => { if (b.IsEnabled) Sound.Play("hover"); };
            return b;
        }

        /// <summary>A small toggle-like button for filters and tabs. The style shows it as picked when its Tag is "on".</summary>
        public static Button Pill(string text, bool on, Action click)
        {
            var b = Btn("PillButton", text, click);
            b.Tag = on ? "on" : null;
            return b;
        }

        // ---- containers ----

        /// <summary>A small rounded tag (icon + capitals) with an outline in the same colour, faded.</summary>
        public static Border Chip(string glyph, string text, string colour)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            if (glyph != null) { var g = Glyph(glyph, 10.5, colour); g.Margin = new Thickness(0, 1, 6, 0); sp.Children.Add(g); }
            sp.Children.Add(T(text?.ToUpperInvariant(), 11.5, colour, Oswald));
            return new Border { Style = (Style)R("Chip"), Child = sp, BorderBrush = B(Fade(colour, 0x70)) };
        }

        /// <summary>The same colour with another alpha, as "#AARRGGBB" (0x00 clear, 0xFF solid).</summary>
        public static string Fade(string hex, byte alpha)
        {
            var c = C(hex);
            return $"#{alpha:X2}{c.R:X2}{c.G:X2}{c.B:X2}";
        }

        /// <summary>A dark, slightly see-through panel with a thin border and rounded corners (the backdrop shows through).</summary>
        public static Border Card(UIElement child, Thickness? pad = null, string bg = "#C8110D0D")
        {
            return new Border
            {
                Background = B(bg), BorderBrush = B("#2E2424"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
                Padding = pad ?? new Thickness(20, 16, 20, 18), Child = child,
            };
        }

        /// <summary>A vertical stack of the given elements; nulls are skipped, so callers can pass optional parts inline.</summary>
        public static StackPanel Stack(params UIElement[] kids)
        {
            var sp = new StackPanel();
            foreach (var k in kids) if (k != null) sp.Children.Add(k);
            return sp;
        }

        /// <summary>A horizontal row of the given elements (nulls skipped), with <paramref name="gap"/> pixels between them.</summary>
        public static StackPanel Row(double gap, params UIElement[] kids)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var k in kids)
            {
                if (k == null) continue;
                // The gap is a left margin on every element but the first (this replaces its left margin, keeping the others).
                if (sp.Children.Count > 0 && k is FrameworkElement fe) fe.Margin = new Thickness(gap, fe.Margin.Top, fe.Margin.Right, fe.Margin.Bottom);
                sp.Children.Add(k);
            }
            return sp;
        }

        /// <summary>Sets an element's margin (left, top, right, bottom) and returns it, so it can be chained: <c>Ui.T(...).M(0, 4)</c>.</summary>
        public static T M<T>(this T el, double l, double t = 0, double r = 0, double b = 0) where T : FrameworkElement
        {
            el.Margin = new Thickness(l, t, r, b);
            return el;
        }

        /// <summary>A small filled circle (a status light).</summary>
        public static Ellipse Dot(string colour, double size = 7) => new Ellipse { Width = size, Height = size, Fill = B(colour), VerticalAlignment = VerticalAlignment.Center };

        /// <summary>A big number with a small label under it (visits, likes...). It has a right margin so stats sit in a row.</summary>
        public static FrameworkElement Stat(string value, string label)
        {
            var sp = new StackPanel { Margin = new Thickness(0, 0, 34, 0) };
            sp.Children.Add(T(value, 26, "#FFFFFF", Oswald));
            sp.Children.Add(Label(label, Dim, 10.5));
            return sp;
        }

        /// <summary>A picture with rounded corners, filling its box.</summary>
        public static Border Picture(ImageSource src, double w, double h, double radius = 8)
        {
            var b = new Border { Width = w, Height = h, CornerRadius = new CornerRadius(radius), Background = B("#1A1414") };
            if (src != null) b.Background = new ImageBrush(src) { Stretch = Stretch.UniformToFill };
            return b;
        }

        // ---- the game card (library, home): one per game, whatever editions it has; the button is the starting edition's ----

        /// <summary>
        /// A game's card: its art, a dark fade at the bottom, tags on top (Roblox, Windows, Tester), the name and a status line.
        /// Hovering grows it a little and lights its edge; clicking it (but not its button) opens the game's page.
        /// </summary>
        /// <param name="f">The game (all its editions).</param>
        /// <param name="open">Called when the card is clicked.</param>
        /// <param name="withAction">Also show the game's button (Play, Install, ...) at the bottom right.</param>
        public static FrameworkElement GameCard(LauncherState s, GameFamily f, double w, double h, Action open, bool withAction = false)
        {
            // The edition the card shows and acts on: the one that needs the player, else the one they looked at last.
            var g = s.EditionFor(f);
            var accent = g.Entry.Accent ?? Red;
            // Scaled from its centre on hover; the clip keeps the art inside the rounded corners.
            var root = new Grid { Width = w, Height = h, Cursor = Cursors.Hand, RenderTransformOrigin = new Point(0.5, 0.5),
                                  RenderTransform = new ScaleTransform(1, 1) };
            root.Clip = new RectangleGeometry(new Rect(0, 0, w, h), 10, 10);
            root.Children.Add(new Border { Background = new ImageBrush(g.Hero) { Stretch = Stretch.UniformToFill } });
            // A gradient that is nearly clear at the top and almost black at the bottom, so the name stays readable on any art.
            root.Children.Add(new Rectangle
            {
                Fill = new LinearGradientBrush(new GradientStopCollection
                {
                    new GradientStop(Color.FromArgb(0x30, 0, 0, 0), 0), new GradientStop(Color.FromArgb(0x10, 0, 0, 0), 0.35),
                    new GradientStop(Color.FromArgb(0xF0, 8, 6, 6), 1),
                }, 90),
            });
            // Top-left tags: where it plays, and (if there is a testers-only edition) whether the player can use it.
            var test = f.Editions.FirstOrDefault(x => x.Entry.TestersOnly);
            var top = Row(6, f.HasRoblox ? Chip("", "Roblox", "#CFC6BE") : null, f.HasPc ? Chip("", "Windows", "#CFC6BE") : null,
                          test == null ? null : s.HasAccess(test) ? Chip("", "Tester", Gold) : !f.Many ? Chip("", "Testers only", "#E05A50") : null);
            top.Margin = new Thickness(14, 12, 0, 0);
            top.VerticalAlignment = VerticalAlignment.Top;
            root.Children.Add(top);
            // The status line: its light is red when something needs attention (an update), green when players are online in Roblox.
            var status = s.FamilyStatus(f, out var alert);
            if (!f.Many && g.Entry.Edition != "Roblox" && g.Entry.Edition != "PC") status = g.Entry.Edition + " · " + status;
            var info = Stack(
                T(f.Name.ToUpperInvariant(), h > 200 ? 26 : 21, "#FFFFFF", Oswald, bold: true),
                Row(7, Dot(alert ? "#E0453C" : g.Entry.IsRoblox && (g.Roblox?.Playing ?? 0) > 0 ? Green : Dim),
                    T(status, 12.5, alert ? "#FFB0A8" : Soft)));
            info.Margin = new Thickness(16, 0, 16, 14);
            info.VerticalAlignment = VerticalAlignment.Bottom;
            // Bottom strip: the button docks right, the name and status take the rest.
            var bottom = new DockPanel { LastChildFill = true, VerticalAlignment = VerticalAlignment.Bottom };
            if (withAction)
            {
                var a = s.ActionFor(g);
                var btn = ActionButton(a, accent, async () => await s.Do(g), 38, 14);
                btn.MinWidth = 104;
                btn.Padding = new Thickness(14, 0, 14, 0);
                btn.Margin = new Thickness(0, 0, 14, 14);
                btn.VerticalAlignment = VerticalAlignment.Bottom;
                DockPanel.SetDock(btn, Dock.Right);
                bottom.Children.Add(btn);
            }
            bottom.Children.Add(info);
            root.Children.Add(bottom);
            // The glowing edge in the game's colour fades in on hover. It ignores the mouse so it never blocks clicks.
            var glow = new Border { CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(2), BorderBrush = B(accent), Opacity = 0, IsHitTestVisible = false };
            root.Children.Add(glow);
            root.MouseEnter += (o, e) => { Grow(root, 1.035); Animate(glow, UIElement.OpacityProperty, 1, 180); Sound.Play("hover"); };
            root.MouseLeave += (o, e) => { Grow(root, 1); Animate(glow, UIElement.OpacityProperty, 0, 220); };
            // A click on the card opens the game, but a click that started on the card's own button must not.
            // (These handlers belong to the card, which is rebuilt with its page, so there is nothing to unsubscribe.)
            root.MouseLeftButtonUp += (o, e) => { if (!(e.OriginalSource is DependencyObject d) || !InButton(d)) open?.Invoke(); };
            System.Windows.Automation.AutomationProperties.SetName(root, f.Name);
            return root;
        }

        /// <summary>A game's editions side by side (Roblox preview | PC test build): pick one to see it and play it.</summary>
        /// <param name="current">The edition being shown (its pill is lit).</param>
        /// <param name="pick">Called with the edition the player clicks (not for the current one).</param>
        public static StackPanel EditionPills(LauncherState s, GameFamily f, Game current, Action<Game> pick)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var e in f.Editions)
            {
                var x = e;   // a copy for the click handler below
                // A testers-only edition shows a lock for players without access (they can still look at it).
                var locked = e.Entry.TestersOnly && !s.HasAccess(e);
                var sp = new StackPanel { Orientation = Orientation.Horizontal };
                // (glyphs without their own colour, so they follow the pill's: dim, lit on hover, white when picked)
                sp.Children.Add(new TextBlock { Text = e.Entry.IsXbox ? "" : e.Entry.IsRoblox ? "" : "", FontFamily = Icons, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 9, 0) });
                sp.Children.Add(new TextBlock { Text = e.Entry.Edition.ToUpperInvariant(), VerticalAlignment = VerticalAlignment.Center });
                if (locked) sp.Children.Add(new TextBlock { Text = "", FontFamily = Icons, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 1, 0, 0), Opacity = 0.8 });
                var b = Btn("PillButton", sp, () => { if (x != current) pick(x); });
                b.Tag = e == current ? "on" : null;
                b.Height = 34;
                b.ToolTip = locked ? $"{e.Name} {e.Entry.Edition}: for testers" : $"{e.Name} {e.Entry.Edition}";
                System.Windows.Automation.AutomationProperties.SetName(b, e.Entry.Edition);
                row.Children.Add(b);
            }
            return row;
        }

        // True if the element is a Button or sits inside one. Walks up the visual tree (the logical tree for things
        // like Run that are not visuals).
        static bool InButton(DependencyObject d)
        {
            for (; d != null; d = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
                if (d is Button) return true;
            return false;
        }

        // ---- motion ----

        /// <summary>Eases a number property (opacity, for instance) to a value over <paramref name="ms"/> milliseconds. Jumps there when motion is off.</summary>
        public static void Animate(UIElement el, DependencyProperty p, double to, int ms)
        {
            if (!Motion) { el.BeginAnimation(p, null); el.SetValue(p, to); return; }
            el.BeginAnimation(p, new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
        }

        /// <summary>Scales an element to <paramref name="scale"/> (1 = normal) in 220 ms. It needs a <see cref="ScaleTransform"/> as its RenderTransform; otherwise nothing happens.</summary>
        public static void Grow(FrameworkElement el, double scale)
        {
            if (!(el.RenderTransform is ScaleTransform st)) return;
            if (!Motion) { st.ScaleX = st.ScaleY = scale; return; }
            var a = new DoubleAnimation(scale, TimeSpan.FromMilliseconds(220)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
            st.BeginAnimation(ScaleTransform.ScaleXProperty, a);
            st.BeginAnimation(ScaleTransform.ScaleYProperty, a);
        }

        /// <summary>Fades and lifts something in (a page, a card), optionally a little after the others.</summary>
        /// <param name="delayMs">Wait before starting; pages stagger their cards with it.</param>
        /// <param name="rise">How many pixels it rises while fading in.</param>
        public static void Enter(FrameworkElement el, int delayMs = 0, double rise = 14)
        {
            if (!Motion) return;
            // This replaces the element's RenderTransform, so don't use it on an element that has a ScaleTransform (cards use Grow).
            // Opacity fades over 380 ms and the lift takes 460 ms, so the movement settles just after the fade.
            var tt = new TranslateTransform(0, rise);
            el.RenderTransform = tt;
            el.Opacity = 0;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            el.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(380)) { BeginTime = TimeSpan.FromMilliseconds(delayMs), EasingFunction = ease });
            tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(rise, 0, TimeSpan.FromMilliseconds(460)) { BeginTime = TimeSpan.FromMilliseconds(delayMs), EasingFunction = ease });
        }

        /// <summary>A soft black glow behind text or a shape (a drop shadow with no offset), to keep it readable over art.</summary>
        public static Effect Shadow(double blur = 24, double opacity = 0.7) => new DropShadowEffect { BlurRadius = blur, ShadowDepth = 0, Opacity = opacity, Color = Colors.Black };
    }
}
