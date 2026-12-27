using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace BetterNotifications
{
    /// <summary>Everything the watcher asks of Windows, so that the tests never touch the real clipboard.</summary>
    interface IClipboard
    {
        bool Listen(IntPtr window);
        void Unlisten(IntPtr window);
        IntPtr Owner { get; }
        /// <returns>false while another program holds the clipboard</returns>
        bool TryOpen(IntPtr window);
        void Close();
        /// <summary>Whether a format of this registered name is there. Looks at no data.</summary>
        bool Has(string format);
        /// <summary>A DWORD stored in a registered format, or null if it cannot be read. Needs the clipboard open.</summary>
        int? Number(string format);
        /// <summary>Files, else text, else a picture; null for anything else or anything above the limits. Needs the clipboard open.</summary>
        ClipData Read(long maxBytes, long maxBitmapBytes);
        /// <summary>Replaces the contents, making the window the owner. Needs the clipboard open.</summary>
        bool Write(ClipData data);
    }

    /// <summary>
    /// Feeds a ClipHistory with what gets copied, while On. It starts off, and what was on the clipboard before is not taken.
    /// Belongs to the thread that made it, which needs a message loop.
    /// </summary>
    sealed class ClipWatcher : NativeWindow, IDisposable
    {
        public const string Excluded = "ExcludeClipboardContentFromMonitorProcessing", History = "CanIncludeInClipboardHistory", ViewerIgnore = "Clipboard Viewer Ignore";
        internal const int WM_CLIPBOARDUPDATE = 0x031D;
        const int WM_DONE = 0x8000 + 1;
        static readonly int[] Waits = { 20, 50, 100, 200, 400 };

        [DllImport("user32.dll")]
        static extern bool PostMessage(IntPtr window, int msg, IntPtr w, IntPtr l);

        sealed class Slot { public ClipData Data; public DateTime Time; public bool Ready; }

        readonly ClipHistory history;
        readonly IClipboard clip;
        readonly Action<int, Action> later;
        readonly Action<Action, Action> work;
        readonly Queue<Slot> waiting = new Queue<Slot>();      // keeps the order while a picture is still being converted
        readonly Queue<Action> done = new Queue<Action>();
        int reading, writing;       // a newer attempt makes the older ones give up

        /// <param name="later">runs an action after so many milliseconds, on this thread</param>
        /// <param name="work">runs the first action off this thread, then the second one on it</param>
        public ClipWatcher(ClipHistory history, IClipboard clip = null, Action<int, Action> later = null, Action<Action, Action> work = null)
        {
            this.history = history;
            this.clip = clip ?? new WinClipboard();
            this.later = later ?? Later;
            this.work = work ?? Work;
        }

        public bool On
        {
            get { return Handle != IntPtr.Zero; }
            set
            {
                if (value == On) return;
                if (value)
                {
                    CreateHandle(new CreateParams { Caption = "Better Notifications clipboard", Parent = new IntPtr(-3) });    // message-only window
                    if (!clip.Listen(Handle)) { Log.Write("The clipboard could not be watched"); DestroyHandle(); }
                }
                else
                {
                    reading++; writing++;
                    waiting.Clear();
                    lock (done) done.Clear();
                    clip.Unlisten(Handle);
                    DestroyHandle();
                }
            }
        }

        public void Dispose() { On = false; }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_CLIPBOARDUPDATE) Guard(() => ReadClipboard(++reading, 0));
            else if (m.Msg == WM_DONE)
            {
                // All of them: a job from before a switch off and on again may have left one without a message of its own
                Action[] next;
                lock (done) { next = done.ToArray(); done.Clear(); }
                foreach (var a in next) Guard(a);
            }
            else base.WndProc(ref m);
        }

        static void Guard(Action a)
        {
            try { a(); }
            catch (Exception ex) { Log.Write("Clipboard: " + ex.GetType().Name); }      // the type only: a message could quote what was copied
        }

        void ReadClipboard(int attempt, int tried)
        {
            if (attempt != reading || !On || clip.Owner == Handle) return;      // our own: something was put back
            if (!clip.TryOpen(Handle))
            {
                if (tried < Waits.Length) later(Waits[tried], () => Guard(() => ReadClipboard(attempt, tried + 1)));
                return;
            }
            ClipData data = null;
            try
            {
                // Marked as secret: not even looked at. The clipboard is open, so it cannot change between these questions and the reading.
                if (!clip.Has(Excluded) && !clip.Has(ViewerIgnore) && !(clip.Has(History) && (clip.Number(History) ?? 0) == 0))
                    data = clip.Read(history.MaxItemBytes, history.MaxItemBytes * 8);       // a bitmap is several times the size of its PNG
            }
            finally { clip.Close(); }
            if (data != null) Take(data);
        }

        void Take(ClipData data)
        {
            var slot = new Slot { Data = data, Time = DateTime.UtcNow, Ready = data.Dib == null };
            waiting.Enqueue(slot);
            if (slot.Ready) { Flush(); return; }
            byte[] png = null;
            work(() => { try { png = DibImage.ToPng(data.Dib); } catch (Exception ex) { Log.Write("A copied picture could not be read: " + ex.GetType().Name); } },
                () => { slot.Data = png == null ? null : ClipData.OfPicture(png); slot.Ready = true; Flush(); });
        }

        void Flush()
        {
            while (waiting.Count > 0 && waiting.Peek().Ready)
            {
                var s = waiting.Dequeue();
                if (s.Data != null) history.Add(s.Data, s.Time);
            }
        }

        /// <summary>Puts an entry back on the clipboard, waiting a little if another program has it. Works only while On.</summary>
        /// <param name="result">called once, on this thread; never if a newer Put or switching off came first</param>
        public void Put(ClipItem item, Action<bool> result = null) { Write(item.Data, ++writing, 0, result ?? (ok => { })); }

        void Write(ClipData data, int attempt, int tried, Action<bool> result)
        {
            if (attempt != writing) return;
            if (!On) { result(false); return; }
            if (!clip.TryOpen(Handle))
            {
                if (tried < Waits.Length) later(Waits[tried], () => Guard(() => Write(data, attempt, tried + 1, result)));
                else result(false);
                return;
            }
            bool ok = false;
            try { ok = clip.Write(data); }
            catch (Exception ex) { Log.Write("The clipboard could not be written: " + ex.GetType().Name); }
            finally { clip.Close(); }
            reading++;      // a read still waiting for its turn would only find what was just put there
            result(ok);
        }

        static void Later(int ms, Action a)
        {
            var t = new System.Windows.Forms.Timer { Interval = ms };
            t.Tick += (s, e) => { t.Dispose(); a(); };
            t.Start();
        }

        void Work(Action background, Action then)
        {
            IntPtr window = Handle;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                background();
                lock (done) done.Enqueue(then);
                PostMessage(window, WM_DONE, IntPtr.Zero, IntPtr.Zero);
            });
        }
    }

    /// <summary>Between the clipboard's bitmaps and PNG. No Windows clipboard calls in here.</summary>
    static class DibImage
    {
        /// <summary>A CF_DIB is a BMP file without its first 14 bytes.</summary>
        public static byte[] ToPng(byte[] dib)
        {
            int header = BitConverter.ToInt32(dib, 0), bits = BitConverter.ToInt16(dib, 14), compression = BitConverter.ToInt32(dib, 16), colours = BitConverter.ToInt32(dib, 32);
            if (colours == 0 && bits <= 8) colours = 1 << bits;
            int pixels = header + colours * 4 + (header == 40 && compression == 3 ? 12 : 0);      // 3: BI_BITFIELDS, the three masks follow the header
            var file = new byte[14 + dib.Length];
            file[0] = (byte)'B'; file[1] = (byte)'M';
            BitConverter.GetBytes(file.Length).CopyTo(file, 2);
            BitConverter.GetBytes(14 + pixels).CopyTo(file, 10);
            dib.CopyTo(file, 14);
            using (var source = new MemoryStream(file))
            using (var image = Image.FromStream(source))
            using (var target = new MemoryStream())
            {
                image.Save(target, ImageFormat.Png);
                return target.ToArray();
            }
        }

        /// <summary>32 bits, bottom up: what every program that pastes pictures understands.</summary>
        public static byte[] FromPng(byte[] png)
        {
            using (var source = new MemoryStream(png))
            using (var image = new Bitmap(source))
            {
                int w = image.Width, h = image.Height, row = w * 4;
                var dib = new byte[40 + row * h];
                BitConverter.GetBytes(40).CopyTo(dib, 0);
                BitConverter.GetBytes(w).CopyTo(dib, 4);
                BitConverter.GetBytes(h).CopyTo(dib, 8);
                dib[12] = 1; dib[14] = 32;
                var d = image.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try { for (int y = 0; y < h; y++) Marshal.Copy(IntPtr.Add(d.Scan0, y * d.Stride), dib, 40 + (h - 1 - y) * row, row); }
                finally { image.UnlockBits(d); }
                return dib;
            }
        }

        /// <summary>The CF_HDROP form of a list of files: a DROPFILES header, then the paths, each ending in a null and one more at the end.</summary>
        public static byte[] DropList(string[] files)
        {
            var names = Encoding.Unicode.GetBytes(string.Join("\0", files) + "\0\0");
            var b = new byte[20 + names.Length];
            b[0] = 20;      // where the names start
            b[16] = 1;      // they are Unicode
            names.CopyTo(b, 20);
            return b;
        }
    }

    sealed class WinClipboard : IClipboard
    {
        const uint CF_DIB = 8, CF_UNICODETEXT = 13, CF_HDROP = 15, GMEM_MOVEABLE = 2;

        [DllImport("user32.dll")] static extern bool AddClipboardFormatListener(IntPtr window);
        [DllImport("user32.dll")] static extern bool RemoveClipboardFormatListener(IntPtr window);
        [DllImport("user32.dll")] static extern IntPtr GetClipboardOwner();
        [DllImport("user32.dll")] static extern bool OpenClipboard(IntPtr window);
        [DllImport("user32.dll")] static extern bool CloseClipboard();
        [DllImport("user32.dll")] static extern bool EmptyClipboard();
        [DllImport("user32.dll")] static extern bool IsClipboardFormatAvailable(uint format);
        [DllImport("user32.dll")] static extern IntPtr GetClipboardData(uint format);
        [DllImport("user32.dll")] static extern IntPtr SetClipboardData(uint format, IntPtr data);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterClipboardFormat(string name);
        [DllImport("kernel32.dll")] static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);
        [DllImport("kernel32.dll")] static extern IntPtr GlobalLock(IntPtr memory);
        [DllImport("kernel32.dll")] static extern bool GlobalUnlock(IntPtr memory);
        [DllImport("kernel32.dll")] static extern IntPtr GlobalFree(IntPtr memory);
        [DllImport("kernel32.dll")] static extern UIntPtr GlobalSize(IntPtr memory);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern uint DragQueryFile(IntPtr drop, uint index, StringBuilder name, uint length);

        public bool Listen(IntPtr window) { return AddClipboardFormatListener(window); }
        public void Unlisten(IntPtr window) { RemoveClipboardFormatListener(window); }
        public IntPtr Owner { get { return GetClipboardOwner(); } }
        public bool TryOpen(IntPtr window) { return OpenClipboard(window); }
        public void Close() { CloseClipboard(); }
        public bool Has(string format) { return IsClipboardFormatAvailable(RegisterClipboardFormat(format)); }

        public int? Number(string format)
        {
            var b = Bytes(RegisterClipboardFormat(format), long.MaxValue, 4);
            return b == null || b.Length < 4 ? (int?)null : BitConverter.ToInt32(b, 0);
        }

        /// <summary>null if there is none or it is bigger than max; "take" cuts off what is read.</summary>
        static byte[] Bytes(uint format, long max, int take = int.MaxValue)
        {
            if (!IsClipboardFormatAvailable(format)) return null;
            IntPtr h = GetClipboardData(format);
            if (h == IntPtr.Zero) return null;
            long size = (long)GlobalSize(h).ToUInt64();
            if (size <= 0 || size > max || size > int.MaxValue) return null;
            IntPtr p = GlobalLock(h);
            if (p == IntPtr.Zero) return null;
            try
            {
                var b = new byte[Math.Min((int)size, take)];
                Marshal.Copy(p, b, 0, b.Length);
                return b;
            }
            finally { GlobalUnlock(h); }
        }

        public ClipData Read(long maxBytes, long maxBitmapBytes)
        {
            if (IsClipboardFormatAvailable(CF_HDROP))
            {
                IntPtr drop = GetClipboardData(CF_HDROP);
                if (drop == IntPtr.Zero) return null;
                uint n = DragQueryFile(drop, uint.MaxValue, null, 0);
                var files = new List<string>();
                long size = 0;
                for (uint i = 0; i < n; i++)
                {
                    var name = new StringBuilder((int)DragQueryFile(drop, i, null, 0) + 1);
                    DragQueryFile(drop, i, name, (uint)name.Capacity);
                    if ((size += name.Length * 2) > maxBytes) return null;
                    files.Add(name.ToString());
                }
                return files.Count == 0 ? null : ClipData.OfFiles(files.ToArray());
            }
            if (IsClipboardFormatAvailable(CF_UNICODETEXT))
            {
                var b = Bytes(CF_UNICODETEXT, maxBytes + 2);      // the closing null does not count
                if (b == null) return null;
                string s = Encoding.Unicode.GetString(b, 0, b.Length & ~1);
                int end = s.IndexOf('\0');
                return ClipData.OfText(end < 0 ? s : s.Substring(0, end));
            }
            // A PNG keeps transparency, which the bitmap loses
            var png = Bytes(RegisterClipboardFormat("PNG"), maxBytes);
            if (png != null && png.Length > 24 && png[0] == 0x89 && png[1] == 'P') return ClipData.OfPicture(png);
            var dib = Bytes(CF_DIB, maxBitmapBytes);
            return dib == null || dib.Length < 40 ? null : new ClipData { Kind = ClipKind.Picture, Dib = dib };
        }

        public bool Write(ClipData data)
        {
            // Made before the clipboard is emptied, so a failure leaves it as it was
            byte[] dib = data.Kind == ClipKind.Picture ? DibImage.FromPng(data.Png) : null;
            if (!EmptyClipboard()) return false;
            if (data.Kind == ClipKind.Text) return Set(CF_UNICODETEXT, Encoding.Unicode.GetBytes(data.Text + "\0"));
            if (data.Kind == ClipKind.Files) return Set(CF_HDROP, DibImage.DropList(data.Files));
            Set(RegisterClipboardFormat("PNG"), data.Png);
            return Set(CF_DIB, dib);
        }

        static bool Set(uint format, byte[] bytes)
        {
            IntPtr h = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)(uint)bytes.Length);
            if (h == IntPtr.Zero) return false;
            IntPtr p = GlobalLock(h);
            if (p != IntPtr.Zero)
            {
                Marshal.Copy(bytes, 0, p, bytes.Length);
                GlobalUnlock(h);
                if (SetClipboardData(format, h) != IntPtr.Zero) return true;      // Windows owns the memory now
            }
            GlobalFree(h);
            return false;
        }
    }
}
