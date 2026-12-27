using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace BetterNotifications
{
    /// <summary>Clipboard history and file shelf. The clipboard here is a fake: the real one is never read or changed.</summary>
    static partial class Tests
    {
        sealed class FakeClipboard : IClipboard
        {
            public ClipData Content, Written;
            public readonly Dictionary<string, int?> Marks = new Dictionary<string, int?>();
            public int Busy, Reads, Opens, Closes, Listeners;
            public IntPtr Owner { get; set; }
            public bool Listen(IntPtr window) { Listeners++; return true; }
            public void Unlisten(IntPtr window) { Listeners--; }
            public bool TryOpen(IntPtr window) { if (Busy > 0) { Busy--; return false; } Opens++; return true; }
            public void Close() { Closes++; }
            public bool Has(string format) { return Marks.ContainsKey(format); }
            public int? Number(string format) { return Marks[format]; }
            public ClipData Read(long max, long maxBitmap) { Reads++; return Content; }
            public bool Write(ClipData data) { Written = data; return true; }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessageW")]
        static extern IntPtr SendMessage(IntPtr window, int msg, IntPtr w, IntPtr l);

        static void Clips()
        {
            ClipList(); ClipLimits(); ClipWatching(); ClipPictures(); ClipFiles(); Shelf();
        }

        static string Texts(IEnumerable<ClipItem> items) { return string.Join("|", items.Select(i => i.Preview).ToArray()); }

        static byte[] TestPng(int w, int h, Color colour)
        {
            using (var b = new Bitmap(w, h))
            using (var m = new MemoryStream())
            {
                using (var g = Graphics.FromImage(b)) g.Clear(colour);
                b.Save(m, ImageFormat.Png);
                return m.ToArray();
            }
        }

        static void ClipList()
        {
            var h = new ClipHistory();
            int changes = 0, removals = 0;
            h.Changed += removed => { changes++; if (removed) removals++; };
            h.Add(ClipData.OfText("one")); h.Add(ClipData.OfText("two"));
            h.Add(ClipData.OfFiles(@"C:\made-up\report.txt", @"D:\"));
            Eq("report.txt, D:|two|one", Texts(h.Items), "newest first, files by name");
            var one = h.Items[2];
            h.Pin(one, true);
            Eq(true, h.Add(ClipData.OfText("one")), "copied again");
            Eq("one|report.txt, D:|two", Texts(h.Items), "moves to the top");
            Eq(true, h.Items[0] == one && one.Pinned, "and is the same entry, still pinned");
            h.Add(ClipData.OfFiles(@"c:\MADE-UP\report.txt", @"d:\"));
            Eq(3, h.Items.Count, "the same files in other case are the same");
            h.Add(ClipData.OfText("Two"));
            Eq(4, h.Items.Count, "text in other case is another text");
            Eq(false, h.Add(ClipData.OfText(" \r\n ")) || h.Add(ClipData.OfText("")) || h.Add(ClipData.OfFiles()) || h.Add(ClipData.OfPicture(new byte[0])) || h.Add(null), "nothing is not kept");

            h.Add(ClipData.OfPicture(TestPng(7, 5, Color.Red)));
            Eq("Picture 7x5 ''", h.Items[0].Kind + " " + h.Items[0].Width + "x" + h.Items[0].Height + " '" + h.Items[0].Preview + "'", "a picture knows its size");
            h.Add(ClipData.OfPicture(TestPng(7, 5, Color.Red)));
            Eq(5, h.Items.Count, "the same picture twice is one entry");

            h.Add(ClipData.OfText("  İrem \r\n\t Işık\u00a0 caf\u00e9  "));
            Eq("İrem Işık caf\u00e9", h.Items[0].Preview, "one line in the preview");
            Eq(1, h.Find("irem isik").Count, "Turkish letters and case do not matter");
            Eq(1, h.Find("CAFE").Count, "nor accents");
            Eq(1, h.Find("report").Count, "files are found by path");
            Eq(2, h.Find("TWO").Count, "both spellings");
            Eq(h.Items.Count, h.Find("").Count, "an empty search gives everything");
            Eq(0, h.Find("nowhere").Count, "no match");

            string longPreview = ClipItem.OneLine(new string('a', 300), 80);
            Eq("80 True", longPreview.Length + " " + longPreview.EndsWith("\u2026"), "a long text is cut");
            Eq(new string('a', 78) + "\u2026", ClipItem.OneLine(new string('a', 78) + "\U0001F338bb", 80), "without halving an emoji");
            Eq("abc", ClipItem.OneLine("abc", 3), "a text that fits is whole");

            h.Delete(one);
            Eq(false, h.Items.Contains(one), "deleted");
            Eq(false, h.Pin(one, true), "a deleted entry cannot be pinned");
            h.Pin(h.Items[0], true);
            h.Clear();
            Eq("İrem Işık caf\u00e9", Texts(h.Items), "clear keeps the pinned ones");
            Eq(2, removals, "delete and clear say that something was removed");
            Eq(true, changes > removals, "other changes are told too");
        }

        static void ClipLimits()
        {
            var d = new ClipHistory();
            Eq("50 8388608 25165824", d.MaxCount + " " + d.MaxItemBytes + " " + d.MaxBytes, "the limits");
            for (int i = 0; i < 60; i++) d.Add(ClipData.OfText("n" + i));
            Eq("50 n59 n10", d.Items.Count + " " + d.Items[0].Preview + " " + d.Items[49].Preview, "the oldest fall off");

            var h = new ClipHistory(3, 1000, 400);
            Eq(false, h.Add(ClipData.OfText(new string('x', 201))), "an item over the size limit is skipped");
            Eq(true, h.Add(ClipData.OfText(new string('x', 200))), "one at the limit is not");
            h.Add(ClipData.OfText(new string('y', 200))); h.Add(ClipData.OfText(new string('z', 200)));
            Eq("2 800", h.Items.Count + " " + h.Bytes, "total size pushes the oldest out");

            h = new ClipHistory(3, 1000000, 1000);
            h.Add(ClipData.OfText("a")); h.Pin(h.Items[0], true);
            h.Add(ClipData.OfText("b")); h.Add(ClipData.OfText("c")); h.Add(ClipData.OfText("d"));
            Eq("d|c|a", Texts(h.Items), "a pinned entry outlives newer ones");
            Eq(true, h.Pin(h.Items[1], true), "a second pin");
            Eq(false, h.Pin(h.Items[0], true), "no more: one place stays free for the next copy");
            h.Add(ClipData.OfText("e"));
            Eq("e|c|a", Texts(h.Items), "the newest is always there");

            h = new ClipHistory(50, 1000, 400);
            h.Add(ClipData.OfText(new string('p', 200))); h.Add(ClipData.OfText(new string('q', 200)));
            Eq(true, h.Pin(h.Items[0], true), "pinned bytes within the room");
            Eq(false, h.Pin(h.Items[1], true), "pinning leaves room for one item of full size");
        }

        static void ClipWatching()
        {
            var h = new ClipHistory();
            var fake = new FakeClipboard { Content = ClipData.OfText("copied") };
            var waits = new List<KeyValuePair<int, Action>>();
            Action runWaits = () => { while (waits.Count > 0) { var a = waits[0].Value; waits.RemoveAt(0); a(); } };
            var jobs = new List<Action>();
            using (var w = new ClipWatcher(h, fake, (ms, a) => waits.Add(new KeyValuePair<int, Action>(ms, a)), (work, then) => jobs.Add(() => { work(); then(); })))
            {
                Action copy = () => SendMessage(w.Handle, ClipWatcher.WM_CLIPBOARDUPDATE, IntPtr.Zero, IntPtr.Zero);
                Eq("False 0 True", w.On + " " + fake.Listeners + " " + (w.Handle == IntPtr.Zero), "off at first, with no window and no listener");
                w.On = true; w.On = true;
                Eq("True 1 True", w.On + " " + fake.Listeners + " " + (w.Handle != IntPtr.Zero), "on");
                Eq(0, fake.Reads, "what was there before is not taken");
                copy();
                Eq("copied", Texts(h.Items), "a copy is kept");

                foreach (var mark in new[] { ClipWatcher.Excluded, ClipWatcher.ViewerIgnore, ClipWatcher.History })
                {
                    fake.Marks.Clear(); fake.Marks[mark] = 0; fake.Reads = 0; fake.Content = ClipData.OfText("secret");
                    copy();
                    Eq("0 copied", fake.Reads + " " + Texts(h.Items), "never read: " + mark);
                }
                fake.Marks.Clear(); fake.Marks[ClipWatcher.History] = null;
                copy();
                Eq(0, fake.Reads, "a mark that cannot be read counts as secret");
                fake.Marks[ClipWatcher.History] = 1; fake.Content = ClipData.OfText("allowed");
                copy();
                Eq("allowed|copied", Texts(h.Items), "a one asks to be included");
                fake.Marks.Clear();
                Eq(fake.Opens, fake.Closes, "the clipboard is always closed again");

                fake.Busy = 2; fake.Content = ClipData.OfText("late");
                copy();
                Eq("1 20 allowed|copied", waits.Count + " " + waits[0].Key + " " + Texts(h.Items), "held by another program: try again later");
                runWaits();
                Eq("late|allowed|copied", Texts(h.Items), "and then it is read");
                fake.Busy = 100; fake.Reads = 0;
                copy();
                int tries = 0;
                while (waits.Count > 0 && tries < 20) { var a = waits[0].Value; waits.RemoveAt(0); a(); tries++; }
                Eq("5 0", tries + " " + fake.Reads, "gives up after a few tries");
                fake.Busy = 1; fake.Content = ClipData.OfText("stale");
                copy(); fake.Content = ClipData.OfText("newer"); copy();
                runWaits();
                Eq("newer|late|allowed|copied", Texts(h.Items), "a newer copy replaces a waiting read");

                bool? put = null;
                var item = h.Items[3];
                fake.Busy = 1;
                w.Put(item, ok => put = ok);
                Eq(null, put, "waits for the clipboard");
                runWaits();
                Eq("True copied", put + " " + fake.Written.Text, "put back");
                fake.Owner = w.Handle; fake.Content = fake.Written; fake.Reads = 0;
                copy();
                Eq("0 newer|late|allowed|copied", fake.Reads + " " + Texts(h.Items), "our own change is ignored");
                fake.Owner = IntPtr.Zero; fake.Busy = 100; put = null;
                w.Put(item, ok => put = ok);
                runWaits();
                Eq(false, put, "a put that never gets the clipboard says so");
                fake.Busy = 0;

                // A picture that is still being converted keeps its place before a later text
                fake.Content = new ClipData { Kind = ClipKind.Picture, Dib = DibImage.FromPng(TestPng(4, 3, Color.Blue)) };
                copy();
                fake.Content = ClipData.OfText("after the picture");
                copy();
                Eq("newer", h.Items[0].Preview, "both wait for the conversion");
                jobs[0](); jobs.Clear();
                Eq("after the picture Picture 4x3", h.Items[0].Preview + " " + h.Items[1].Kind + " " + h.Items[1].Width + "x" + h.Items[1].Height, "in the order they were copied");

                fake.Content = new ClipData { Kind = ClipKind.Picture, Dib = DibImage.FromPng(TestPng(2, 2, Color.Green)) };
                copy();
                int count = h.Items.Count;
                fake.Busy = 1; fake.Content = ClipData.OfText("too late");
                copy();
                w.On = false;
                jobs[0](); runWaits();
                Eq("False 0 " + count, w.On + " " + fake.Listeners + " " + h.Items.Count, "switched off: no window, no listener, nothing more comes in");
                w.Put(item, ok => put = ok);
                Eq(false, put, "and nothing is put back");
            }

            // The real way back from the worker thread
            var mh = new ClipHistory();
            var mf = new FakeClipboard { Content = new ClipData { Kind = ClipKind.Picture, Dib = DibImage.FromPng(TestPng(3, 2, Color.Red)) } };
            using (var w = new ClipWatcher(mh, mf))
            {
                w.On = true;
                SendMessage(w.Handle, ClipWatcher.WM_CLIPBOARDUPDATE, IntPtr.Zero, IntPtr.Zero);
                for (int i = 0; i < 500 && mh.Items.Count == 0; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(10); }
                Eq(1, mh.Items.Count, "converted off the thread and handed back");
            }
            Eq(0, mf.Listeners, "disposing stops listening");
        }

        static void ClipPictures()
        {
            var png = TestPng(5, 4, Color.FromArgb(255, 10, 200, 30));
            var dib = DibImage.FromPng(png);
            Eq(40 + 5 * 4 * 4, dib.Length, "a 32 bit bitmap");
            using (var m = new MemoryStream(DibImage.ToPng(dib)))
            using (var b = new Bitmap(m))
                Eq("5x4 10,200,30", b.Width + "x" + b.Height + " " + b.GetPixel(4, 3).R + "," + b.GetPixel(4, 3).G + "," + b.GetPixel(4, 3).B, "to a bitmap and back");

            // What Windows hands out for a screen picture: BI_BITFIELDS, the masks between header and pixels
            var fields = new byte[52 + 8];
            BitConverter.GetBytes(40).CopyTo(fields, 0); fields[4] = 2; fields[8] = 1; fields[12] = 1; fields[14] = 32; fields[16] = 3;
            BitConverter.GetBytes(0x00FF0000).CopyTo(fields, 40); BitConverter.GetBytes(0x0000FF00).CopyTo(fields, 44); BitConverter.GetBytes(0x000000FF).CopyTo(fields, 48);
            fields[52] = 255; fields[58] = 255;      // one blue pixel, one red
            using (var m = new MemoryStream(DibImage.ToPng(fields)))
            using (var b = new Bitmap(m))
                Eq("0,0,255 255,0,0", b.GetPixel(0, 0).R + "," + b.GetPixel(0, 0).G + "," + b.GetPixel(0, 0).B + " " + b.GetPixel(1, 0).R + "," + b.GetPixel(1, 0).G + "," + b.GetPixel(1, 0).B, "masked bitmap");

            var drop = DibImage.DropList(new[] { @"C:\a", @"C:\b" });
            Eq("20 1 C:\\a|C:\\b||", drop[0] + " " + drop[16] + " " + Encoding.Unicode.GetString(drop, 20, drop.Length - 20).Replace('\0', '|'), "a list of files for pasting");
        }

        static void ClipFiles()
        {
            string dir = Path.Combine(Path.GetTempPath(), "bn-test-" + Guid.NewGuid().ToString("N")), path = Path.Combine(dir, ClipStore.FileName);
            var log = new List<string>();
            Func<ClipHistory> load = () => { var x = new ClipHistory(); new ClipStore(x, dir, 100000, log.Add).Dispose(); return x; };
            try
            {
                var h = new ClipHistory();
                using (var s = new ClipStore(h, dir, 100000, log.Add))
                {
                    h.Add(ClipData.OfText("made-up words \U0001F338"));
                    h.Add(ClipData.OfFiles(@"C:\made-up\x.txt"));
                    h.Add(ClipData.OfPicture(TestPng(6, 2, Color.Red)));
                    h.Pin(h.Items[2], true);
                    Eq(false, File.Exists(path), "not written at once");
                }
                Eq(true, File.Exists(path), "written when disposed");
                Eq(false, File.Exists(path + ".tmp"), "nothing left beside it");
                var raw = File.ReadAllBytes(path);
                Eq(false, Encoding.UTF8.GetString(raw).Contains("made-up") || Encoding.Unicode.GetString(raw).Contains("made-up"), "not in the clear");
                var back = load();
                Eq("Picture Files Text", string.Join(" ", back.Items.Select(i => i.Kind.ToString()).ToArray()), "all kinds come back in order");
                Eq(true, back.Items[2].Pinned && !back.Items[0].Pinned, "with their pins");
                Eq("made-up words \U0001F338|6x2|" + h.Items[1].Time.Ticks, back.Items[2].Data.Text + "|" + back.Items[0].Width + "x" + back.Items[0].Height + "|" + back.Items[1].Time.Ticks, "and contents");

                using (var s = new ClipStore(back, dir, 20, log.Add))
                {
                    long length = new FileInfo(path).Length;
                    back.Add(ClipData.OfText("debounced"));
                    // Only the size is looked at while waiting: opening the file could get in the way of the writing
                    for (int i = 0; i < 300 && new FileInfo(path).Length == length; i++) { System.Threading.Thread.Sleep(10); }
                    s.Flush();
                    Eq(4, load().Items.Count, "written a moment later by itself");
                    back.Clear();
                    s.Flush();
                    Eq(1, load().Items.Count, "clear removes the others from disk");
                    back.Delete(back.Items[0]);
                    s.Flush();
                    Eq(false, File.Exists(path), "an empty history leaves no file");
                }
                using (var s = new ClipStore(h, dir, 100000, log.Add)) { h.Add(ClipData.OfText("again")); s.Flush(); h.Add(ClipData.OfText("waiting")); s.Forget(); }
                Eq(false, File.Exists(path), "forgetting removes the file, also with a change waiting");
                Eq(true, h.Items.Count > 0, "and keeps the list in memory");
                File.WriteAllBytes(path, new byte[] { 9 });
                ClipStore.Delete(dir);
                Eq(false, File.Exists(path), "an old file can be removed without loading it");
                Eq("", string.Join("; ", log.ToArray()), "nothing went wrong");

                using (var s = new ClipStore(h, dir, 20, log.Add))
                {
                    s.Flush();
                    using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)) { h.Add(ClipData.OfText("while held")); s.Flush(); }
                    Eq(true, log.Count > 0, "a held file is noted");
                    for (int i = 0; i < 300 && File.Exists(path + ".tmp"); i++) System.Threading.Thread.Sleep(10);
                    Eq(false, File.Exists(path + ".tmp"), "tried again by itself");
                }
                Eq("while held", load().Items[0].Preview, "and written once it is free");
                log.Clear();

                File.WriteAllBytes(path, new byte[] { 1, 2, 3, 4 });
                var broken = new ClipHistory();
                using (var s = new ClipStore(broken, dir, 100000, log.Add))
                {
                    Eq("0 1", broken.Items.Count + " " + log.Count, "a broken file is an empty history, and is noted");
                    broken.Add(ClipData.OfText("fresh"));
                }
                Eq(1, load().Items.Count, "and is written over");
                File.WriteAllBytes(path, System.Security.Cryptography.ProtectedData.Protect(new byte[] { 1, 0, 0, 0, 5, 0, 0, 0, 0 }, Encoding.UTF8.GetBytes("BetterNotifications Clipboard 1"), System.Security.Cryptography.DataProtectionScope.CurrentUser));
                Eq(0, load().Items.Count, "nor does a cut off one crash");
            }
            finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
        }

        static void Shelf()
        {
            string dir = Path.Combine(Path.GetTempPath(), "bn-test-" + Guid.NewGuid().ToString("N")), path = Path.Combine(dir, FileShelf.FileName);
            var log = new List<string>();
            try
            {
                Directory.CreateDirectory(Path.Combine(dir, "folder"));
                string a = Path.Combine(dir, "a.txt"), b = Path.Combine(dir, "b.txt"), folder = Path.Combine(dir, "folder");
                File.WriteAllText(a, "a"); File.WriteAllText(b, "b");
                using (var s = new FileShelf(dir, 100000, log.Add))
                {
                    int changes = 0;
                    s.Changed += () => changes++;
                    Eq(3, s.Add(new[] { a, b, folder + "\\" }), "files and folders");
                    Eq(0, s.Add(new[] { a.ToUpperInvariant(), folder, "relative.txt", @"C:relative", @"\rooted", "", null, "C:\\bad|<>\0" }), "no duplicates and only full paths");
                    Eq("a.txt|b.txt|folder", string.Join("|", s.Items.Select(i => i.Name).ToArray()), "in the order dropped");
                    s.Move(2, 0); s.Move(1, 99); s.Move(-1, 0);
                    Eq("folder|b.txt|a.txt", string.Join("|", s.Items.Select(i => i.Name).ToArray()), "moved");
                    File.Delete(b);
                    s.Refresh();
                    Eq("False True False", string.Join(" ", s.Items.Select(i => i.Missing.ToString()).ToArray()), "a missing file is marked");
                    Eq(true, changes > 0, "changes are told");
                }
                Eq(true, File.ReadAllText(path).StartsWith("{\"paths\":["), "plain JSON");
                using (var s = new FileShelf(dir, 100000, log.Add))
                {
                    Eq("folder|b.txt|a.txt", string.Join("|", s.Items.Select(i => i.Name).ToArray()), "comes back in order");
                    Eq(1, s.Sweep(), "missing ones are swept");
                    s.Remove(s.Items[0]);
                    s.Flush();
                    Eq(true, File.Exists(a) && Directory.Exists(folder), "the files themselves are not touched");
                    Eq(1, s.Items.Count, "removed");
                    Eq(49, s.Add(Enumerable.Range(0, 60).Select(i => Path.Combine(dir, "n" + i))), "the shelf holds 50");
                    Eq(true, s.Items[1].Missing, "added but not there is marked at once");
                    s.Clear();
                    s.Flush();
                    Eq(false, File.Exists(path), "clear removes the file");
                }
                Eq("", string.Join("; ", log.ToArray()), "nothing went wrong");
                File.WriteAllText(path, "{\"paths\":");
                using (var s = new FileShelf(dir, 100000, log.Add)) Eq("0 1", s.Items.Count + " " + log.Count, "a broken file is an empty shelf");
                File.WriteAllText(path, "{\"paths\":[1,null,\"x\"]}");
                using (var s = new FileShelf(dir, 100000, log.Add)) Eq(0, s.Items.Count, "odd entries are skipped");
                using (var s = new FileShelf()) Eq(1, s.Add(new[] { a }), "without a folder it lives in memory");
            }
            finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
        }
    }
}
