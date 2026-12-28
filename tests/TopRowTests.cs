using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace BetterNotifications
{
    /// <summary>The row of pages at the top of the opened island, and how long the island waits after it changed its shape.</summary>
    static partial class Tests
    {
        static void TopRow() { Step("row stays", RowStays); Step("turn under the mouse", TurnUnderMouse); Step("double clicks", TopDoubleClicks); Step("stay after a change", StayAfterChange); Step("stay in real time", StayRealTime); }

        /// <summary>Every page in every state, language and size: the row has one place, and nothing of a page is on it.</summary>
        static void RowStays()
        {
            string lang = Lang.Code;
            var bad = new List<string>();
            int seen = 0;
            WithFolder(dir =>
            {
                var cfg = new Settings { Island = IslandMode.Compact };
                foreach (var info in IslandPanels.All) cfg.SetPage(info.Key, true);
                var state = new DiscordState { Status = DiscordStatus.Ready, InVoice = true, ShareKnown = true };
                var song = new MediaInfo { AppId = "Fake.Player", Title = "Song", Artist = "Band", Length = TimeSpan.FromMinutes(3), CanToggle = true };
                using (var f = new IslandForm(cfg, HereOnly(), Path.Combine(dir, "i.ini"), Path.Combine(dir, "d.dat")) { FakeNow = new DateTime(2030, 3, 14, 21, 47, 0) })
                    foreach (float k in new[] { 1f, 1.25f, 1.5f, 2f })
                    {
                        Rectangle? row = null;
                        foreach (var code in Lang.Available.Select(l => l.Key))
                        {
                            Lang.Use(code);
                            foreach (var info in IslandPanels.All)
                            {
                                var scenes = new[] { "" };
                                if (info.Make != null) using (var p = info.Make()) scenes = p.Scenes;
                                foreach (var scene in scenes)
                                    foreach (var menu in info.Key == "discord" ? new[] { IslandMenu.None, IslandMenu.Channels, IslandMenu.Sounds, IslandMenu.Edit, IslandMenu.Windows } : info.Key == "media" ? new[] { IslandMenu.None, IslandMenu.Outputs } : new[] { IslandMenu.None })
                                    {
                                        f.Prepare(true, info.Key, scene, menu, state, song, null, k, 0, 0, false);
                                        var l = f.CurrentLayout;
                                        seen++;
                                        Action<bool, string> need = (ok, what) => { if (!ok) bad.Add(what + ": " + info.Key + "/" + scene + "/" + menu + " " + code + " k=" + k); };
                                        if (row == null) row = l.PickerRow;
                                        need(l.PickerRow == row.Value && l.Picker.All(r => r.Y == row.Value.Y && r.Height == row.Value.Height), "the row moved");
                                        need(l.PickerRow.Y >= 6 * k && l.PickerRow.Y <= 14 * k, "the row is not at the top");
                                        var content = l.Items.Where(i => i.Kind != Kind.Page).ToList();
                                        need(content.Count > 0 && content.All(i => i.Rect.Y >= l.PickerRow.Bottom + (int)(4 * k)), "content on the row");
                                        need(content.All(i => i.Rect.Bottom <= l.Size.Height), "content below the edge");
                                        need(l.Picker.All(r => { var t = IslandPicker.Label(r, 90 * k, l.Size.Width, k); return t.Y >= l.PickerRow.Bottom && t.Bottom < l.Size.Height; }), "no room for the name");
                                    }
                            }
                        }
                    }
            });
            Lang.Use(lang);
            Eq(true, seen > 1500, "looked at all of them: " + seen);
            Eq("", string.Join(" | ", bad.Take(4)), "the row, " + bad.Count + " failures");
            foreach (float k in new[] { 1f, 1.25f, 2f })
            {
                Func<int, float, Layout> of = (pages, high) => IslandLayout.Expanded(new IslandView { Page = IslandPage.Panel, Pages = pages, NameWidth = 40 * k, Room = 500, Build = l => Math.Min(high, l.MostHeight) }, k);
                Eq(true, Math.Abs(of(3, 9999).Size.Height - 500 * k) <= 1 && Math.Abs(of(1, 9999).Size.Height - 500 * k) <= 1, "the tallest page fills the room and no more, k=" + k);
                Eq(true, of(1, 100).Size.Height < of(2, 100).Size.Height && of(1, 100).Picker == null, "one page: no row, no room for one");
            }
        }

        static Point Middle(Rig r, int page) { var p = r.Form.CurrentLayout.Picker[page]; return new Point(r.Form.Bounds_.X + p.X + p.Width / 2, r.Form.Bounds_.Y + p.Y + p.Height / 2); }

        static void TurnUnderMouse()
        {
            foreach (bool animations in new[] { false, true })
                using (var r = new Rig(animations))
                {
                    r.Page.High = 500; r.Other.High = 30;
                    r.Form.Open_(); r.Form.SetMoving(true, 5000); r.Form.Kick_(); r.Form.Snapshot().Dispose();
                    r.World.At = Middle(r, 1);
                    r.Form.ClickAt_(r.World.At);
                    if (animations) r.Form.SetTurn(5000);
                    r.Form.Kick_();
                    Eq("clock True", r.Form.PageNow + " " + (r.Form.Bounds_.Height < 200), "from the tallest to the shortest, animations=" + animations);
                    Eq(true, r.Form.Bounds_.Contains(r.World.At), "the mouse is still on the island");
                    var row = r.Form.CurrentLayout.PickerRow;
                    int y = r.World.At.Y - r.Form.Bounds_.Y;
                    Eq(true, y >= row.Top && y < row.Bottom, "and on the row");
                    r.World.At = Middle(r, 0);
                    r.Form.ClickAt_(r.World.At);
                    Eq("outputs", r.Form.PageNow, "the other button is where it is seen, also at once");
                }
        }

        static void TopDoubleClicks()
        {
            var was = IslandPanel.DoubleClickTime;
            IslandPanel.DoubleClickTime = () => 3000;
            try
            {
                // The island opens under the mouse, and the row is where the closed island was
                using (var r = new Rig())
                {
                    r.Form.Registry = DemoPanel.Pages(9); r.Form.RunHeadless(false);
                    r.Form.Open_(); r.Form.Turn_(r.Form.Registry[0].Key); r.Form.Collapse();
                    int tried = 0;
                    for (int x = r.Form.Bounds_.X + 6; x < r.Form.Bounds_.Right - 6; x += 5)
                    {
                        r.World.At = new Point(x, r.Form.Bounds_.Y + 20);
                        r.Form.ClickAt_(r.World.At);
                        Eq(true, r.Form.Expanded, "a click opens it");
                        var under = r.Form.At_(new Point(x - r.Form.Bounds_.X, r.World.At.Y - r.Form.Bounds_.Y));
                        if (under != null && under.Kind == Kind.Page && under.Index != 0) tried++;
                        r.Form.ClickAt_(r.World.At);
                        Eq("True " + r.Form.Registry[0].Key, r.Form.Expanded + " " + r.Form.PageNow, "the second click of a double click does not turn the page");
                        r.Form.Collapse();
                    }
                    Eq(true, tried > 0, "there was a button under it");
                    r.World.At = new Point(r.Form.Bounds_.X + 10, r.Form.Bounds_.Y + 20); r.Form.ClickAt_(r.World.At);
                    r.World.At = Middle(r, 5); r.Form.ClickAt_(r.World.At);
                    Eq(r.Form.Registry[5].Key, r.Form.PageNow, "a click elsewhere works at once");
                    r.Form.ClickAt_(r.World.At);
                    Eq(r.Form.Registry[5].Key, r.Form.PageNow, "a double click on a button turns once");
                }
            }
            finally { IslandPanel.DoubleClickTime = was; }
        }

        static bool Long(int ms) { return ms > 4000 && ms <= 5000; }

        static void StayAfterChange()
        {
            using (var r = new Rig())
            {
                Func<Point> bottom = () => new Point(r.Form.Bounds_.X + 30, r.Form.Bounds_.Bottom - 5);
                Action open = () => { r.Form.Collapse(); r.Page.High = 400; r.Other.High = 30; r.World.At = new Point(-500, -500); r.Form.Open_(); if (r.Form.PageNow != "outputs") { r.Form.Turn_("outputs"); r.Form.Collapse(); r.Form.Open_(); } r.World.At = bottom(); r.Form.Enter_(); };
                open(); r.Form.Leave_(); Eq(650, r.Form.ClosingIn, "leaving without a change: as before");
                r.Form.Enter_(); Eq(0, r.Form.ClosingIn, "coming back cancels it");

                // The user made it shorter
                r.Page.OnClick = () => { r.Page.High = 100; r.Page.Change(); };
                var line = r.Item(3).Rect;
                r.Form.ClickAt_(new Point(r.Form.Bounds_.X + line.X + 3, r.Form.Bounds_.Y + line.Y + 3));
                Eq(true, r.Form.Bounds_.Height < 200 && !r.Form.Bounds_.Contains(r.World.At), "a click made it short, the mouse is where its bottom was");
                r.Form.Leave_();
                Eq("True True", r.Form.Expanded + " " + Long(r.Form.ClosingIn), "it stays for five seconds");
                r.Form.Enter_(); Eq(0, r.Form.ClosingIn, "coming back cancels that too");
                r.Form.Leave_(); Eq(true, Long(r.Form.ClosingIn), "leaving again within them: the rest of them");
                r.Form.CloseNow_(); Eq("False 0", r.Form.Expanded + " " + r.Form.ClosingIn, "then it closes, and no timer is left");
                r.Page.OnClick = null;
                r.World.At = new Point(960, 12); r.Form.Open_(); r.Form.Leave_(); Eq(650, r.Form.ClosingIn, "the next time nothing of it is left");

                // Pages, by click and by wheel
                open(); r.World.At = Middle(r, 1); r.Form.ClickAt_(r.World.At); r.Form.Leave_(); Eq(true, Long(r.Form.ClosingIn), "a page turned by a click");
                open(); r.Form.Wheel_(r.Form.CurrentLayout.Items.First(i => i.Kind == Kind.Page), 1); r.Form.Leave_(); Eq("clock True", r.Form.PageNow + " " + Long(r.Form.ClosingIn), "by the wheel");
                open(); r.Form.StayMs = 700; r.World.At = Middle(r, 1); r.Form.ClickAt_(r.World.At); System.Threading.Thread.Sleep(100); r.Form.Leave_(); Eq(650, r.Form.ClosingIn, "when they are nearly over, the usual wait is the least");
                r.Form.StayMs = 5000;

                // It changed by itself
                open(); r.Page.High = 100; r.Page.Change(); r.Form.Leave_(); Eq(true, Long(r.Form.ClosingIn), "shorter by itself under a resting mouse");
                open(); r.World.At = new Point(5, 900); r.Form.Leave_(); r.Page.High = 100; r.Page.Change(); Eq(650, r.Form.ClosingIn, "shorter while the mouse is away: nothing to wait for");
                open(); r.Page.High = 450; r.Page.Change(); r.Form.Leave_(); Eq(650, r.Form.ClosingIn, "taller by itself: the mouse left on its own");
                open(); r.Page.Change(); r.Form.Leave_(); Eq(650, r.Form.ClosingIn, "a change of the content alone does not count");

                // What closes at once goes on doing so
                Action turned = () => { open(); r.World.At = Middle(r, 1); r.Form.ClickAt_(r.World.At); r.World.At = new Point(5, 900); r.Form.Leave_(); };
                turned(); r.Other.Shut(); Eq("False 0", r.Form.Expanded + " " + r.Form.ClosingIn, "a page that closes it");
                turned(); r.Form.Hide_(); Eq("False 0", r.Form.Expanded + " " + r.Form.ClosingIn, "hiding");
                r.Form.RunHeadless(false);
                turned(); r.Form.Type_(r.Item(1)); Eq(0, r.Form.ClosingIn, "while writing it stays");
                r.Form.Key_(Keys.Escape, true); r.Form.Key_(Keys.Escape, false); Eq(650, r.Form.ClosingIn, "Esc: as before");
                turned(); r.Form.Type_(r.Item(1)); r.World.Now = FakeWorld.Mail; r.Form.LostKeyboard(); Eq(650, r.Form.ClosingIn, "a click elsewhere while writing: as before");
            }
            using (var r = new Rig(false, p => p.Files = true))
            {
                r.Page.High = 30; r.Other.High = 400;
                r.Form.Open_(); r.Form.Turn_("clock"); r.World.At = new Point(960, 300);
                Eq(true, r.Form.FilesOver() && r.Form.PageNow == "outputs", "files over another page");
                r.Form.FilesGone(); Eq(true, r.Form.ClosingIn > 4000 && r.Form.ClosingIn <= 5000, "and away: the page has changed under the file, so it stays for a while");
            }
        }

        static void StayRealTime()
        {
            using (var r = new Rig())
            {
                r.Form.StayMs = 1300;
                r.Page.High = 500; r.Other.High = 30;
                r.Form.Open_();
                r.World.At = Middle(r, 1);
                var clock = System.Diagnostics.Stopwatch.StartNew();
                r.Form.ClickAt_(r.World.At);
                r.Form.Leave_();
                while (r.Form.Expanded && clock.ElapsedMilliseconds < 6000) { Application.DoEvents(); System.Threading.Thread.Sleep(5); }
                Eq(true, !r.Form.Expanded && clock.ElapsedMilliseconds >= 1200, "open for as long as it should, then closed: " + clock.ElapsedMilliseconds + " ms");
                Eq("0 False", r.Form.ClosingIn + " " + r.Form.Ticking, "nothing runs once closed");
            }
        }
    }
}
