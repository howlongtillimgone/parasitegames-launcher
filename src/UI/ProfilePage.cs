using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using ParasiteGames.Launcher.Core;

// ProfilePage.cs: the player's profile. A 3-column grid of cards:
//   top row:    Discord (name, roles, chat level)   |  RNG Quest card (two columns wide)
//   bottom row: Blackthorn (chapters, records, achievements; two columns wide)  |  Testing (tester points)
// Data comes from the bot (S.MyProfile, loaded by Load()) and, for Blackthorn, from the game's own save file on
// this PC (BlackthornProgress). Every part copes with missing data: signed out, not linked, not played yet.
namespace ParasiteGames.Launcher.UI
{
    /// <summary>
    /// Your profile (1.5): one page with them across the studio. Discord (roles, chat level), their RNG Quest card,
    /// Blackthorn's chapters and achievements from the save on this PC, and their tester stats. Opened from the
    /// account menu (top right).
    /// </summary>
    public class ProfilePage : Page
    {
        int ticks;   // counts Tick() calls (seconds) so the save file is only looked at every 5th

        /// <param name="shell">The window that shows the page.</param>
        public ProfilePage(MainWindow shell) : base(shell) { }

        /// <inheritdoc/>
        public override string Key => "profile";

        /// <summary>Blackthorn's art (the page leans on its chapters and achievements), or the default picture.</summary>
        public override ImageSource BackdropImage => S.Find("blackthorn-pc")?.Hero ?? base.BackdropImage;

        /// <inheritdoc/>
        public override double Darkness => 0.84;

        /// <inheritdoc/>
        public override double Veins => 0.3;

        // Redraw when: common state changes, a different profile object arrives (compared by identity, so a reload
        // always redraws), a problem message changes, or the game's save file was written (SaveStamp).
        protected override string Signature() =>
            $"{AccessSig}|{(S.MyProfile == null ? 0 : RuntimeHelpers.GetHashCode(S.MyProfile))}|{S.ProfileProblem}|{SaveStamp()}|{(S.MyBugs == null ? 0 : RuntimeHelpers.GetHashCode(S.MyBugs))}";

        // The save file's last-write time as text ("none" if there is no save, "?" if it can't be read). Used only in the signature.
        static string SaveStamp()
        {
            try { return File.Exists(BlackthornProgress.SavePath) ? File.GetLastWriteTimeUtc(BlackthornProgress.SavePath).Ticks.ToString() : "none"; }
            catch (Exception) { return "?"; }
        }

        /// <summary>Every 5 seconds, looks whether the game has saved (they may be playing it right now). Refresh only redraws if the save changed, so new achievements appear without a reload.</summary>
        public override void Tick()
        {
            if (++ticks % 5 == 0) Refresh();
        }

        /// <summary>Asks the bot for the profile again, then redraws. Runs on opening the page and from the REFRESH button.</summary>
        /// <remarks>async void: it is started from events and nobody waits for it.</remarks>
        public async void Load()
        {
            await Task.WhenAll(S.LoadProfile(), S.LoadMyBugs(), S.SyncAchievements(), S.LoadAchievementRarity());
            Refresh();
        }

        protected override void Build(bool entering)
        {
            // On first open, draw what we have now and fetch a fresh profile in the background (Load redraws when it arrives).
            // Not on a redraw, or the page would reload itself in a loop.
            if (entering) Load();
            Margin = new Thickness(56, 26, 56, 28);
            // p is null while loading, signed out or after an error; each part below handles that.
            var p = S.MyProfile;
            var d = p?.Obj("discord");
            var name = d?.Str("name") ?? S.Me.Obj("user")?.Str("name");
            var joined = d?.Long("joined") ?? 0;
            var refresh = Ui.Btn("SmallButton", Ui.IconText("", "REFRESH", 12), Load, "Load your profile again");
            refresh.VerticalAlignment = VerticalAlignment.Bottom;
            var root = new DockPanel();
            var head = Header("Your profile",
                S.Api.Token == null ? "Sign in with Discord to see your level, your RNG Quest card and your tester stats."
                : name == null ? "You across ParasiteGames"
                : joined > 0 ? $"{name} · in the ParasiteGames Discord since {DateTimeOffset.FromUnixTimeSeconds(joined).LocalDateTime:MMMM yyyy}" : name,
                S.Api.Token != null ? refresh : null);
            DockPanel.SetDock(head, Dock.Top);
            root.Children.Add(head);

            // Three equal columns, two rows that are as tall as their cards. Place(col, row, span, ...) puts each card;
            // the 4th card sits under the RNG Quest card, so the bottom row is 2 + 1 columns.
            var grid = new Grid();
            for (var i = 0; i < 3; i++) grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Place(grid, Ui.Card(DiscordPart(p)), 0, 0, 1, entering, 0);
            Place(grid, Ui.Card(RngQuestPart()), 1, 0, 2, entering, 60);
            Place(grid, Ui.Card(BlackthornPart(p)), 0, 1, 2, entering, 120);
            Place(grid, Ui.Card(TesterPart(p)), 2, 1, 1, entering, 180);
            if (S.Api.Token != null) Place(grid, Ui.Card(BugsPart()), 0, 2, 3, entering, 240);
            root.Children.Add(new ScrollViewer { Content = grid, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 6, 0) });
            Children.Add(root);
        }

        // Puts a card in the grid, spanning "span" columns, with 9 px gutters between cards and none at the outer edges
        // (the right gutter is dropped when the card ends in the last column).
        static void Place(Grid grid, Border card, int col, int row, int span, bool entering, int delay)
        {
            card.Margin = new Thickness(col == 0 ? 0 : 9, row == 0 ? 0 : 18, col + span == 3 ? 0 : 9, 0);
            Grid.SetColumn(card, col);
            Grid.SetRow(card, row);
            Grid.SetColumnSpan(card, span);
            grid.Children.Add(card);
            if (entering) Ui.Enter(card, delay);
        }

        // ===================================================================================== Discord
        // The Discord card: a sign-in button when signed out; otherwise avatar, name, a status line (staff / tester /
        // member), the chat level with an XP bar and rank, and the player's roles as small tags.
        FrameworkElement DiscordPart(Dictionary<string, object> p)
        {
            var sp = new StackPanel();
            sp.Children.Add(Ui.Row(8, Ui.Glyph("", 12, "#8C96FF"), Ui.Label("Discord")));
            if (S.Api.Token == null)
            {
                sp.Children.Add(Ui.T("Sign in to see your chat level, your roles and your tester stats.", 13.5, Ui.Soft, wrap: true).M(0, 12, 0, 14));
                var b = Ui.Btn("DiscordButton", Ui.IconText("", S.SigningIn ? "Waiting for your browser…" : "Sign in with Discord", 13, "#FFFFFF"), async () => await S.DoSignIn());
                b.HorizontalAlignment = HorizontalAlignment.Left;
                b.Padding = new Thickness(18, 0, 18, 0);
                sp.Children.Add(b);
                return sp;
            }
            // The name and avatar fall back to the sign-in answer (S.Me) while the full profile hasn't loaded.
            var d = p?.Obj("discord");
            var user = S.Me.Obj("user");
            var who = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
            var av = MainWindow.AvatarCircle(d?.Str("avatar") ?? user?.Str("avatar"), 58);
            DockPanel.SetDock(av, Dock.Left);
            who.Children.Add(av);
            var access = S.Access();
            var tester = access == AccessLevel.Tester || access == AccessLevel.TesterOffline;
            who.Children.Add(Ui.Stack(Ui.T(d?.Str("name") ?? user?.Str("name", "Signed in"), 21, "#FFFFFF", Ui.Oswald),
                                      Ui.T(S.Me.Bool("staff") ? "STAFF" + (tester ? " · TESTER" : "") : tester ? "BLACKTHORN TESTER" : access == AccessLevel.NotMember ? "NOT IN THE SERVER" : "MEMBER",
                                           10.5, tester ? "#FF6A60" : "#7BD08F", Ui.Oswald)).M(14, 6));
            sp.Children.Add(who);
            if (p == null)
            {
                sp.Children.Add(Ui.T(S.ProfileProblem ?? "Loading…", 13, Ui.Soft, wrap: true).M(0, 16));
                return sp;
            }
            // Chat level from the bot's levels: "into" XP of the "need" for the next level, and the rank among "of" members.
            var lv = p.Obj("level");
            if (lv != null)
            {
                long level = lv.Long("level"), into = lv.Long("into"), need = Math.Max(1, lv.Long("need")), rank = lv.Long("rank"), of = lv.Long("of");
                sp.Children.Add(Ui.Row(12, Ui.T($"LEVEL {level}", 30, "#FFFFFF", Ui.Oswald),
                                       rank > 0 ? Ui.T($"#{rank} of {of:N0}", 13, Ui.Gold, Ui.Oswald).M(0, 10) : null).M(0, 18, 0, 6));
                sp.Children.Add(Bar((double)into / need, Ui.Red));
                sp.Children.Add(Ui.T($"{into:N0} / {need:N0} XP to level {level + 1} · {lv.Long("messages"):N0} messages", 12, Ui.Soft, wrap: true).M(0, 7));
            }
            var roles = Strings(p.Obj("discord")?.Get("roles")).ToList();
            if (roles.Count > 0)
            {
                sp.Children.Add(Ui.Label("Roles").M(0, 18, 0, 8));
                var wrap = new WrapPanel();
                foreach (var r in roles)
                    wrap.Children.Add(new Border
                    {
                        CornerRadius = new CornerRadius(3), Background = Ui.B("#241B1B"), BorderBrush = Ui.B("#3A2E2E"), BorderThickness = new Thickness(1),
                        Padding = new Thickness(8, 3, 8, 4), Margin = new Thickness(0, 0, 6, 6), Child = Ui.T(r, 11.5, Ui.Text),
                    });
                sp.Children.Add(wrap);
            }
            return sp;
        }

        // ===================================================================================== RNG Quest
        // The RNG Quest card: needs a Discord sign-in and a linked Roblox account. Then it shows the same card picture
        // as /card in Discord (loaded in the background, click to enlarge) next to the Roblox name and a few buttons.
        FrameworkElement RngQuestPart()
        {
            var sp = new StackPanel();
            sp.Children.Add(Ui.Row(8, Ui.Glyph("", 12, Ui.Gold), Ui.Label("RNG Quest")));
            var linked = S.Me.Obj("roblox");
            if (S.Api.Token == null || linked == null)
            {
                sp.Children.Add(Ui.T(S.Api.Token == null ? "Sign in with Discord and link your Roblox account to see your RNG Quest card here: level, clan and best weapons."
                                                         : "Link your Roblox account to see your RNG Quest card here: level, clan and best weapons. Linking also gives you Verified Player and a one-time reward.",
                                     13.5, Ui.Soft, wrap: true).M(0, 12, 0, 14));
                if (S.Api.Token != null)
                {
                    var link = Ui.Btn("SmallButton", "LINK ROBLOX", Shell.OpenAccountMenu);
                    link.HorizontalAlignment = HorizontalAlignment.Left;
                    sp.Children.Add(link);
                }
                return sp;
            }
            // Picture on the left (fixed size, the card's shape), text and buttons filling the rest.
            var grid = new Grid { Margin = new Thickness(0, 14, 0, 0) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            var pic = new Border { Width = 392, Height = 206, CornerRadius = new CornerRadius(6), Background = Ui.B("#1A1414"), Cursor = Cursors.Hand };
            var side = Ui.Stack(Ui.T(linked.Str("display") ?? linked.Str("name"), 22, "#FFFFFF", Ui.Oswald), Ui.T($"@{linked.Str("name")}", 12.5, Ui.Soft),
                                Ui.T("Your level, clan and best weapons, from your RNG Quest save. The same card as /card in Discord.", 12.5, Ui.Soft, wrap: true).M(0, 10),
                                new WrapPanel
                                {
                                    Margin = new Thickness(0, 14, 0, 0),
                                    Children =
                                    {
                                        Ui.Btn("SmallButton", "REFRESH CARD", () => LoadCard(pic, true)).M(0, 0, 8, 8),
                                        Ui.Btn("SmallButton", "RNG QUEST", () => Shell.OpenGame("rngquest")).M(0, 0, 8, 8),
                                        Ui.Btn("SmallButton", "ROBLOX PROFILE", () => S.OpenUrl($"https://www.roblox.com/users/{linked.Str("id")}/profile")).M(0, 0, 8, 8),
                                    },
                                });
            side.Margin = new Thickness(22, 0, 0, 0);
            Grid.SetColumn(side, 1);
            grid.Children.Add(pic);
            grid.Children.Add(side);
            LoadCard(pic, false);
            sp.Children.Add(grid);
            return sp;
        }

        // Fetches the card picture into the box. fresh = true skips the cache (the REFRESH CARD button).
        // On failure the box shows why (or a hint to play the game once). async void: nobody waits for it.
        async void LoadCard(Border pic, bool fresh)
        {
            var img = await S.RngQuestCard(fresh);
            if (img != null)
            {
                pic.Child = null;
                pic.Background = new ImageBrush(img) { Stretch = Stretch.Uniform };
                // Clicking the card opens it large in the shared picture viewer, which is given the loaded image itself.
                pic.Tag = img;   // (the newest card: REFRESH CARD loads into the same box, so the click is hooked up only once)
                if (pic.Uid != "card-click")
                {
                    pic.Uid = "card-click";
                    pic.MouseLeftButtonUp += (s, e) => { if (pic.Tag is ImageSource shown) Shell.ShowLightbox(new List<GalleryItem> { new GalleryItem { Full = null, Caption = "Your RNG Quest card" } }, 0, shown); };
                }
            }
            else pic.Child = Ui.T(S.CardProblem ?? "No card yet: play RNG Quest once.", 12.5, Ui.Soft, wrap: true).M(14, 14, 14, 0);
        }

        // ===================================================================================== Blackthorn
        // The Blackthorn card, from the game's save on this PC (BlackthornProgress.Read; null if it was never played here):
        // four stats, a line of extras, a tile per chapter, and the achievement grid. Time played through the launcher
        // (from the bot's profile) is shown too when there is any.
        FrameworkElement BlackthornPart(Dictionary<string, object> p)
        {
            var sp = new StackPanel();
            sp.Children.Add(Ui.Row(8, Ui.Glyph("", 12, Ui.Red), Ui.Label("Blackthorn")));
            var save = BlackthornProgress.Read();
            var pt = p?.Obj("playtime");
            var launcherTime = pt?.Long("total") ?? 0;
            var all = BlackthornProgress.Achievements();
            // No save yet: say so, and still show the achievement list (all locked) so they know what is there to earn.
            if (save == null)
            {
                sp.Children.Add(Ui.T("Not played on this PC yet. Your chapters, records and achievements show here after you play the PC build.", 13.5, Ui.Soft, wrap: true).M(0, 12));
                if (launcherTime > 0) sp.Children.Add(Ui.T($"Played through the launcher: {Clock(launcherTime)} over {pt.Long("sessions")} sessions.", 12.5, Ui.Dim).M(0, 8));
                sp.Children.Add(Ui.Label($"Achievements · 0 of {all.Count} · 0 / {BlackthornProgress.MaxScore} G").M(0, 22, 0, 10));
                sp.Children.Add(AchievementGrid(all, null, S.AchievementRarity));
                return sp;
            }
            var got = all.Count(a => save.Achieved.Contains(a.Id));
            var stats = new UniformGrid { Columns = 4, Margin = new Thickness(0, 14, 0, 0) };
            stats.Children.Add(Ui.Stat(Clock(save.PlaySeconds), "Time played"));
            stats.Children.Add(Ui.Stat($"{BlackthornProgress.Chapters.Count(c => save.Completed.Contains(c.Id))} of {BlackthornProgress.Chapters.Length}", "Chapters finished"));
            stats.Children.Add(Ui.Stat($"{got} of {all.Count}", "Achievements"));
            stats.Children.Add(Ui.Stat($"{save.Score} G", $"of {BlackthornProgress.MaxScore} Gamerscore"));
            sp.Children.Add(stats);
            var more = new List<string>();
            more.Add(save.Catches == 0 ? "never caught" : save.Catches == 1 ? "caught once" : $"caught {save.Catches} times");
            if (save.Found > 0) more.Add($"{save.Found} pieces of evidence found");
            if (launcherTime > 0) more.Add($"{Clock(launcherTime)} in test builds through the launcher");
            sp.Children.Add(Ui.T(char.ToUpper(more[0][0]) + string.Join(" · ", more).Substring(1) + ".", 12.5, Ui.Dim, wrap: true).M(0, 10));

            // the chapters: one tile each (three across). Finished chapters are tinted red and show their best run;
            // others show "In progress" or "Not reached yet". The tile margins make the gutters between tiles only.
            var chapters = new UniformGrid { Columns = 3, Margin = new Thickness(0, 18, 0, 0) };
            var n = 0;
            foreach (var (id, title) in BlackthornProgress.Chapters)
            {
                n++;
                save.Best.TryGetValue(id, out var best);
                var done = save.Completed.Contains(id);
                var line = done && best != null ? Clock(best.Num("seconds")) + (best.Long("catches") == 0 ? " · never caught" : $" · caught {best.Long("catches")}×")
                         : done ? "Finished" : save.Reached.Contains(id) ? "In progress" : "Not reached yet";
                chapters.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(5), Background = Ui.B(done ? "#2A1413" : "#1A1414"), BorderBrush = Ui.B(done ? "#5A2422" : "#2E2424"), BorderThickness = new Thickness(1),
                    Padding = new Thickness(14, 10, 14, 11), Margin = new Thickness(n == 1 ? 0 : 5, 0, n == 3 ? 0 : 5, 0),
                    Child = Ui.Stack(Ui.T($"CHAPTER {n}" + (save.Hardcore.Contains(id) ? " · HARDCORE" : ""), 10.5, done ? "#FF6A60" : Ui.Dim, Ui.Oswald),
                                     Ui.T(title, 15.5, done || save.Reached.Contains(id) ? "#FFFFFF" : Ui.Soft, Ui.Oswald).M(0, 2),
                                     Ui.T((done && best != null ? "Best " : "") + line, 12, Ui.Soft).M(0, 3)),
                });
            }
            sp.Children.Add(chapters);
            var synced = p?.Obj("achievements");
            var achHead = new DockPanel { Margin = new Thickness(0, 22, 0, 10) };
            var onDiscord = !S.Settings.ShareAchievements ? Ui.T("Not on Discord (Settings)", 11.5, Ui.Dim)
                          : synced != null ? Ui.T($"On Discord · /achievements" + (S.AchievementPlayers > 1 ? $" · rarity among {S.AchievementPlayers} players" : ""), 11.5, "#8C96FF")
                          : Ui.T("Syncing to Discord…", 11.5, Ui.Dim);
            DockPanel.SetDock(onDiscord, Dock.Right);
            achHead.Children.Add(onDiscord);
            achHead.Children.Add(Ui.Label($"Achievements · {got} of {all.Count}"));
            sp.Children.Add(achHead);
            sp.Children.Add(AchievementGrid(all, save, S.AchievementRarity));
            return sp;
        }

        // The achievement tiles, two across. save is null when the game was never played here (everything shows locked).
        // A secret achievement stays hidden (name and description) until it is earned; a tooltip on an earned one gives the date.
        static FrameworkElement AchievementGrid(List<Achievement> all, BlackthornProgress save, Dictionary<string, double> rarity = null)
        {
            var grid = new UniformGrid { Columns = 2 };
            // earned first (newest first), then the rest in the game's order
            var order = all.Select((a, i) => (a, i)).OrderBy(x => save?.Achieved.Contains(x.a.Id) == true ? 0 : 1)
                           .ThenByDescending(x => save != null && save.AchievedOn.TryGetValue(x.a.Id, out var t) ? t : DateTime.MinValue)
                           .ThenBy(x => x.i).Select(x => x.a);
            foreach (var a in order)
            {
                var have = save?.Achieved.Contains(a.Id) == true;
                var hide = a.Secret && !have;
                var tile = new DockPanel();
                var icon = new Border
                {
                    Width = 38, Height = 38, CornerRadius = new CornerRadius(19), Background = Ui.B(have ? "#3A2A08" : "#1E1818"),
                    BorderBrush = Ui.B(have ? "#8A6A1A" : "#2E2626"), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Top,
                    Child = new TextBlock { Text = have ? "" : hide ? "" : "", FontFamily = Ui.Icons, FontSize = 15, Foreground = Ui.B(have ? Ui.Gold : Ui.Dim), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                };
                DockPanel.SetDock(icon, Dock.Left);
                tile.Children.Add(icon);
                var rare = rarity != null && rarity.TryGetValue(a.Id, out var pct) ? pct : (double?)null;
                var score = Ui.Stack(Ui.T($"{a.Gamerscore} G", 12.5, have ? Ui.Gold : Ui.Dim, Ui.Oswald),
                                     rare == null ? null : Ui.T(rare < 0.05 ? "nobody yet" : $"{rare:0.#}%", 10.5, rare < 10 ? "#D9A0FF" : Ui.Dim)).M(10, 1, 0, 0);
                score.VerticalAlignment = VerticalAlignment.Top;
                DockPanel.SetDock(score, Dock.Right);
                tile.Children.Add(score);
                tile.Children.Add(Ui.Stack(Ui.T(hide ? "Secret achievement" : a.Name, 13.5, have ? "#FFFFFF" : Ui.Soft, bold: true),
                                           Ui.T(hide ? (string.IsNullOrEmpty(a.Hint) ? "Keep playing to find it." : a.Hint) : a.Description, 11.5, have ? Ui.Soft : Ui.Dim, wrap: true).M(0, 2)));
                var border = new Border
                {
                    Child = tile, CornerRadius = new CornerRadius(5), Padding = new Thickness(10, 9, 12, 10), Margin = new Thickness(0, 0, 8, 8),
                    Background = Ui.B(have ? "#201A0C" : "#141010"), BorderBrush = Ui.B(have ? "#4A3A14" : "#241C1C"), BorderThickness = new Thickness(1),
                };
                if (have && save.AchievedOn.TryGetValue(a.Id, out var when)) border.ToolTip = $"Unlocked {when:d MMMM yyyy, HH:mm}";
                grid.Children.Add(border);
            }
            return grid;
        }

        // ===================================================================================== testing
        // The tester card, from the bot's tester stats: points this month (with the monthly rank) and all time, with counts of
        // bug reports, fixes and feedback. Players who aren't testers and have no points see what testing is and how to apply.
        FrameworkElement TesterPart(Dictionary<string, object> p)
        {
            var sp = new StackPanel();
            sp.Children.Add(Ui.Row(8, Ui.Glyph("", 12, "#FF6A60"), Ui.Label("Testing")));
            var t = p?.Obj("tester");
            if (t == null)
            {
                sp.Children.Add(Ui.T(S.Api.Token == null ? "Testers see their bug reports, fixes and feedback here." : S.ProfileProblem ?? "Loading…", 13.5, Ui.Soft, wrap: true).M(0, 12));
                return sp;
            }
            var month = t.Obj("month") ?? new Dictionary<string, object>();
            var ever = t.Obj("all") ?? new Dictionary<string, object>();
            if (!t.Bool("is_tester") && ever.Long("points") == 0 && ever.Long("reports") == 0)
            {
                sp.Children.Add(Ui.T("Blackthorn testers play the PC test build early and help shape it. Their bug reports, fixes and feedback count here, with a monthly leaderboard.", 13.5, Ui.Soft, wrap: true).M(0, 12));
                sp.Children.Add(Ui.T("Apply in the Discord, in the applications channel.", 12.5, Ui.Dim, wrap: true).M(0, 10, 0, 14));
                var b = Ui.Btn("SmallButton", "OPEN THE DISCORD", () => S.OpenUrl(S.Community?.Invite ?? S.Invite));
                b.HorizontalAlignment = HorizontalAlignment.Left;
                sp.Children.Add(b);
                return sp;
            }
            var rank = month.Long("rank");
            sp.Children.Add(Ui.Row(12, Ui.T(month.Long("points").ToString("N0"), 40, "#FFFFFF", Ui.Oswald),
                                   Ui.Stack(Ui.Label("Points this month"), rank > 0 ? Ui.T($"#{rank} on the board", 13, Ui.Gold, Ui.Oswald) : Ui.T("Not on the board yet", 12, Ui.Dim)).M(0, 10)).M(0, 10));
            sp.Children.Add(Counts(month).M(0, 10));
            sp.Children.Add(new Border { Height = 1, Background = Ui.B("#2A2020"), Margin = new Thickness(0, 16, 0, 14) });
            sp.Children.Add(Ui.Label("All time"));
            sp.Children.Add(Ui.T($"{ever.Long("points"):N0} points", 20, "#FFFFFF", Ui.Oswald).M(0, 6));
            sp.Children.Add(Counts(ever).M(0, 8));
            sp.Children.Add(Ui.T("Points: a bug report 1, a report that got fixed 2 more, a feedback form 1.", 11.5, Ui.Dim, wrap: true).M(0, 14));
            return sp;
        }

        // ===================================================================================== bug reports
        // The player's bug reports (from the launcher, /report or in-game) with their status from the bot's tracker, newest
        // first. A click opens the report in Discord.
        static string StatusColour(string status) =>
            status == "fixed" ? "#7BD08F" : status == "confirmed" ? "#F0A050" : status == "open" ? Ui.Gold : "#8A8A8A";

        FrameworkElement BugsPart()
        {
            var sp = new StackPanel();
            var report = Ui.Btn("SmallButton", Ui.IconText("", "REPORT A BUG", 12), () => Dialogs.BugReport(Shell));
            var head = new DockPanel();
            DockPanel.SetDock(report, Dock.Right);
            head.Children.Add(report);
            head.Children.Add(Ui.Row(8, Ui.Glyph("", 12, "#FF6A60"), Ui.Label(S.MyBugs?.Count > 0 ? $"Your bug reports · {S.MyBugsOpen} open" : "Your bug reports")));
            sp.Children.Add(head);
            if (S.MyBugs == null) { sp.Children.Add(Ui.T("Loading…", 13.5, Ui.Soft).M(0, 12)); return sp; }
            if (S.MyBugs.Count == 0)
            {
                sp.Children.Add(Ui.T("None yet. Found something odd? Report it with pictures: it's tracked, and you'll hear in its thread when it's fixed.", 13.5, Ui.Soft, wrap: true).M(0, 12));
                return sp;
            }
            foreach (var b in S.MyBugs.Take(8))
            {
                var status = b.Str("status") ?? "open";
                var pill = new Border { CornerRadius = new CornerRadius(3), Padding = new Thickness(7, 1, 7, 2), Background = Ui.B("#221A1A"), MinWidth = 96,
                                        Child = Ui.T((b.Str("label") ?? status).ToUpperInvariant(), 10.5, StatusColour(status), Ui.Oswald), VerticalAlignment = VerticalAlignment.Center };
                var game = S.FindFamily(b.Str("game"))?.Name ?? b.Str("game");
                var fixedIn = b.Str("fixed_in");
                var detail = game + " · " + Ui.Ago(DateTimeOffset.FromUnixTimeSeconds(b.Long("at")).LocalDateTime)
                             + (fixedIn != null ? $" · fixed in {fixedIn}" + (b.Bool("out") ? " (out now)" : " (coming)") : "");
                var row = new DockPanel { Margin = new Thickness(0, 10, 0, 0), Cursor = System.Windows.Input.Cursors.Hand, Background = System.Windows.Media.Brushes.Transparent };
                DockPanel.SetDock(pill, Dock.Left);
                row.Children.Add(pill);
                row.Children.Add(Ui.Stack(Ui.T(b.Str("title") ?? "a bug", 14, Ui.Text, wrap: true), Ui.T(detail, 11.5, Ui.Dim)).M(12, 0));
                var url = b.Str("url");
                if (url != null) row.MouseLeftButtonUp += (o, e) => S.OpenUrl(url);
                System.Windows.Automation.AutomationProperties.SetName(row, (b.Str("title") ?? "a bug") + ", " + (b.Str("label") ?? status));
                sp.Children.Add(row);
            }
            if (S.MyBugs.Count > 8) sp.Children.Add(Ui.T($"And {S.MyBugs.Count - 8} more: /bugs in the Discord lists them all.", 12, Ui.Dim).M(0, 12));
            return sp;
        }

        // Three small stats in a row: bug reports, fixed ones, feedback forms (for the month or for all time).
        static FrameworkElement Counts(Dictionary<string, object> s)
        {
            var g = new UniformGrid { Columns = 3 };
            g.Children.Add(Ui.Stat(s.Long("reports").ToString("N0"), "Bug reports"));
            g.Children.Add(Ui.Stat(s.Long("fixed").ToString("N0"), "Fixed"));
            g.Children.Add(Ui.Stat(s.Long("feedback").ToString("N0"), "Feedback"));
            return g;
        }

        // ===================================================================================== bits
        /// <summary>A thin progress bar: a dark track with a coloured fill.</summary>
        /// <param name="f">How full it is, 0 to 1 (clamped).</param>
        public static FrameworkElement Bar(double f, string colour)
        {
            // The fill and the rest are two star-sized columns, so the bar scales to any width without code-behind sizing.
            // (A star width can't be 0, hence the tiny minimum.)
            f = Math.Max(0, Math.Min(1, f));
            var g = new Grid { Height = 8 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.0001, f), GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.0001, 1 - f), GridUnitType.Star) });
            var back = new Border { CornerRadius = new CornerRadius(4), Background = Ui.B("#2A2020") };
            Grid.SetColumnSpan(back, 2);
            g.Children.Add(back);
            g.Children.Add(new Border { CornerRadius = new CornerRadius(4), Background = Ui.B(colour) });
            return g;
        }

        /// <summary>A play time as short text: "2h 05m", "7m 03s" or "42s".</summary>
        public static string Clock(double seconds)
        {
            var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
            return t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes:00}m" : t.TotalMinutes >= 1 ? $"{t.Minutes}m {t.Seconds:00}s" : $"{t.Seconds}s";
        }

        // The non-empty strings of a JSON array (anything else gives nothing). Used for the role names.
        static IEnumerable<string> Strings(object o)
        {
            if (o is IEnumerable e && !(o is string))
                foreach (var x in e)
                    if (x is string s && s.Length > 0) yield return s;
        }
    }
}
