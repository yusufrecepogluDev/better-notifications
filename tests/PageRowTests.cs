using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;

namespace BetterNotifications
{
    /// <summary>Tests of the row of pages: its places for any number of pages, the name under a resting mouse, clicks while it moves.</summary>
    static partial class Tests
    {
        static void PageRow()
        {
            string lang = Lang.Code;
            var scales = new[] { 1f, 1.25f, 1.5f, 2f };
            // Every page name of every language, as wide as it is drawn
            var names = new Dictionary<float, List<float>>();
            foreach (float k in scales) names[k] = new List<float>();
            foreach (var code in Lang.Available.Select(l => l.Key))
            {
                Lang.Use(code);
                foreach (var info in IslandPanels.All)
                    foreach (float k in scales) names[k].Add(IslandCanvas.TextWidth(Lang.T(info.NameKey), 12, true, k));
            }
            Lang.Use(lang);
            Eq(15 * IslandPanels.All.Length, names[1f].Count, "all names in all languages");
            var bad = new List<string>();
            foreach (float k in scales)
                foreach (float name in names[k].Distinct().Concat(new[] { 0f, 400 * k }))
                    foreach (bool rtl in new[] { false, true })
                        for (int n = 1; n <= 16; n++)
                            for (int cur = 0; cur < n; cur++)
                            {
                                bool more;
                                var p = IslandPicker.Place(n, cur, name, 100, k, rtl, out more);
                                var w = IslandPicker.Window(n, 100, k);
                                Action<bool, string> need = (ok, what) => { if (!ok) bad.Add(what + ": " + n + " pages, at " + cur + ", name " + name + ", k=" + k + ", rtl=" + rtl); };
                                need(more == n > 14, "scrolls only past 14");
                                need(w.Left >= (int)(12 * k) && w.Right <= Math.Ceiling(348 * k), "the row keeps off the edges");
                                var seen = Enumerable.Range(0, n).Where(i => IslandPicker.Whole(p[i], w)).ToList();
                                need(seen.Contains(cur), "the open page is whole");
                                need(more ? seen.Count == 13 : seen.Count == n, "as many as fit");
                                need(seen.All(i => p[i].Width >= (int)(24 * k) && p[i].Height == w.Height), "least size");
                                for (int i = 1; i < n; i++) need((rtl ? p[i - 1].Left - p[i].Right : p[i].Left - p[i - 1].Right) == 0, "in order, no gap, no overlap");
                                // every point across the buttons belongs to exactly one, also between them
                                if (!more && !rtl) for (int x = p[0].Left; x < p[n - 1].Right; x++) need(p.Count(r => r.Contains(x, 110)) == 1, "no dead point");
                                // with few pages it is as it always was
                                float pill = Math.Min(name, 130 * k) + 48 * k, all = (n - 1) * 34 * k + pill;
                                if (all <= IslandPicker.Row(100, k).Width)
                                    need(Math.Abs(p[cur].Width - pill) <= 1 && p.Where((r, i) => i != cur).All(r => Math.Abs(r.Width - 34 * k) <= 1) && Math.Abs(p[rtl ? n - 1 : 0].Left - (180 * k - all / 2)) <= 1, "unchanged while there is room");
                                // closer first, the name only after
                                else if (!more)
                                {
                                    bool full = p[cur].Width >= pill - 1.5f;
                                    float cell = n < 2 ? 0 : p[cur == 0 ? 1 : 0].Width;
                                    need(n < 2 || full || cell <= 28 * k + 1 || p[cur].Width <= cell + 1, "the name gives way only once the icons are close");
                                    need(n > 11 || cell >= (int)(28 * k) || p[cur].Width > cell + 1, "narrower than 28 only to keep the name or to show all");
                                    need(p[cur].Width <= cell + 1 || p[cur].Width >= Math.Min(pill, 80 * k) - 1.5f, "a name is left out rather than cut to nothing");
                                }
                            }
            Eq("", string.Join(" | ", bad.Take(5)), "the row, " + bad.Count + " failures");

            // The same through the layout: one button for each page in sight, where it is drawn
            foreach (float k in scales)
                foreach (int n in new[] { 2, 8, 14, 15, 30 })
                {
                    var l = IslandLayout.Expanded(new IslandView { Page = IslandPage.Media, Pages = n, Current = n / 2, NameWidth = 60 * k }, k);
                    var items = l.Items.Where(i => i.Kind == Kind.Page).ToList();
                    Eq(Math.Min(n, n > 14 ? 13 : 14), items.Count, "buttons, " + n + " pages, k=" + k);
                    Eq(true, items.All(i => i.Rect == l.Picker[i.Index] && new Rectangle(Point.Empty, l.Size).Contains(i.Rect) && l.At(new Point(i.Rect.X, i.Rect.Y)) == i), "a button is hit where it is drawn");
                }
        }

        static void PageNames()
        {
            var t = new PickerTip();
            Eq("-1 -1", t.Shown + " " + t.Wait(0), "no mouse, no timer");
            t.Over(3, 1000);
            Eq(PickerTip.Ms, t.Wait(1000), "waits");
            Eq(false, t.Due(1000 + PickerTip.Ms - 1), "not yet");
            t.Over(3, 1200);      // moving within the button does not begin again
            Eq(true, t.Due(1000 + PickerTip.Ms), "comes after a short moment");
            Eq("3 -1", t.Shown + " " + t.Wait(2000), "and then needs no timer");
            Eq(true, t.Over(4, 2000), "another button: gone");
            Eq("-1 " + PickerTip.Ms, t.Shown + " " + t.Wait(2000), "and waits again");
            Eq(false, t.Over(-1, 2100), "left before it came");
            Eq(-1.0, t.Wait(2100), "no timer once the mouse left");
            t.Over(1, 3000); t.Due(3000 + PickerTip.Ms);
            Eq(true, t.Dismiss(), "a click puts it away");
            t.Over(1, 4000);
            Eq("-1 -1", t.Shown + " " + t.Wait(4000), "and it stays away on that button");
            t.Over(2, 4000);
            Eq(true, t.Due(4000 + PickerTip.Ms), "until another one");

            foreach (float k in new[] { 1f, 2f })
                foreach (float x in new[] { 12f, 166f, 320f })
                {
                    var place = new RectangleF(x * k, 100 * k, 28 * k, 28 * k);
                    var r = IslandPicker.Label(place, 150 * k, (int)(360 * k), k);
                    Eq(true, r.Left >= 0 && r.Right <= 360 * k && r.Bottom <= place.Top && r.Top >= 0, "the label is inside the island and above the row, " + x);
                }
        }

        static void PageRowClicks()
        {
            string lang = Lang.Code, dir = Path.Combine(Path.GetTempPath(), "bn-row-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                foreach (var code in new[] { "de", "ar" })
                    using (var f = new IslandForm(new Settings { Island = IslandMode.Compact }, a => a(), Path.Combine(dir, "i.ini"), Path.Combine(dir, "d.dat")))
                    {
                        Lang.Use(code);
                        f.Registry = DemoPanel.Pages(10);
                        f.RunHeadless(true);
                        f.Open_();
                        f.SetMoving(true, 5000); f.Snapshot().Dispose();       // fully open, its page drawn: a turn then moves
                        Func<Rectangle, Point> mid = r => new Point(r.X + r.Width / 2, r.Y + r.Height / 2);
                        var l = f.CurrentLayout;
                        f.MoveAt_(mid(l.Picker[5]));
                        Eq("-1 True", f.TipShown + " " + f.TipWaiting, "resting starts the wait, " + code);
                        f.TipLater_(PickerTip.Ms);
                        Eq("5 False", f.TipShown + " " + f.TipWaiting, "the name is there and no timer runs");
                        f.Snapshot().Dispose();
                        f.Leave_();
                        Eq("-1 False", f.TipShown + " " + f.TipWaiting, "gone with the mouse");
                        f.MoveAt_(mid(l.Picker[5])); f.TipLater_(PickerTip.Ms);
                        f.Turn_(f.Registry[1].Key);
                        Eq("-1 False", f.TipShown + " " + f.TipWaiting, "gone when the page changes");

                        // While the row moves: what is seen is what is hit
                        var from = l.Picker;
                        var to = f.CurrentLayout.Picker;
                        f.SetTurn(60);
                        Eq(true, from[3] != to[3], "the icons do move");
                        int moved = 0;
                        for (int i = 0; i < to.Length; i++)
                        {
                            var seen = IslandPicker.Between(from[i], to[i], IslandMotion.Ease(60 / 200f));
                            var hit = f.At_(mid(Rectangle.Round(seen)));
                            if (hit != null && hit.Kind == Kind.Page && hit.Index == i && Math.Abs(hit.Rect.X - seen.X) <= seen.Width / 2) moved++;
                        }
                        Eq(to.Length, moved, "each icon is hit where it is drawn while the row moves, " + code);
                        // A press while it moves, a release after: still the page that was pressed
                        f.SetTurn(0);
                        var press = f.At_(mid(from[3]));
                        Eq(3, press == null ? -1 : press.Index, "at the start the icons are where they were");
                        f.Press_(press); f.SetTurn(5000); f.Release_(press);
                        Eq(f.Registry[3].Key, f.PageNow, "it opens what was seen");

                        // Press on one, release on another: nothing
                        l = f.CurrentLayout;
                        f.SetTurn(5000);
                        var a = l.Items.First(i => i.Kind == Kind.Page && i.Index == 6);
                        var b = l.Items.First(i => i.Kind == Kind.Page && i.Index == 7);
                        f.Press_(a); f.Release_(b);
                        Eq(f.Registry[3].Key, f.PageNow, "a press and a release must be on the same button");
                        f.MoveAt_(mid(l.Picker[6])); f.TipLater_(PickerTip.Ms);
                        f.Press_(a);
                        Eq("-1 False", f.TipShown + " " + f.TipWaiting, "a click puts the name away");
                        f.Release_(a);
                        f.SetTurn(5000);
                        f.MoveAt_(mid(f.CurrentLayout.Picker[2])); f.Collapse();
                        Eq("-1 False", f.TipShown + " " + f.TipWaiting, "closing ends the wait");
                    }
            }
            finally { Lang.Use(lang); try { Directory.Delete(dir, true); } catch (Exception) { } }
        }
    }
}
