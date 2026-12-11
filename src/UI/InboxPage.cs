// The notification inbox (1.6): everything the launcher told the player about, newest first, behind the bell in the
// top bar. Unread items are bright with a dot; a click marks one read and opens what it's about. The list itself lives
// in LauncherState (Core/Inbox.cs).
using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ParasiteGames.Launcher.Core;

namespace ParasiteGames.Launcher.UI
{
    public class InboxPage : Page
    {
        public InboxPage(MainWindow shell) : base(shell) { }

        public override string Key => "inbox";
        public override double Darkness => 0.86;
        public override double Veins => 0;

        /// <summary>Redraw when an item arrives, is read or cleared, or quiet hours start or end.</summary>
        protected override string Signature()
        {
            var items = S.InboxItems;
            return $"{items.Count}|{S.UnreadInbox}|{items.FirstOrDefault()?.Id}|{S.QuietNow}";
        }

        public override void Tick() { if (DateTime.Now.Second == 0) Refresh(); }   // ("5 min ago" moves on, and quiet hours start)

        static string Icon(string kind) =>
            kind == "alert" ? "" : kind == "achievement" ? "" : kind == "news" ? "" : kind == "launcher" ? "" : kind == "xbox" ? "" : "";

        static string Colour(string kind) =>
            kind == "alert" || kind == "achievement" ? Ui.Gold : kind == "news" ? "#8C96FF" : kind == "launcher" ? "#7BD08F" : kind == "xbox" ? "#7BD08F" : "#FF6A60";

        protected override void Build(bool entering)
        {
            Margin = new Thickness(56, 26, 56, 28);
            var items = S.InboxItems.OrderByDescending(i => i.At).ToList();
            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom };
            if (S.UnreadInbox > 0) right.Children.Add(Ui.Btn("SmallButton", "MARK ALL READ", () => S.MarkInboxRead()).M(0, 0, 8, 0));
            if (items.Count > 0) right.Children.Add(Ui.Btn("SmallButton", "CLEAR", () => { if (S.AskYesNo == null || S.AskYesNo("Clear every notification?")) S.ClearInbox(); }));
            var root = new DockPanel();
            var head = Header("Notifications", S.UnreadInbox > 0 ? $"{S.UnreadInbox} unread" : "Alerts, new builds, downloads and news, in one place", right, "Inbox");
            DockPanel.SetDock(head, Dock.Top);
            root.Children.Add(head);
            if (S.QuietNow)
            {   // quiet hours: say so, so a silent launcher isn't a mystery
                var quiet = Ui.Row(8, Ui.Glyph("", 12, Ui.Soft), Ui.T($"Quiet hours until {S.Settings.QuietTo}:00: nothing pops up, but everything still lands here.", 13, Ui.Soft));
                quiet.Margin = new Thickness(0, -8, 0, 16);
                DockPanel.SetDock(quiet, Dock.Top);
                root.Children.Add(quiet);
            }
            var list = new StackPanel();
            if (items.Count == 0)
                list.Children.Add(Ui.T("Nothing yet. Event alerts, new builds, finished downloads and news posts show up here.", 14.5, Ui.Soft, wrap: true));
            string group = null;
            var n = 0;
            foreach (var i in items)
            {
                var g = i.At.Date == DateTime.Today ? "Today" : i.At.Date == DateTime.Today.AddDays(-1) ? "Yesterday" : "Earlier";
                if (g != group) { group = g; list.Children.Add(Ui.Eyebrow(g).M(0, list.Children.Count == 0 ? 0 : 20, 0, 10)); }
                var row = Row(i);
                list.Children.Add(row);
                if (entering && n < 12) Ui.Enter(row, 30 * n++);
            }
            root.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 6, 0) });
            Children.Add(root);
        }

        /// <summary>One notification: its kind's icon, title, text, when, and a dot while it's unread. A click opens what it's about.</summary>
        FrameworkElement Row(InboxItem i)
        {
            var icon = new Border
            {
                Width = 38, Height = 38, CornerRadius = new CornerRadius(19), Background = Ui.B(Ui.Panel2), Margin = new Thickness(0, 0, 14, 0),
                Child = new TextBlock { Text = Icon(i.Kind), FontFamily = Ui.Icons, FontSize = 14, Foreground = Ui.B(Colour(i.Kind)), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            var dock = new DockPanel();
            DockPanel.SetDock(icon, Dock.Left);
            dock.Children.Add(icon);
            var when = Ui.T(Ui.Ago(i.At), 11.5, Ui.Dim);
            when.VerticalAlignment = VerticalAlignment.Top;
            when.Margin = new Thickness(12, 2, 0, 0);
            DockPanel.SetDock(when, Dock.Right);
            dock.Children.Add(when);
            if (!i.Read)
            {
                var dot = Ui.Dot(Ui.Red, 8);
                dot.Margin = new Thickness(12, 6, 0, 0);
                dot.VerticalAlignment = VerticalAlignment.Top;
                DockPanel.SetDock(dot, Dock.Right);
                dock.Children.Add(dot);
            }
            dock.Children.Add(Ui.Stack(Ui.T(i.Title, 14.5, i.Read ? Ui.Soft : Ui.Text, bold: !i.Read, wrap: true),
                                       string.IsNullOrEmpty(i.Text) ? null : Ui.T(i.Text, 12.5, Ui.Dim, wrap: true).M(0, 2)));
            var card = new Border
            {
                Child = dock, Padding = new Thickness(14, 12, 16, 12), Margin = new Thickness(0, 0, 0, 10), CornerRadius = new CornerRadius(Ui.RM - 2), Cursor = Cursors.Hand,
                Background = Ui.B(i.Read ? "#B3140F11" : "#E6181214"), BorderBrush = Ui.B(i.Read ? Ui.Line : Ui.Line2), BorderThickness = new Thickness(1),
            };
            System.Windows.Automation.AutomationProperties.SetName(card, i.Title);
            card.MouseEnter += (s, e) => card.BorderBrush = Ui.B("#7A6A6C");
            card.MouseLeave += (s, e) => card.BorderBrush = Ui.B(i.Read ? Ui.Line : Ui.Line2);
            card.MouseLeftButtonUp += (s, e) => { S.MarkInboxRead(i); Shell.OpenTarget(i.Page); };
            return card;
        }
    }
}
