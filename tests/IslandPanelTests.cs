using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace BetterNotifications
{
    /// <summary>Tests of what all pages of the island share: the picker, the settings, the text box, the clock, the colour and the motion. No window, no clipboard.</summary>
    static partial class Tests
    {
        static void PanelSteps()
        {
            Step("page settings", PageSettings); Step("picker", PagePicker); Step("text box", TextBoxKeys); Step("clock", IslandClockText); Step("motion", IslandMoves); Step("tint", IslandColours); Step("pages", PanelPages);
        }

        static void PageSettings()
        {
            Eq("media discord hub", string.Join(" ", IslandPanels.All.Where(p => p.Make == null).Select(p => p.Key)), "the island's own pages and their order");
            Eq(true, IslandPanels.All.All(p => IslandPanels.ValidKey(p.Key)) && IslandPanels.All.Select(p => p.Key).Distinct().Count() == IslandPanels.All.Length, "keys can be written to the settings file and are not used twice");
            Eq("False False False True", string.Join(" ", new[] { "", "a=b", "Media", "media2" }.Select(k => IslandPanels.ValidKey(k).ToString())), "small letters and digits only");

            var media = IslandPanels.Find("media");
            var s = new Settings();
            s.SetPage("media", false);
            Eq("False False", s.IslandMedia + " " + s.PageOn(media), "the three old pages keep their old settings");
            var on = new PanelInfo("tools", true, () => new DemoPanel(Glyph.Star)); var off = new PanelInfo("quiet", false, () => new DemoPanel(Glyph.Star));
            Eq("True False", s.PageOn(on) + " " + s.PageOn(off), "a page nobody touched is as it was made");
            s.SetPage("tools", false); s.SetPage("quiet", true); s.IslandClock = IslandClock.Date;
            var b = Settings.Parse(s.Serialize());
            Eq("False True False Date", b.PageOn(on) + " " + b.PageOn(off) + " " + b.PageOn(media) + " " + b.IslandClock, "pages and clock survive save and load");
            Eq(s.Serialize(), b.Serialize(), "also pages this version does not know");
            var copy = s.Clone(); copy.SetPage("tools", true);
            Eq(false, s.PageOn(on), "a copy of the settings has pages of its own");
            Eq(IslandClock.Time, Settings.Parse("Island=Compact").IslandClock, "older settings: the clock shows the time");
            Eq(IslandClock.Time, Settings.Parse("IslandClock=99").IslandClock, "a bad value is the default");
            Eq("False True", Settings.Parse("IslandHub=0").PageOn(IslandPanels.Find("hub")) + " " + Settings.Parse("IslandHub=1").PageOn(IslandPanels.Find("hub")), "settings of an older version still switch the pages");
        }

        static void PagePicker()
        {
            foreach (bool rtl in new[] { false, true })
                foreach (float k in new[] { 1f, 1.25f, 1.5f, 2f })
                    foreach (int n in new[] { 2, 3, 8, 15 })
                        for (int cur = 0; cur < n; cur++)
                        {
                            bool more;
                            string what = n + " pages, at " + cur + ", k=" + k + ", rtl=" + rtl;
                            var row = IslandPicker.Row(100, k);
                            var p = IslandPicker.Place(n, cur, 60 * k, 100, k, rtl, out more);
                            if (n == 15) Eq(true, more, "too many to fit: " + what); else if (n == 3) Eq(false, more, "three fit: " + what);
                            Eq(true, p[cur].Left >= row.Left - 1 && p[cur].Right <= row.Right + 1, "the open page is always in sight: " + what);
                            Eq(true, more || IslandPicker.Fade(p[cur], row, k) > .99f, "and not faded: " + what);
                            bool touch = true;
                            for (int i = 1; i < n; i++) if (Math.Abs(rtl ? p[i].Right - p[i - 1].Left : p[i].Left - p[i - 1].Right) > 1) touch = false;
                            Eq(true, touch, "in order, without gaps: " + what);
                            if (cur + 1 < n) Eq(true, IslandPicker.Fade(p[cur + 1], row, k) > .3f, "the next page can be seen and clicked: " + what);
                        }
            int sum = 0;
            Eq("0 0 1 0 -1", string.Join(" ", new[] { 40, 40, 40, 100, -120 }.Select(d => IslandForm.Notches(ref sum, d).ToString())), "small steps of a touchpad add up to a notch; turning round starts again");
        }

        static void TextBoxKeys()
        {
            string clip = null; int changed = 0, sent = 0, gone = 0;
            var t = new IslandTextField { MaxLength = 20 };
            t.Copy = x => clip = x; t.Paste = () => clip;
            t.Changed += () => changed++; t.Submitted += () => sent++; t.Cancelled += () => gone++;
            Action<string> type = x => { foreach (char c in x) t.Char(c); };
            Func<string> all = () => t.Text + "|" + t.Caret + "|" + t.SelectionLength;

            type("hello big world");
            Eq("hello big world|15|0", all(), "typing");
            Eq(15, changed, "each letter tells the page");
            t.Key(Keys.Left, true, false); Eq(10, t.Caret, "Ctrl+Left goes a word back");
            t.Key(Keys.Left, true, true); Eq("big ", t.Selected, "with Shift it selects");
            t.Key(Keys.X, true, false); Eq("hello world|6|0 big ", all() + " " + clip, "cut");
            t.Key(Keys.Home, false, false); t.Key(Keys.V, true, false); Eq("big hello world|4|0", all(), "paste");
            t.Key(Keys.A, true, false); t.Key(Keys.C, true, false); Eq("big hello world", clip, "copy all");
            t.Key(Keys.Right, false, false); Eq("15 0", t.Caret + " " + t.SelectionLength, "an arrow ends the selection at its side");
            t.Key(Keys.Back, true, false); Eq("big hello ", t.Text, "Ctrl+Backspace takes a word");
            t.Key(Keys.Home, false, false); t.Key(Keys.Delete, false, false); Eq("ig hello |0|0", all(), "Delete");
            t.Key(Keys.End, false, true); t.Char('x'); Eq("x|1|0", all(), "typing replaces the selection");
            int before = changed; clip = null;
            t.Key(Keys.V, true, false); t.Key(Keys.C, true, false); t.Key(Keys.Home, false, false); t.Key(Keys.Back, false, false); t.Char('\r');
            Eq("x " + before + " True", t.Text + " " + changed + " " + (clip == null), "nothing to paste, copy or delete: nothing happens");

            t.Text = "a\U0001F338e\u0301b";
            t.Key(Keys.Left, false, false); t.Key(Keys.Left, false, false); Eq(3, t.Caret, "an accent stays with its letter");
            t.Key(Keys.Left, false, false); Eq(1, t.Caret, "an emoji is one step");
            t.Key(Keys.Delete, false, false); Eq("ae\u0301b", t.Text, "and is deleted whole");

            t.Text = "";
            t.Insert("\u65E5\u672C\u8A9E"); Eq("\u65E5\u672C\u8A9E|3|0", all(), "text of an input method comes in one piece");
            t.Text = ""; clip = "one\r\ntwo\tthree"; t.Key(Keys.V, true, false); Eq("one two three", t.Text, "pasted lines become one");
            t.Insert(new string('y', 50)); Eq(20, t.Text.Length, "not longer than allowed");
            t.Text = new string('y', 19); t.Insert("\U0001F338"); Eq(19, t.Text.Length, "an emoji is not cut in half at the end");

            t.Text = "\u0645\u0631\u062D\u0628\u0627"; Eq(true, t.RightToLeft, "Arabic text runs from the right");
            t.Key(Keys.Left, false, false); Eq(5, t.Caret, "there the left arrow goes on");
            t.Key(Keys.Right, false, false); Eq(4, t.Caret, "and the right arrow goes back");

            Eq(true, t.Key(Keys.Enter, false, false) && t.Key(Keys.Escape, false, false) && sent == 1 && gone == 1, "Enter and Esc");
            Eq(false, t.Key(Keys.F5, false, false) || t.Key(Keys.Z, false, false), "other keys are not for it");

            // On screen: where the mouse points, and where the caret is drawn
            var box = new Rectangle(10, 10, 200, 32);
            using (var bmp = new Bitmap(220, 60)) using (var g = Graphics.FromImage(bmp))
            {
                var c = new IslandCanvas { G = g };
                t.MaxLength = 500; t.Text = "hello world"; t.Focused = true;
                t.PointAt(box.X, box, 1f, false); t.Draw(c, box, false);
                Eq("0 20", t.Caret + " " + t.CaretAt.X, "a click at the start");
                t.PointAt(box.Right, box, 1f, true); Eq("11 11", t.Caret + " " + t.SelectionLength, "Shift and a click at the end selects");
                t.Text = string.Join(" ", Enumerable.Repeat("long", 40)); t.Draw(c, box, false);
                Eq(true, t.CaretAt.X > box.X + 100 && t.CaretAt.X < box.Right, "a long text moves so that the caret can be seen");
                int mid = t.CaretAt.X - 60; t.PointAt(mid, box, 1f, false); t.Draw(c, box, false);
                Eq(true, Math.Abs(t.CaretAt.X - mid) <= 6, "a click into the moved text puts the caret under the mouse");
                Eq(true, c.NextMs > 0 || SystemInformation.CaretBlinkTime <= 0, "the caret asks for the next picture");
            }
        }

        static void IslandClockText()
        {
            var at = new DateTime(2030, 3, 14, 21, 7, 0);
            Eq("21:07", IslandTime.Time(at, CultureInfo.GetCultureInfo("tr-TR")), "24 hours where Windows says so");
            Eq("9:07 PM", IslandTime.Time(at, CultureInfo.GetCultureInfo("en-US")).Replace('\u202F', ' '), "AM and PM where Windows says so");
            Eq("60030 30030 1030", IslandTime.UntilNext(at) + " " + IslandTime.UntilNext(at.AddSeconds(30)) + " " + IslandTime.UntilNext(at.AddSeconds(59)), "it wakes up just after the full minute");
            string before = Lang.Code;
            try
            {
                Lang.Use("en"); Eq("Thu, Mar 14", IslandTime.Date(at), "date in English");
                Lang.Use("tr"); Eq("14 Mar Per", IslandTime.Date(at), "date in Turkish");
                foreach (string code in Lang.Available.Select(l => l.Key)) { Lang.Use(code); Eq(true, IslandTime.Date(at).Contains("14"), "the day of our calendar in " + code); }
                Lang.Use("ar"); Eq(false, IslandTime.Date(at).Any(c => c >= 'A' && c <= 'z'), "the date in Arabic has Arabic names");
            }
            finally { Lang.Use(before); }
            Eq(new Size(46, 13), IslandLayout.RestSize(IslandMode.Compact, false, 1f, false, 0), "no clock: the notch");
            Eq(new Size(78, 28), IslandLayout.RestSize(IslandMode.Notch, false, 1f, false, 50), "the clock makes room for itself");
            Eq(IslandLayout.RestSize(IslandMode.Title, true, 1f, false), IslandLayout.RestSize(IslandMode.Title, true, 1f, false, 50), "while something plays, the bar belongs to it");
        }

        static void IslandMoves()
        {
            foreach (IslandMotion.Move m in Enum.GetValues(typeof(IslandMotion.Move)))
            {
                Eq("40 254 40", IslandMotion.At(40, 254, 0, m) + " " + IslandMotion.At(40, 254, 1, m) + " " + IslandMotion.At(254, 40, 1, m), m + " starts and ends exactly");
                float most = 0, least = 999; bool turned = false; float last = 40;
                for (float t = 0; t <= 1; t += .01f)
                {
                    float up = IslandMotion.At(40, 254, t, m), down = IslandMotion.At(254, 13, t, m);
                    most = Math.Max(most, up); least = Math.Min(least, down);
                    if (up < last - .01f && up < 254) turned = true;
                    last = up;
                }
                Eq(true, most <= 254 + 214 * .035f && least >= 13 * .9f, m + " goes past the end only a little");
                Eq(false, turned, m + " never falls back below the end");
                Eq(m != IslandMotion.Move.Glide, most > 254.5f, m + (m == IslandMotion.Move.Glide ? " does not overshoot" : " has a soft spring"));
                Eq(true, IslandMotion.Ms(m) >= 150 && IslandMotion.Ms(m) <= 350, m + " is short");
            }
        }

        static void IslandColours()
        {
            Eq(IslandTint.Neutral, IslandTint.Of(null), "no cover: neutral");
            Func<Color, Bitmap> flat = c => { var b = new Bitmap(60, 60); using (var g = Graphics.FromImage(b)) g.Clear(c); return b; };
            using (var grey = flat(Color.FromArgb(90, 92, 94))) Eq(IslandTint.Neutral, IslandTint.Of(grey), "grey cover: neutral");
            using (var clear = new Bitmap(60, 60)) Eq(IslandTint.Neutral, IslandTint.Of(clear), "see-through cover: neutral");
            foreach (var c in new[] { Color.Navy, Color.DarkRed, Color.Blue, Color.Yellow, Color.DarkGreen, Color.Magenta, Color.FromArgb(40, 20, 60) })
                using (var b = flat(c))
                {
                    var a = IslandTint.Of(b);
                    double back = IslandTint.Luminance(Color.FromArgb(13, 13, 16));
                    Eq(true, (IslandTint.Luminance(a) + .05) / (back + .05) >= 4.5, "readable on the dark back: " + c.Name);
                    double turn = Math.Abs(a.GetHue() - c.GetHue()); turn = Math.Min(turn, 360 - turn);
                    Eq(true, turn < 8, "and still the same colour: " + c.Name);
                }
            using (var mixed = flat(Color.FromArgb(60, 60, 62)))
            {
                using (var g = Graphics.FromImage(mixed)) g.FillRectangle(Brushes.OrangeRed, 0, 0, 30, 30);
                Eq(true, IslandTint.Of(mixed).GetHue() < 30, "a vivid part counts more than a grey rest");
            }
        }

        static void PanelPages()
        {
            string dir = Path.Combine(Path.GetTempPath(), "bn-test-" + Guid.NewGuid().ToString("N"));
            string lang = Lang.Code;
            var ready = new DiscordState { Status = DiscordStatus.Ready };
            try
            {
                // Laying out: units, margins, mirroring
                foreach (bool rtl in new[] { false, true })
                {
                    var l = new PanelLayout(1.5f, rtl);
                    var a = l.Add(1, 7, 0, 0, 100, 20); var keep = l.Add(2, 0, 0, 30, 100, 20, false); var quiet = l.Text(3, 0, 0, 60, PanelLayout.Width, 20);
                    Eq(rtl ? new Rectangle(540 - 24 - 150, 24, 150, 30) : new Rectangle(24, 24, 150, 30), a.Rect, "inside the margins, mirrored in right-to-left");
                    Eq(24, keep.Rect.X, "unless it asks not to be");
                    Eq(true, quiet.Quiet && l.Find(1, 7) == a && l.Find(1) == null, "text is not for the mouse; items are found by id and index");
                    var s = l.Slider(4, 0, 0, 90, 200, 20);
                    Eq(rtl ? "1 0" : "0 1", l.SliderValue(s, new Point(s.Rect.Left, 0)) + " " + l.SliderValue(s, new Point(s.Rect.Right, 0)), "a slider starts where reading starts");
                }

                using (var f = new IslandForm(new Settings { Island = IslandMode.Compact }, HereOnly(), Path.Combine(dir, "i.ini"), Path.Combine(dir, "d.dat")) { FakeNow = new DateTime(2030, 3, 14, 21, 7, 0) })
                {
                    DemoPanel demo = null;
                    f.Registry = IslandPanels.All.Where(p => p.Make == null).Concat(new[] { new PanelInfo("outputs", true, () => demo = new DemoPanel(Glyph.Star)) }).Concat(DemoPanel.Pages(12).Where(p => p.Key != "outputs")).ToArray();
                    foreach (string code in new[] { "en", "ar" })
                        foreach (float k in new[] { 1f, 1.25f, 1.5f, 2f })
                        {
                            Lang.Use(code);
                            using (var b = f.Preview(true, "outputs", "", IslandMenu.None, ready, null, null, k, 0, 0, false))
                            {
                                var l = f.CurrentLayout;
                                Eq(l.Size, b.Size, "a page of its own draws, " + code + " k=" + k);
                                Eq(true, l.Items.All(i => i.Kind == Kind.Page || new Rectangle(Point.Empty, l.Size).Contains(i.Rect)), "and stays inside the island");
                                Eq(6, l.Items.Count(i => i.Kind == Kind.Panel), "with all its items");
                                var line = l.Items.First(i => i.Id == 2 && i.Index == 1);
                                var hit = l.At(new Point(line.Rect.X + 5, line.Rect.Y + 5));
                                Eq(true, hit == line, "its rows can be clicked");
                                Eq(null, l.At(new Point(l.Items.First(i => i.Id == 4).Rect.X + 5, l.Items.First(i => i.Id == 4).Rect.Y + 5)), "its text cannot");
                            }
                        }
                    Lang.Use("en");
                    f.Preview(true, "outputs", "", IslandMenu.None, ready, null, null, 1f, 0, 0, false).Dispose();
                    Eq(false, demo.Log.Contains("start"), "pictures do not start a page");
                    int high = f.CurrentLayout.Size.Height;
                    demo.Click(f.CurrentLayout.Items.First(i => i.Id == 2 && i.Index == 0));
                    Eq("Call the bank", demo.Lines[0], "a click reaches the page");
                    Eq("True True False", demo.Wheel(null, 1) + " " + demo.Wheel(null, 1) + " " + demo.Wheel(null, 1), "a list scrolls as far as it goes");
                    demo.Lines.Clear(); f.PreviewAgain();
                    Eq(true, f.CurrentLayout.Size.Height < high, "less content, lower island");
                    demo.Field.Insert("New one"); demo.Field.Key(Keys.Enter, false, false);
                    Eq("New one,", demo.Lines[0] + "," + demo.Field.Text, "Enter in its text box");

                    // While it opens, closes and turns to another page
                    f.PreviewAgain(); f.Snapshot().Dispose();
                    var full = f.CurrentLayout.Size;
                    foreach (bool open in new[] { true, false })
                        for (int ms = 0; ms <= 340; ms += 20)
                            using (var b = f.PreviewMoving(open, ms))
                            {
                                if (b.Width % 2 != full.Width % 2 && ms < 200) Eq(true, false, "the content would jump by half a pixel at " + ms);
                                Eq(true, b.GetPixel(0, 0).A == 0 && b.GetPixel(b.Width / 2, b.Height / 2).A > 200, "a frame has round corners and is solid, " + open + " " + ms);
                            }
                    f.PreviewMoving(true, 5000).Dispose();
                    for (int ms = 0; ms <= 200; ms += 20) using (var b = f.PreviewTurning("media", ms)) Eq(full.Width, b.Width, "turning a page changes only the height, " + ms);
                    using (var b = f.PreviewTurning("media", 5000)) Eq(f.CurrentLayout.Size, b.Size, "and ends at the size of the new page");

                    // The clock at rest
                    using (var b = f.Preview(false, "media", "", IslandMenu.None, ready, null, null, 1f, 0, 0, false)) Eq(true, b.Height == 28 && b.Width > 46, "nothing plays: the time");
                }
                using (var f = new IslandForm(new Settings { Island = IslandMode.Compact, IslandClock = IslandClock.Off }, HereOnly(), Path.Combine(dir, "i.ini"), Path.Combine(dir, "d.dat")))
                    using (var b = f.Preview(false, "media", "", IslandMenu.None, ready, null, null, 1f, 0, 0, false)) Eq(new Size(46, 13), b.Size, "clock off: the notch");
                using (var f = new IslandForm(new Settings { Island = IslandMode.Compact, IslandDiscord = false, IslandHub = false }, HereOnly(), Path.Combine(dir, "i.ini"), Path.Combine(dir, "d.dat")))
                {
                    f.Registry = IslandPanels.All.Where(p => p.Make == null).ToArray();
                    using (var b = f.Preview(true, "media", "", IslandMenu.None, ready, null, null, 1f, 0, 0, false)) Eq(null, f.CurrentLayout.Picker, "one page: no picker");
                }

                // Switched off, a page is thrown away
                DemoPanel gone = null;
                using (var f = new IslandForm(new Settings { Island = IslandMode.Compact }, HereOnly(), Path.Combine(dir, "i.ini"), Path.Combine(dir, "d.dat")))
                {
                    f.Registry = new[] { new PanelInfo("outputs", true, () => gone = new DemoPanel(Glyph.Star)) };
                    f.Preview(true, "outputs", "", IslandMenu.None, ready, null, null, 1f, 0, 0, false).Dispose();
                    Eq(false, gone.Log.Contains("dispose"), "kept while it is on");
                }
                Eq("dispose", gone.Log.Last(), "and let go with the island");
            }
            finally { Lang.Use(lang); try { Directory.Delete(dir, true); } catch (Exception) { } }
        }
    }
}
