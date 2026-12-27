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
            public bool WriteFails;
            public System.Threading.ManualResetEvent Slow;      // a program that takes its time handing over the data
            public System.Threading.Thread Reader;
            public readonly Dictionary<string, int?> Marks = new Dictionary<string, int?>();
            public int Busy, Reads, Opens, Closes, Listeners;
            public IntPtr Owner { get; set; }
            public bool Listen(IntPtr window) { Listeners++; return true; }
            public void Unlisten(IntPtr window) { Listeners--; }
            public bool TryOpen(IntPtr window) { if (Busy > 0) { Busy--; return false; } Opens++; return true; }
            public void Close() { Closes++; }
            public bool Has(string format) { return Marks.ContainsKey(format); }
            public int? Number(string format) { return Marks[format]; }
            public ClipData Read(long max, long maxBitmap)
            {
                Reads++; Reader = System.Threading.Thread.CurrentThread;
                if (Slow != null) Slow.WaitOne(5000);
                return Content;
            }
            public bool Write(ClipData data) { Written = data; return !WriteFails; }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessageW")]
        static extern IntPtr SendMessage(IntPtr window, int msg, IntPtr w, IntPtr l);
        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "PostMessageW")]
        static extern bool PostMessage(IntPtr window, int msg, IntPtr w, IntPtr l);

        static bool Pump(Func<bool> until)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (!until())
            {
                if (clock.ElapsedMilliseconds > 5000) return false;
                Application.DoEvents();
                System.Threading.Thread.Sleep(2);
            }
            return true;
        }

        /// <summary>Until everything posted to the clipboard thread has run and come back.</summary>
        static void Settle(ClipWatcher w)
        {
            bool back = false;
            w.Echo(() => back = true);
            Eq(true, Pump(() => back), "the clipboard thread answers");
        }

        static void Clips()
        {
            ClipList(); ClipLimits(); ClipWatching(); ClipPictures(); ClipFiles(); ClipHeld(); ClipUnread(); Shelf(); ShelfUnread(); ShelfLeftovers(); SetAside(); ClipTrouble();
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
            var waits = new Queue<KeyValuePair<int, Action>>();
            var w = new ClipWatcher(h, fake, (ms, a) => { lock (waits) waits.Enqueue(new KeyValuePair<int, Action>(ms, a)); });
            Func<int> waiting = () => { lock (waits) return waits.Count; };
            Func<bool> runWait = () =>
            {
                Action a;
                lock (waits) { if (waits.Count == 0) return false; a = waits.Dequeue().Value; }
                w.OnClipThread(a); Settle(w);
                return true;
            };
            Action runWaits = () => { while (runWait()) { } };
            Action copy = () => { SendMessage(w.Window, ClipWatcher.WM_CLIPBOARDUPDATE, IntPtr.Zero, IntPtr.Zero); Settle(w); };

            Eq("False 0 True", w.On + " " + fake.Listeners + " " + (w.ClipThread == null), "off at first: no thread, no window, no listener");
            w.On = true; w.On = true;
            Settle(w);
            var thread = w.ClipThread;
            Eq("True 1 True True", w.On + " " + fake.Listeners + " " + (w.Window != IntPtr.Zero) + " " + (thread.GetApartmentState() == System.Threading.ApartmentState.STA), "on");
            Eq(0, fake.Reads, "what was there before is not taken");
            copy();
            Eq("copied", Texts(h.Items), "a copy is kept");
            Eq(true, fake.Reader == thread && thread != System.Threading.Thread.CurrentThread, "read on the clipboard's own thread");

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
            Eq("1 20 allowed|copied", waiting() + " " + waits.Peek().Key + " " + Texts(h.Items), "held by another program: try again later");
            runWaits();
            Eq("late|allowed|copied", Texts(h.Items), "and then it is read");
            fake.Busy = 100; fake.Reads = 0;
            copy();
            int tries = 0;
            while (tries < 20 && runWait()) tries++;
            Eq("5 0", tries + " " + fake.Reads, "gives up after a few tries");
            fake.Busy = 1; fake.Content = ClipData.OfText("stale");
            copy(); fake.Content = ClipData.OfText("newer"); copy();
            runWaits();
            Eq("newer|late|allowed|copied", Texts(h.Items), "a newer copy replaces a waiting read");

            var results = new List<string>();
            var item = h.Items[3];
            fake.Busy = 1;
            w.Put(item, ok => results.Add("first " + ok));
            Settle(w);
            Eq(0, results.Count, "waits for the clipboard");
            runWaits();
            Eq("first True copied", string.Join(",", results.ToArray()) + " " + fake.Written.Text, "put back");
            fake.Owner = w.Window; fake.Content = fake.Written; fake.Reads = 0;
            copy();
            Eq("0 newer|late|allowed|copied", fake.Reads + " " + Texts(h.Items), "our own change is ignored");
            fake.Owner = IntPtr.Zero;

            results.Clear(); fake.Busy = 2;
            w.Put(h.Items[1], ok => results.Add("old " + ok));
            w.Put(h.Items[0], ok => results.Add("new " + ok));
            Settle(w); runWaits();
            Eq("new True newer", string.Join(",", results.ToArray()) + " " + fake.Written.Text, "a newer put wins, and only it answers");

            results.Clear(); fake.Busy = 100;
            w.Put(item, ok => results.Add("" + ok));
            Settle(w); runWaits();
            Eq("False", string.Join(",", results.ToArray()), "a put that never gets the clipboard says so");

            results.Clear(); fake.Busy = 1; fake.WriteFails = true; fake.Content = ClipData.OfText("still wanted");
            copy();
            w.Put(item, ok => results.Add("" + ok));
            Settle(w); runWaits();
            Eq("False still wanted", string.Join(",", results.ToArray()) + " " + h.Items[0].Preview, "a failed put does not drop the read that waits");
            fake.WriteFails = false; fake.Busy = 0;

            fake.Content = new ClipData { Kind = ClipKind.Picture, Bmp = DibImage.Bmp(DibImage.FromPng(TestPng(4, 3, Color.Blue))) };
            copy();
            Eq("Picture 4x3", h.Items[0].Kind + " " + h.Items[0].Width + "x" + h.Items[0].Height, "a bitmap is kept as PNG");
            int count = h.Items.Count;
            fake.Content = ClipData.OfPicture(new byte[] { 0x89, (byte)'P', 1, 2, 3 });
            copy();
            Eq(count, h.Items.Count, "what only starts like a PNG is not kept");

            // A slow program holds up the clipboard thread only, and several copies in the meantime are read once
            fake.Slow = new System.Threading.ManualResetEvent(false);
            fake.Content = ClipData.OfText("slow"); fake.Reads = 0;
            PostMessage(w.Window, ClipWatcher.WM_CLIPBOARDUPDATE, IntPtr.Zero, IntPtr.Zero);
            Eq(true, Pump(() => fake.Reads == 1), "stuck in a read");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < 3; i++) PostMessage(w.Window, ClipWatcher.WM_CLIPBOARDUPDATE, IntPtr.Zero, IntPtr.Zero);
            w.Put(item);
            Eq(true, clock.ElapsedMilliseconds < 1000, "nothing here waits for it");
            fake.Slow.Set();
            Settle(w); Settle(w);
            Eq("2 slow", fake.Reads + " " + h.Items[0].Preview, "one read for all that came meanwhile");

            // Switched off with a result on its way and a read stuck: neither gets in
            fake.Content = ClipData.OfText("on the way");
            fake.Slow = null;
            bool sent = false;
            SendMessage(w.Window, ClipWatcher.WM_CLIPBOARDUPDATE, IntPtr.Zero, IntPtr.Zero);
            w.OnClipThread(() => sent = true);
            var until = System.Diagnostics.Stopwatch.StartNew();
            while (!sent && until.ElapsedMilliseconds < 5000) System.Threading.Thread.Sleep(2);      // without pumping
            count = h.Items.Count;
            w.On = false;
            Application.DoEvents();
            Eq("True False " + count, sent + " " + w.On + " " + h.Items.Count, "switched off: what was converted is dropped");
            Eq(true, thread.Join(5000), "and the thread ends");
            Eq(0, fake.Listeners, "without a listener");
            bool? put = null;
            w.Put(item, ok => put = ok);
            Eq(false, put, "and nothing is put back");

            fake.Slow = new System.Threading.ManualResetEvent(false);
            fake.Reads = 0;
            w.On = true; Settle(w);
            thread = w.ClipThread;
            PostMessage(w.Window, ClipWatcher.WM_CLIPBOARDUPDATE, IntPtr.Zero, IntPtr.Zero);
            Pump(() => fake.Reads == 1);
            clock.Restart();
            w.Dispose();
            Eq(true, clock.ElapsedMilliseconds < 1000, "switching off does not wait either");
            fake.Slow.Set();
            Eq(true, thread.Join(5000), "the stuck thread ends later");
            Application.DoEvents();
            Eq(count, h.Items.Count, "and brings nothing");
        }

        static void ClipPictures()
        {
            var png = TestPng(5, 4, Color.FromArgb(255, 10, 200, 30));
            var dib = DibImage.FromPng(png);
            Eq(40 + 5 * 4 * 4, dib.Length, "a 32 bit bitmap");
            using (var m = new MemoryStream(DibImage.ToPng(DibImage.Bmp(dib))))
            using (var b = new Bitmap(m))
                Eq("5x4 10,200,30", b.Width + "x" + b.Height + " " + b.GetPixel(4, 3).R + "," + b.GetPixel(4, 3).G + "," + b.GetPixel(4, 3).B, "to a bitmap and back");

            // What Windows hands out for a screen picture: BI_BITFIELDS, the masks between header and pixels
            var fields = new byte[52 + 8];
            BitConverter.GetBytes(40).CopyTo(fields, 0); fields[4] = 2; fields[8] = 1; fields[12] = 1; fields[14] = 32; fields[16] = 3;
            BitConverter.GetBytes(0x00FF0000).CopyTo(fields, 40); BitConverter.GetBytes(0x0000FF00).CopyTo(fields, 44); BitConverter.GetBytes(0x000000FF).CopyTo(fields, 48);
            fields[52] = 255; fields[58] = 255;      // one blue pixel, one red
            using (var m = new MemoryStream(DibImage.ToPng(DibImage.Bmp(fields))))
            using (var b = new Bitmap(m))
                Eq("0,0,255 255,0,0", b.GetPixel(0, 0).R + "," + b.GetPixel(0, 0).G + "," + b.GetPixel(0, 0).B + " " + b.GetPixel(1, 0).R + "," + b.GetPixel(1, 0).G + "," + b.GetPixel(1, 0).B, "masked bitmap");

            var header = new byte[40];
            header[0] = 40;
            Action<int, int> size = (x, y) => { BitConverter.GetBytes(x).CopyTo(header, 4); BitConverter.GetBytes(y).CopyTo(header, 8); };
            size(3840, 2160);
            Eq(true, DibImage.DibFits(header, 40 << 20), "a 4K screen fits");
            size(7680, -4320);
            Eq(false, DibImage.DibFits(header, 40 << 20), "an 8K one does not, top down or not");
            size(int.MaxValue, int.MinValue);
            Eq(false, DibImage.DibFits(header, 40 << 20) || DibImage.DibFits(null, 100) || DibImage.DibFits(new byte[8], 100), "nor nonsense");

            Eq(true, DibImage.IsPng(png, 40 << 20), "a PNG");
            var bad = (byte[])png.Clone(); bad[5] = 0;
            Eq(false, DibImage.IsPng(bad, 40 << 20) || DibImage.IsPng(png.Take(23).ToArray(), 40 << 20) || DibImage.IsPng(png, 5 * 4 * 4 - 1), "damaged, cut off or too large");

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
                var pics = Directory.GetFiles(dir, "clip-*.pic");
                Eq("1 False", pics.Length + " " + DibImage.IsPng(File.ReadAllBytes(pics[0]), long.MaxValue), "a picture in a file of its own, encrypted");
                var stamp = new DateTime(2001, 1, 1);
                File.SetLastWriteTimeUtc(pics[0], stamp);
                File.WriteAllBytes(Path.Combine(dir, "clip-orphan.pic"), new byte[1]);
                using (var s = new ClipStore(h, dir, 100000, log.Add)) { h.Add(ClipData.OfText("small change")); s.Flush(); h.Delete(h.Items[0]); }
                Eq(stamp, File.GetLastWriteTimeUtc(pics[0]), "which is not written again");
                Eq(false, File.Exists(Path.Combine(dir, "clip-orphan.pic")), "files nothing refers to are removed");
                var back = load();
                Eq("Picture Files Text", string.Join(" ", back.Items.Select(i => i.Kind.ToString()).ToArray()), "all kinds come back in order");
                Eq(true, back.Items[2].Pinned && !back.Items[0].Pinned, "with their pins");
                Eq("made-up words \U0001F338|6x2|" + h.Items[1].Time.Ticks, back.Items[2].Data.Text + "|" + back.Items[0].Width + "x" + back.Items[0].Height + "|" + back.Items[1].Time.Ticks, "and contents");

                using (var s = new ClipStore(back, dir, 20, log.Add))
                {
                    long length = new FileInfo(path).Length;
                    back.Add(ClipData.OfText("debounced"));
                    // Only the size is looked at while waiting: opening the file could get in the way of the writing
                    // (and while it is being replaced there is no file for a moment)
                    Func<long> now = () => { try { return new FileInfo(path).Length; } catch (FileNotFoundException) { return length; } };
                    for (int i = 0; i < 300 && now() == length; i++) { System.Threading.Thread.Sleep(10); }
                    s.Flush();
                    Eq(4, load().Items.Count, "written a moment later by itself");
                    back.Clear();
                    s.Flush();
                    Eq(1, load().Items.Count, "clear removes the others from disk");
                    back.Delete(back.Items[0]);
                    s.Flush();
                    Eq(false, File.Exists(path), "an empty history leaves no file");
                }
                using (var s = new ClipStore(h, dir, 100000, log.Add))
                {
                    h.Add(ClipData.OfText("again")); s.Flush(); h.Add(ClipData.OfText("waiting"));
                    Eq(true, s.Forget(), "gone at once");
                }
                Eq("True 0", ClipStore.Gone(dir) + " " + Directory.GetFiles(dir).Length, "forgetting removes every file, also with a change waiting");
                Eq(true, h.Items.Count > 0, "and keeps the list in memory");
                using (var s = new ClipStore(h, dir, 100000, log.Add)) { }
                Eq(false, ClipStore.Gone(dir), "storing again");
                Eq(true, ClipStore.Delete(dir), "the files can be removed without loading them");
                Eq(true, ClipStore.Gone(dir), "all of them");
                Eq("", string.Join("; ", log.ToArray()), "nothing went wrong");

                File.WriteAllBytes(path, new byte[] { 1, 2, 3, 4 });
                var broken = new ClipHistory();
                using (var s = new ClipStore(broken, dir, 100000, log.Add))
                {
                    Eq("0 1", broken.Items.Count + " " + log.Count, "a broken file is an empty history, and is noted");
                    broken.Add(ClipData.OfText("fresh"));
                }
                Eq(1, load().Items.Count, "a new one is written");
                Eq("1,2,3,4", string.Join(",", File.ReadAllBytes(path + ".bad")), "and the broken one is set aside as it was");
                using (var s = new ClipStore(broken, dir, 100000, log.Add)) broken.Clear();
                Eq(true, ClipStore.Gone(dir), "clearing removes that too");
                File.WriteAllBytes(path, System.Security.Cryptography.ProtectedData.Protect(new byte[] { 2, 0, 0, 0, 5, 0, 0, 0, 0 }, Encoding.UTF8.GetBytes("BetterNotifications Clipboard 1"), System.Security.Cryptography.DataProtectionScope.CurrentUser));
                Eq(0, load().Items.Count, "nor does a cut off one crash");
            }
            finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
        }

        static FileStream Hold(string path) { return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None); }

        static bool Soon(Func<bool> until)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (!until() && clock.ElapsedMilliseconds < 8000) System.Threading.Thread.Sleep(20);
            return until();
        }

        static List<string> HistoryIn(string dir)
        {
            var h = new ClipHistory();
            new ClipStore(h, dir, 100000, m => { }).Dispose();
            return h.Items.Select(i => i.Preview).ToList();
        }

        /// <summary>Another program holds a file for a while.</summary>
        static void ClipHeld()
        {
            string dir = Path.Combine(Path.GetTempPath(), "bn-test-" + Guid.NewGuid().ToString("N")), path = Path.Combine(dir, ClipStore.FileName);
            var log = new List<string>();
            Func<ClipHistory> fill = () =>
            {
                var x = new ClipHistory();
                using (var s = new ClipStore(x, dir, 100000, log.Add)) { x.Add(ClipData.OfText("pinned")); x.Pin(x.Items[0], true); x.Add(ClipData.OfText("old")); }
                return x;
            };
            try
            {
                var h = fill();
                var st = new ClipStore(h, dir, 100000, log.Add);
                using (Hold(path))
                {
                    Eq(false, st.Forget(), "the caller learns that it is not gone");
                    Eq(false, ClipStore.Gone(dir), "and can ask");
                    st.Dispose();
                    System.Threading.Thread.Sleep(1200);      // past several tries
                }
                Eq(true, Soon(() => ClipStore.Gone(dir) && !File.Exists(Path.Combine(dir, ClipStore.MarkerName))), "forgetting is tried until it is done");

                fill();
                using (Hold(path))
                {
                    Eq(false, ClipStore.Delete(dir, log.Add), "nor can it be deleted");
                    Eq(true, File.Exists(Path.Combine(dir, ClipStore.MarkerName)), "a marker is left");
                }
                Eq("", string.Join(",", HistoryIn(dir).ToArray()), "with which a restart loads nothing");
                Eq(true, ClipStore.Gone(dir), "and removes it");

                h = fill();
                st = new ClipStore(h, dir, 100000, log.Add);
                using (Hold(path))
                {
                    h.Clear();
                    Eq(false, st.Flush(), "not written");
                    st.Dispose();
                }
                Eq("pinned", string.Join(",", HistoryIn(dir).ToArray()), "what was cleared does not come back after a restart");
                Eq(false, File.Exists(Path.Combine(dir, ClipStore.MarkerName)), "the marker goes once the index is right");

                h = fill();
                st = new ClipStore(h, dir, 100000, log.Add);
                log.Clear();
                using (Hold(path)) { h.Clear(); System.Threading.Thread.Sleep(2500); }
                Eq(true, Soon(() => !File.Exists(Path.Combine(dir, ClipStore.MarkerName)) && !File.Exists(path + ".tmp")), "writing is not given up");
                Eq("1 pinned", log.Count + " " + string.Join(",", HistoryIn(dir).ToArray()), "noted once, then written");
                st.Dispose();
            }
            finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
        }

        /// <summary>The stored history cannot be read at the start.</summary>
        static void ClipUnread()
        {
            string dir = Path.Combine(Path.GetTempPath(), "bn-test-" + Guid.NewGuid().ToString("N")), path = Path.Combine(dir, ClipStore.FileName);
            var waits = new List<Action>();
            Action<int, Action> later = (ms, a) => waits.Add(a);
            Action<bool> fill = picture =>
            {
                ClipStore.Delete(dir);
                var x = new ClipHistory();
                using (var s = new ClipStore(x, dir, 100000, m => { }))
                {
                    x.Add(ClipData.OfText("pinned")); x.Pin(x.Items[0], true); x.Add(ClipData.OfText("old"));
                    if (picture) x.Add(ClipData.OfPicture(TestPng(3, 3, Color.Red)));
                }
            };
            try
            {
                fill(false);
                var before = File.ReadAllBytes(path);
                var h = new ClipHistory();
                int raised = 0;
                h.Changed += r => raised++;
                ClipStore st;
                using (Hold(path)) st = new ClipStore(h, dir, 100000, m => { }, later);
                h.Add(ClipData.OfText("new"));
                st.Flush();
                Eq(true, before.SequenceEqual(File.ReadAllBytes(path)), "a file that could not be read is not written over");
                waits[0](); st.Flush();
                Eq("new|old|pinned True 2", Texts(h.Items) + " " + h.Items[2].Pinned + " " + raised, "read later and merged behind");
                st.Dispose();
                Eq("new,old,pinned", string.Join(",", HistoryIn(dir).ToArray()), "and written");

                fill(true);
                var picture = Directory.GetFiles(dir, "clip-*.pic")[0];
                h = new ClipHistory();
                waits.Clear();
                using (Hold(picture)) st = new ClipStore(h, dir, 100000, m => { }, later);
                Eq("0 1", h.Items.Count + " " + waits.Count, "a held picture makes the load wait too");
                h.Add(ClipData.OfText("new"));
                st.Dispose();
                Eq(4, HistoryIn(dir).Count, "read at the latest when closing");

                fill(false);
                h = new ClipHistory();
                h.Add(ClipData.OfText("kept"));
                waits.Clear();
                using (Hold(path))
                {
                    st = new ClipStore(h, dir, 100000, m => { }, later);
                    h.Clear();
                    st.Dispose();
                }
                Eq("pinned", string.Join(",", HistoryIn(dir).ToArray()), "cleared while unread: only the pinned ones come back");
            }
            finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
        }

        static void ShelfUnread()
        {
            string dir = Path.Combine(Path.GetTempPath(), "bn-test-" + Guid.NewGuid().ToString("N")), path = Path.Combine(dir, FileShelf.FileName);
            var waits = new List<Action>();
            Action<int, Action> later = (ms, a) => waits.Add(a);
            Func<string> stored = () => { using (var s = new FileShelf(dir, 100000, m => { })) return string.Join("|", s.Items.Select(i => i.Name).ToArray()); };
            try
            {
                using (var s = new FileShelf(dir, 100000, m => { })) s.Add(new[] { @"C:\made-up\a" });
                FileShelf held;
                using (Hold(path)) held = new FileShelf(dir, 100000, m => { }, later);
                held.Add(new[] { @"C:\made-up\b" });
                held.Flush();
                Eq("a", stored(), "a shelf that could not be read is not written over");
                waits[0]();
                Eq("a|b", string.Join("|", held.Items.Select(i => i.Name).ToArray()), "read later and merged");
                held.Dispose();
                Eq("a|b", stored(), "and written");

                using (Hold(path)) held = new FileShelf(dir, 100000, m => { }, later);
                held.Add(new[] { @"C:\made-up\c" });
                held.Dispose();
                Eq("a|b|c", stored(), "read at the latest when closing");

                using (Hold(path)) held = new FileShelf(dir, 100000, m => { }, later);
                held.Clear();
                held.Dispose();
                Eq("", stored(), "clearing an unread shelf removes it");

                File.WriteAllText(path, "{broken");
                using (var s = new FileShelf(dir, 100000, m => { })) s.Add(new[] { @"C:\made-up\c" });
                Eq("{broken c", File.ReadAllText(path + ".bad") + " " + stored(), "one that cannot be parsed is set aside");
            }
            finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
        }

        static void ShelfLeftovers()
        {
            string dir = Path.Combine(Path.GetTempPath(), "bn-test-" + Guid.NewGuid().ToString("N")), path = Path.Combine(dir, FileShelf.FileName);
            Func<string> stored = () => { using (var s = new FileShelf(dir, 100000, m => { })) return string.Join("|", s.Items.Select(i => i.Name).ToArray()); };
            Action fill = () => { using (var s = new FileShelf(dir, 100000, m => { })) s.Add(new[] { @"C:\made-up\a", @"C:\made-up\b" }); };
            try
            {
                fill();
                File.WriteAllText(path + ".tmp", "x"); File.WriteAllText(path + ".bad", "x");
                using (var s = new FileShelf(dir, 100000, m => { })) s.Clear();
                Eq("", string.Join(",", Directory.GetFiles(dir).Select(Path.GetFileName).ToArray()), "clearing the shelf leaves no file behind");

                fill();
                var held = new FileShelf(dir, 100000, m => { });
                using (Hold(path)) { held.Clear(); held.Dispose(); }
                Eq("", stored(), "a clear that could not be written stays cleared after a restart");
                Eq(0, Directory.GetFiles(dir).Length, "and nothing is left");

                fill();
                held = new FileShelf(dir, 100000, m => { });
                using (Hold(path)) { held.Remove(held.Items[0]); held.Dispose(); }
                Eq("b", stored(), "so does a removal");
                Eq(FileShelf.FileName, string.Join(",", Directory.GetFiles(dir).Select(Path.GetFileName).ToArray()), "the marker goes once it is written");
            }
            finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
        }

        /// <summary>An index that cannot be understood is kept, with its pictures.</summary>
        static void SetAside()
        {
            string dir = Path.Combine(Path.GetTempPath(), "bn-test-" + Guid.NewGuid().ToString("N")), path = Path.Combine(dir, ClipStore.FileName), bad = path + ".bad";
            Func<int> pictures = () => Directory.GetFiles(dir, "clip-*.pic*").Length;
            Func<ClipHistory, ClipStore> open = h => new ClipStore(h, dir, 100000, m => { });
            Action spoil = () =>
            {
                ClipStore.Delete(dir);
                var x = new ClipHistory();
                using (var s = open(x)) x.Add(ClipData.OfPicture(TestPng(3, 3, Color.Red)));
                File.WriteAllBytes(path, new byte[] { 1, 2, 3 });
            };
            try
            {
                spoil();
                var h = new ClipHistory();
                using (var s = open(h))
                {
                    h.Add(ClipData.OfPicture(TestPng(2, 2, Color.Blue)));
                    s.Flush();
                    Eq("True 2", File.Exists(bad) + " " + pictures(), "the pictures of a set aside index stay");
                    h.Delete(h.Items[0]);
                    s.Flush();
                    Eq(1, pictures(), "while a removed one goes");
                }
                using (var s = open(new ClipHistory())) { }
                Eq("True 1", File.Exists(bad) + " " + pictures(), "also after a restart");
                File.SetLastWriteTimeUtc(bad, DateTime.UtcNow.AddDays(-8));
                using (var s = open(new ClipHistory())) { }
                Eq("False 0", File.Exists(bad) + " " + pictures(), "for a week");

                spoil();
                h = new ClipHistory();
                using (var s = open(h)) h.Clear();
                Eq("False 0", File.Exists(bad) + " " + pictures(), "or until the next clear");
                spoil();
                using (var s = open(new ClipHistory())) s.Forget();
                Eq(0, Directory.GetFiles(dir).Length, "or forgetting");

                // Held while everything is deleted, and storing is switched on again
                spoil();
                using (var s = open(new ClipHistory())) { }
                h = new ClipHistory();
                ClipStore again;
                using (Hold(bad))
                {
                    Eq(false, ClipStore.Delete(dir, m => { }), "a held one is not gone");
                    again = open(h);
                    h.Add(ClipData.OfText("new"));
                    again.Flush();
                }
                Eq(true, Soon(() => !File.Exists(bad) && !File.Exists(Path.Combine(dir, ClipStore.MarkerName))), "it is still tried");
                again.Dispose();
                Eq("new", string.Join(",", HistoryIn(dir).ToArray()), "and the new history is kept");

                spoil();
                using (var s = open(new ClipHistory())) { }
                using (Hold(bad))
                {
                    ClipStore.Delete(dir, m => { });
                    h = new ClipHistory();
                    again = open(h);
                    h.Add(ClipData.OfText("new"));
                    again.Dispose();
                }
                using (var s = open(new ClipHistory())) { }
                Eq("False new", File.Exists(bad) + " " + string.Join(",", HistoryIn(dir).ToArray()), "across a restart too");
            }
            finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
        }

        static void ClipTrouble()
        {
            string dir = Path.Combine(Path.GetTempPath(), "bn-test-" + Guid.NewGuid().ToString("N"));
            var waits = new List<Action>();
            try
            {
                var h = new ClipHistory(); var log = new List<string>();
                using (var s = new ClipStore(h, dir, 100000, log.Add))
                {
                    int changes = 0;
                    s.BrokenChanged += () => changes++;
                    s.Patience = 2;
                    h.Add(ClipData.OfText("a")); Eq("True ", s.Flush() + " " + string.Join(";", log.ToArray()), "the very first write makes the folder and succeeds");
                    using (Hold(Path.Combine(dir, ClipStore.FileName)))
                    {
                        h.Add(ClipData.OfText("b")); s.Flush();
                        Eq("False 0", s.Broken + " " + changes, "one failure is not trouble yet");
                        s.Flush();
                        Eq("True 1", s.Broken + " " + changes, "several are");
                    }
                    s.Flush();
                    Eq("False 2", s.Broken + " " + changes, "and it is over once written");
                }
                using (var s = new FileShelf(dir, 100000, m => { })) s.Add(new[] { @"C:\made-up\a" });
                FileShelf shelf;
                using (Hold(Path.Combine(dir, FileShelf.FileName)))
                {
                    shelf = new FileShelf(dir, 100000, m => { }, (ms, a) => waits.Add(a));
                    shelf.Patience = 3;
                    Eq(false, shelf.Broken, "nor one that cannot be read at once");
                    waits[0](); waits[1]();
                    Eq(true, shelf.Broken, "but one that stays so");
                }
                waits[2]();
                Eq(false, shelf.Broken, "until it is read");
                shelf.Dispose();
                Eq(false, new FileShelf().Broken, "a shelf in memory has no trouble");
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
