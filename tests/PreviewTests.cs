using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;

namespace BetterNotifications
{
    /// <summary>Looking into a file of the shelf. Files are made up, and nothing is opened.</summary>
    static partial class Tests
    {
        static void PreviewTests()
        {
            Step("preview pictures", PreviewPictures); Step("preview text", PreviewText); Step("preview others", PreviewOthers);
            Step("preview page", PreviewPage); Step("preview slow", PreviewSlow); Step("preview fits", () => PageFits("shelf", () => new ShelfPanel()));
        }

        /// <summary>Left half red, right half blue.</summary>
        static void TwoHalves(string path, int w, int h, ImageFormat format)
        {
            using (var b = new Bitmap(w, h))
            {
                using (var g = Graphics.FromImage(b)) { g.Clear(Color.Red); g.FillRectangle(Brushes.Blue, w / 2, 0, w, h); }
                b.Save(path, format);
            }
        }

        static string Near(Color c) { return c.R > 180 && c.B < 90 ? "red" : c.B > 180 && c.R < 90 ? "blue" : c.ToString(); }

        /// <summary>The same JPEG with the EXIF mark that says how it was held.</summary>
        static void Held(string path, byte orientation)
        {
            var b = File.ReadAllBytes(path);
            var exif = new byte[] { 0xFF, 0xE1, 0, 34, 0x45, 0x78, 0x69, 0x66, 0, 0, 0x49, 0x49, 42, 0, 8, 0, 0, 0, 1, 0, 0x12, 1, 3, 0, 1, 0, 0, 0, orientation, 0, 0, 0, 0, 0, 0, 0 };
            File.WriteAllBytes(path, b.Take(2).Concat(exif).Concat(b.Skip(2)).ToArray());
        }

        /// <summary>A virus scanner may look at a file that was just written; what this program itself held would never be let go.</summary>
        static void Rewrite(string path, byte[] bytes)
        {
            for (int i = 0; ; i++)
                try { File.WriteAllBytes(path, bytes); return; }
                catch (IOException) { if (i == 50) throw; System.Threading.Thread.Sleep(100); }
        }

        static void PreviewPictures()
        {
            WithFolder(dir =>
            {
                string jpg = Path.Combine(dir, "a.jpg"), png = Path.Combine(dir, "a.png");
                TwoHalves(jpg, 800, 400, ImageFormat.Jpeg);
                Size full;
                using (var b = PictureReader.Load(jpg, 200, 200, false, out full))
                    Eq("200x100 800x400 red blue", b.Width + "x" + b.Height + " " + full.Width + "x" + full.Height + " " + Near(b.GetPixel(20, 50)) + " " + Near(b.GetPixel(180, 50)), "scaled to fit");
                using (var b = PictureReader.Load(jpg, 100, 100, true, out full))
                    Eq("100x100 red blue", b.Width + "x" + b.Height + " " + Near(b.GetPixel(10, 50)) + " " + Near(b.GetPixel(90, 50)), "covering: the middle, cut to size");
                Held(jpg, 6);
                using (var b = PictureReader.Load(jpg, 200, 200, false, out full))
                    Eq("100x200 400x800 red blue", b.Width + "x" + b.Height + " " + full.Width + "x" + full.Height + " " + Near(b.GetPixel(50, 20)) + " " + Near(b.GetPixel(50, 180)), "turned by its EXIF mark");
                TwoHalves(png, 40, 20, ImageFormat.Png);
                using (var b = PictureReader.Load(png, 200, 200, false, out full)) Eq("40x20", b.Width + "x" + b.Height, "a small one is not blown up");
                File.Delete(png); File.Delete(jpg);       // nothing holds them any more

                string huge = Path.Combine(dir, "huge.bmp");
                TwoHalves(huge, 8, 8, ImageFormat.Bmp);
                var raw = File.ReadAllBytes(huge);
                BitConverter.GetBytes(50000).CopyTo(raw, 18); BitConverter.GetBytes(40000).CopyTo(raw, 22);
                Rewrite(huge, raw);
                Eq(true, PictureReader.Load(huge, 100, 100, false, out full) == null, "a huge one is not decoded");
                Eq(true, !PictureReader.SizeAllowed(50000, 40000) && !PictureReader.SizeAllowed(100000, 10) && !PictureReader.SizeAllowed(0, 5) && PictureReader.SizeAllowed(12000, 9000), "by its size");
                string bad = Path.Combine(dir, "bad.png");
                foreach (var bytes in new[] { new byte[0], new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3 }, Encoding.ASCII.GetBytes("no picture") })
                {
                    Rewrite(bad, bytes);
                    Eq(true, PictureReader.Load(bad, 100, 100, true, out full) == null, "broken: no picture, no error");
                    Eq(PreviewKind.Nothing, PreviewReader.Read(bad, 100, 100, 50).Kind, "and said so");
                }
                string thin = Path.Combine(dir, "thin.png");
                TwoHalves(thin, 3000, 1, ImageFormat.Png);
                using (var b = PictureReader.Load(thin, 100, 60, true, out full)) Eq("100x60", b.Width + "x" + b.Height, "a mere line");
            });
        }

        static void PreviewText()
        {
            Func<byte[], bool, string> read = (b, byName) => PreviewReader.Decode(b, false, byName);
            string s = "Günaydın, çay?";
            Eq(s, read(new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes(s)).ToArray(), false), "UTF-8 with its mark");
            Eq(s, read(Encoding.UTF8.GetBytes(s), false), "and without");
            Eq(s, read(Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(s)).ToArray(), false), "UTF-16");
            Eq(s, read(Encoding.BigEndianUnicode.GetPreamble().Concat(Encoding.BigEndianUnicode.GetBytes(s)).ToArray(), false), "UTF-16 the other way");
            Eq("plain words", read(Encoding.Unicode.GetBytes("plain words"), false), "UTF-16 without a mark");
            Eq("plain words", read(Encoding.BigEndianUnicode.GetBytes("plain words"), false), "the other way too");
            var old = Encoding.Default.GetBytes("caf\u00E9");
            Eq(true, read(old, true) != null, "an old code page, for a text file");
            Eq(null, read(new byte[] { 0x63, 0xE9, 0x20, 0x63 }, false), "not for a file of unknown kind");
            Eq(null, read(new byte[] { 0x4D, 0x5A, 0, 0, 1, 0, 3, 0, 0, 0 }, true), "a program is no text");
            var cut = Encoding.UTF8.GetBytes("abç");
            Eq("ab", PreviewReader.Decode(cut.Take(cut.Length - 1).ToArray(), true, false), "a letter cut in two at the end");

            bool more = false;
            Eq("a|  b|| c d", string.Join("|", PreviewReader.Lines("a\r\n  b\n\n c\u202E d\u0007", 50, ref more)) + (more ? "!" : ""), "lines, with the spaces before them and nothing that turns the writing around");
            Eq("one two|three|fourfivesi|x", string.Join("|", PreviewReader.Lines("one two three fourfivesix", 10, ref more)), "wrapped at spaces, else anywhere");
            Eq("\u4F60\u597D|\u4F60", string.Join("|", PreviewReader.Lines("\u4F60\u597D\u4F60", 5, ref more)), "wide letters take two places");
            Eq(false, more, "all of it");
            Eq(200, PreviewReader.Lines(string.Concat(Enumerable.Repeat("x\n", 500)), 50, ref more).Length, "the first 200 lines");
            Eq(true, more, "and it says that there is more");
            WithFolder(dir =>
            {
                string big = Path.Combine(dir, "big.log");
                File.WriteAllText(big, string.Concat(Enumerable.Repeat(new string('x', 1000) + "\n", 200)));
                using (new FileStream(big, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
                {
                    var r = PreviewReader.Read(big, 100, 100, 50);
                    Eq(true, r.Kind == PreviewKind.Text && r.More && r.Lines.Sum(l => l.Length) <= PreviewReader.MostText, "not more than 64 KB, also while a program writes it");
                }
            });
        }

        static void PreviewOthers()
        {
            WithFolder(dir =>
            {
                Func<string, string, PreviewResult> look = (name, text) => { string p = Path.Combine(dir, name); File.WriteAllText(p, text); return PreviewReader.Read(p, 100, 100, 50); };
                Eq(PreviewKind.Nothing, look("a.pdf", "%PDF-1.4 broken").Kind, "nothing to show: said so, not shown as text");
                Eq(PreviewKind.Text, look("Makefile", "all:\n\techo").Kind, "text without an ending");
                var empty = look("e.txt", "");
                Eq(true, empty.Kind == PreviewKind.Text && empty.Lines.Length == 0 && empty.Known, "empty");
                Eq(PreviewKind.Missing, PreviewReader.Read(Path.Combine(dir, "none.txt"), 100, 100, 50).Kind, "not there");
                Eq(PreviewKind.Missing, PreviewReader.Read(dir, 100, 100, 50).Kind, "a folder has none");
                string cloud = Path.Combine(dir, "cloud.txt");
                File.WriteAllText(cloud, "far away"); File.SetAttributes(cloud, FileAttributes.Offline);
                var r = PreviewReader.Read(cloud, 100, 100, 50);
                Eq(true, r.Kind == PreviewKind.Cloud && r.Lines == null && r.Bytes == 8, "only in the cloud: size and date, not opened");
                Size full;
                Eq(true, PictureReader.InCloud((FileAttributes)0x400000) && PictureReader.InCloud((FileAttributes)0x40000) && PictureReader.Load(cloud, 9, 9, true, out full) == null, "by each of its marks");
            });
            var tr = System.Globalization.CultureInfo.GetCultureInfo("tr");
            Eq("512 B|1 KB|2,3 MB|350 MB", string.Join("|", new long[] { 512, 1000, 2411724, 367001600 }.Select(n => ShelfPanel.SizeText(n, tr)).ToArray()), "sizes");
        }

        static void PreviewPage()
        {
            string lang = Lang.Code;
            Lang.Use("en");
            try
            {
                WithFolder(dir =>
                {
                    string a = Path.Combine(dir, "a.txt"), sub = Path.Combine(dir, "sub"), pic = Path.Combine(dir, "p.png");
                    File.WriteAllText(a, string.Join("\n", Enumerable.Range(1, 40).Select(i => "line " + i).ToArray())); Directory.CreateDirectory(sub);
                    TwoHalves(pic, 80, 40, ImageFormat.Png);
                    int opened = 0;
                    var service = new ShelfService(new FileShelf(), x => x(), x => x(), (p, show) => opened++);
                    var host = new Island1 { Settings = new Settings(), CaptureProtected = true };
                    var page = new ShelfPanel(service) { Host = host };
                    var waiting = new List<Action>();
                    page.Use(new FilePreview(x => x(), new Lane(waiting.Add)));
                    page.Start(); page.IsOpen = true; page.Opened();
                    page.DropFiles(new[] { a, sub, pic });
                    Func<PanelLayout> build = () => { var l = new PanelLayout(1f, false); page.Build(l); return l; };
                    Func<string, Item> eye = name => build().Items.FirstOrDefault(i => i.Id == ShelfPanel.EyeId && ((ShelfItem)i.Tag).Name == name);
                    Eq(true, eye("sub") == null && eye("a.txt") != null, "files have an eye, folders none");
                    var clicked = eye("a.txt");
                    page.Click(clicked);
                    Eq(true, page.Preview.Loading && page.TickMs > 0 && build().Find(ShelfPanel.RowId) == null, "in place of the list, read elsewhere");
                    Eq(true, build().Items.All(i => i.Quiet || !i.Rect.IntersectsWith(clicked.Rect)), "the second of a double click meets nothing");
                    Draws(page, build());
                    waiting[0](); waiting.Clear();
                    Eq("Text 0", page.Preview.Result.Kind + " " + page.TickMs, "there; nothing runs any more");
                    Draws(page, build());
                    Eq(true, page.Wheel(null, 1) && page.Preview.First == 3, "scrolls");
                    for (int i = 0; i < 30; i++) page.Wheel(null, 1);
                    Eq(true, page.Preview.First < 40 && page.Preview.First > 20 && !page.Wheel(null, 1), "to its end");
                    var back = build().Find(ShelfPanel.BackId);
                    page.Click(back);
                    Eq(true, page.Preview.Result == null && build().Find(ShelfPanel.RowId) != null, "back to the list");
                    Eq(true, build().Items.All(i => i.Quiet || !i.Rect.IntersectsWith(back.Rect)), "where that button was, nothing is clicked by a double click");

                    page.Click(eye("p.png")); waiting[0](); waiting.Clear();
                    var held = page.Preview.Result;
                    Eq(true, held.Picture != null, "a picture");
                    Draws(page, build());
                    page.Closed();
                    Eq(true, held.Picture == null && page.Preview.Result == null, "closed: let go of");
                    page.Opened();
                    page.Click(eye("p.png")); page.Closed(); waiting[0](); waiting.Clear();
                    Eq(null, page.Preview.Result, "an answer after closing is thrown away");
                    page.Opened();
                    page.Click(eye("p.png"));
                    page.DropFiles(new[] { Path.Combine(dir, "new.txt") });
                    Eq(true, page.Preview.Result == null, "files dropped meanwhile: the list shows them");
                    foreach (var w in waiting) w();
                    Eq(0, opened, "nothing was opened");
                    page.Dispose();
                });
            }
            finally { Lang.Use(lang); }
        }

        static void PreviewSlow()
        {
            long ms = 0;
            var waiting = new List<Action>();
            var read = new List<string>();
            var p = new FilePreview(a => a(), new Lane(waiting.Add), (path, w, h, c) => { read.Add(path); return new PreviewResult { Kind = PreviewKind.Nothing }; }) { Uptime = () => ms };
            p.Open("far", 1, 1, 1);
            ms = 7000; p.Watch();
            Eq(true, p.Loading, "patient");
            ms = 9000; p.Watch();
            Eq(PreviewKind.Slow, p.Result.Kind, "not for ever");
            foreach (var w in waiting.ToArray()) w();
            waiting.Clear();
            Eq(PreviewKind.Slow, p.Result.Kind, "a late answer changes nothing");
            p.Open("one", 1, 1, 1); p.Open("two", 1, 1, 1);
            foreach (var w in waiting.ToArray().Reverse()) w();
            Eq("Nothing two", p.Result.Kind + " " + read.Last(), "the last one asked for counts, and does not wait for the one before");
        }
    }
}
