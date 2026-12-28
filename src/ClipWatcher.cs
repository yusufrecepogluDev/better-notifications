using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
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
        /// <summary>Files, else text, else a picture (PNG or BMP); null for anything else or anything above the limits. Needs the clipboard open.</summary>
        ClipData Read(long maxBytes, long maxBitmapBytes);
        /// <summary>Replaces the contents, making the window the owner. Needs the clipboard open.</summary>
        bool Write(ClipData data);
    }

    /// <summary>
    /// Feeds a ClipHistory with what gets copied, while On. It starts off, and what was on the clipboard before is not taken.
    /// Belongs to the thread that made it, which needs a message loop. All talk with the clipboard happens on a thread of its own,
    /// so a program that is slow to hand over its data holds up nothing but that thread.
    /// </summary>
    sealed class ClipWatcher : IDisposable
    {
        public const string Excluded = "ExcludeClipboardContentFromMonitorProcessing", History = "CanIncludeInClipboardHistory", ViewerIgnore = "Clipboard Viewer Ignore";
        /// <summary>What keeps a copy out of clipboard histories and off other computers, each with a DWORD of 0.</summary>
        internal static readonly string[] SecretMarks = { Excluded, History, ViewerIgnore, "CanUploadToCloudClipboard" };
        internal const int WM_CLIPBOARDUPDATE = 0x031D;
        static readonly int[] Waits = { 20, 50, 100, 200, 400 };

        /// <summary>A message-only window that runs what is posted to it, on the thread that opened it.</summary>
        sealed class Port : NativeWindow
        {
            const int WM_RUN = 0x8000 + 1;

            [DllImport("user32.dll")]
            static extern bool PostMessage(IntPtr window, int msg, IntPtr w, IntPtr l);

            readonly Queue<Action> queue = new Queue<Action>();
            IntPtr window;
            bool shut;
            public Action Updated;
            public IntPtr Window { get { lock (queue) return window; } }

            public void Open()
            {
                CreateHandle(new CreateParams { Caption = "Better Notifications clipboard", Parent = new IntPtr(-3) });
                lock (queue)
                {
                    window = Handle;
                    for (int i = 0; i < queue.Count; i++) PostMessage(window, WM_RUN, IntPtr.Zero, IntPtr.Zero);
                }
            }

            public void Post(Action a)
            {
                lock (queue)
                {
                    if (shut) return;
                    queue.Enqueue(a);
                    if (window != IntPtr.Zero) PostMessage(window, WM_RUN, IntPtr.Zero, IntPtr.Zero);
                }
            }

            /// <summary>Lets go of everything waiting, then takes one last action.</summary>
            public void Shut(Action last = null)
            {
                lock (queue)
                {
                    queue.Clear();
                    if (last != null) Post(last);
                    shut = true;
                }
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WM_CLIPBOARDUPDATE && Updated != null) Guard(Updated);
                else if (m.Msg == WM_RUN)
                {
                    Action a = null;
                    lock (queue) if (queue.Count > 0) a = queue.Dequeue();
                    if (a != null) Guard(a);
                }
                else base.WndProc(ref m);
            }
        }

        /// <summary>From one switching on to the switching off.</summary>
        sealed class Session
        {
            public readonly Port Ui = new Port(), Clip = new Port();
            public Thread Thread;
            public volatile bool Over;
            public bool ReadWaiting;       // clipboard thread only, like Reading
            public int Reading;
        }

        readonly ClipHistory history;
        readonly IClipboard clip;
        readonly Action<int, Action> later;
        Session session;
        volatile int writing;       // a newer Put makes the older ones give up

        /// <param name="later">runs an action after so many milliseconds, on the clipboard thread</param>
        public ClipWatcher(ClipHistory history, IClipboard clip = null, Action<int, Action> later = null)
        {
            this.history = history;
            this.clip = clip ?? new WinClipboard();
            this.later = later ?? Later;
        }

        public bool On
        {
            get { return session != null; }
            set
            {
                if (value == On) return;
                if (value) Start();
                else Stop();
            }
        }

        public void Dispose() { On = false; }

        internal Thread ClipThread { get { return session == null ? null : session.Thread; } }
        internal IntPtr Window { get { return session == null ? IntPtr.Zero : session.Clip.Window; } }
        internal void OnClipThread(Action a) { if (session != null) session.Clip.Post(a); }
        /// <summary>For the tests: an action that comes back once everything posted before it has run.</summary>
        internal void Echo(Action back) { var s = session; s.Clip.Post(() => s.Ui.Post(back)); }

        void Start()
        {
            var s = new Session();
            s.Ui.Open();
            s.Clip.Updated = () =>
            {
                // Several in a row, say while a picture was being converted, need one reading: of what is there now
                if (s.ReadWaiting) return;
                s.ReadWaiting = true;
                s.Clip.Post(() => { s.ReadWaiting = false; ReadClipboard(s, ++s.Reading, 0); });
            };
            s.Thread = new Thread(() =>
            {
                try
                {
                    s.Clip.Open();
                    if (clip.Listen(s.Clip.Window)) Application.Run();
                    else
                    {
                        Log.Write("The clipboard could not be watched");
                        s.Ui.Post(() => { if (session == s) Stop(); });
                    }
                }
                catch (Exception ex) { Log.Write("The clipboard thread ended: " + ex.GetType().Name); }
            });
            s.Thread.IsBackground = true;
            s.Thread.SetApartmentState(ApartmentState.STA);
            session = s;
            s.Thread.Start();
        }

        /// <summary>Does not wait for the clipboard thread: it may be in the middle of a slow read.</summary>
        void Stop()
        {
            var s = session;
            session = null;
            s.Over = true;
            writing++;
            s.Ui.Shut();
            s.Ui.DestroyHandle();
            s.Clip.Shut(() =>
            {
                clip.Unlisten(s.Clip.Window);
                s.Clip.DestroyHandle();
                Application.ExitThread();
            });
        }

        static void Guard(Action a)
        {
            try { a(); }
            catch (Exception ex) { Log.Write("Clipboard: " + ex.GetType().Name); }      // the type only: a message could quote what was copied
        }

        // Clipboard thread from here
        void ReadClipboard(Session s, int attempt, int tried)
        {
            if (attempt != s.Reading || s.Over || clip.Owner == s.Clip.Window) return;      // our own: something was put back
            if (!clip.TryOpen(s.Clip.Window))
            {
                if (tried < Waits.Length) later(Waits[tried], () => Guard(() => ReadClipboard(s, attempt, tried + 1)));
                return;
            }
            ClipData data = null;
            long max = history.MaxItemBytes, maxBitmap = max * 5;      // 40 MB: a 4K screen fits
            try
            {
                // Marked as secret: not even looked at. The clipboard is open, so it cannot change between these questions and the reading.
                if (!clip.Has(Excluded) && !clip.Has(ViewerIgnore) && !(clip.Has(History) && (clip.Number(History) ?? 0) == 0))
                    data = clip.Read(max, maxBitmap);
            }
            finally { clip.Close(); }
            if (data == null || s.Over) return;
            var time = DateTime.UtcNow;
            if (data.Kind == ClipKind.Picture)
            {
                // One at a time, here, and with the clipboard closed again
                if (data.Bmp != null)
                {
                    bool big = data.Bmp.Length > 8 << 20;
                    data = ClipData.OfPicture(DibImage.ToPng(data.Bmp));
                    if (big) GC.Collect();      // tens of megabytes that would otherwise stay with an app that is mostly idle
                }
                if (!DibImage.IsPng(data.Png, maxBitmap)) return;
            }
            s.Ui.Post(() => { if (!s.Over) history.Add(data, time); });
        }

        /// <summary>Puts an entry back on the clipboard, waiting a little if another program has it. Works only while On.</summary>
        /// <param name="result">called once, on this thread; never if a newer Put or switching off came first</param>
        public void Put(ClipItem item, Action<bool> result = null)
        {
            var s = session;
            int attempt = ++writing;
            if (s == null) { if (result != null) result(false); return; }
            var data = item.Data;
            s.Clip.Post(() => Write(s, data, attempt, 0, ok => s.Ui.Post(() => { if (attempt == writing && result != null) result(ok); })));
        }

        void Write(Session s, ClipData data, int attempt, int tried, Action<bool> result)
        {
            if (attempt != writing || s.Over) return;
            if (!clip.TryOpen(s.Clip.Window))
            {
                if (tried < Waits.Length) later(Waits[tried], () => Guard(() => Write(s, data, attempt, tried + 1, result)));
                else result(false);
                return;
            }
            bool ok = false;
            try { ok = clip.Write(data); }
            catch (Exception ex) { Log.Write("The clipboard could not be written: " + ex.GetType().Name); }
            finally { clip.Close(); }
            if (ok) s.Reading++;      // a read still waiting for its turn would only find what was just put there
            result(ok);
        }

        /// <summary>Once, after so many milliseconds, on the calling thread.</summary>
        internal static void Later(int ms, Action a)
        {
            var t = new System.Windows.Forms.Timer { Interval = ms };
            t.Tick += (s, e) => { t.Dispose(); a(); };
            t.Start();
        }
    }

    /// <summary>Between the clipboard's bitmaps and PNG. No Windows clipboard calls in here.</summary>
    static class DibImage
    {
        /// <summary>A CF_DIB is a BMP file without its first 14 bytes: room for them is made before, so the pixels are copied once.</summary>
        public static void FillBmpHeader(byte[] file)
        {
            int header = BitConverter.ToInt32(file, 14), bits = BitConverter.ToInt16(file, 28), compression = BitConverter.ToInt32(file, 30), colours = BitConverter.ToInt32(file, 46);
            if (colours == 0 && bits <= 8) colours = 1 << bits;
            int pixels = header + colours * 4 + (header == 40 && compression == 3 ? 12 : 0);      // 3: BI_BITFIELDS, the three masks follow the header
            file[0] = (byte)'B'; file[1] = (byte)'M';
            BitConverter.GetBytes(file.Length).CopyTo(file, 2);
            BitConverter.GetBytes(14 + pixels).CopyTo(file, 10);
        }

        public static byte[] Bmp(byte[] dib)
        {
            var file = new byte[14 + dib.Length];
            dib.CopyTo(file, 14);
            FillBmpHeader(file);
            return file;
        }

        public static byte[] ToPng(byte[] bmp)
        {
            using (var source = new MemoryStream(bmp))
            using (var image = Image.FromStream(source))
            using (var target = new MemoryStream())
            {
                image.Save(target, ImageFormat.Png);
                return target.ToArray();
            }
        }

        static bool Small(long w, long h, long max) { return w > 0 && h > 0 && w <= max / 4 && h <= max / 4 / w; }

        /// <summary>From the first 40 bytes of a CF_DIB: would the picture, at 32 bits, stay within max? Asked before it is copied.</summary>
        public static bool DibFits(byte[] header, long max)
        {
            return header != null && header.Length >= 40 && BitConverter.ToInt32(header, 0) >= 40 && Small(BitConverter.ToInt32(header, 4), Math.Abs((long)BitConverter.ToInt32(header, 8)), max);
        }

        static readonly byte[] PngStart = { 0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R' };

        /// <summary>The signature, the header chunk and a size within max, from the first 24 bytes or more.</summary>
        public static bool IsPng(byte[] b, long max)
        {
            if (b == null || b.Length < 24) return false;
            for (int i = 0; i < PngStart.Length; i++) if (b[i] != PngStart[i]) return false;
            return Small((uint)(b[16] << 24 | b[17] << 16 | b[18] << 8 | b[19]), (uint)(b[20] << 24 | b[21] << 16 | b[22] << 8 | b[23]), max);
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
        static byte[] Bytes(uint format, long max, int take = int.MaxValue, int room = 0)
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
                var b = new byte[room + Math.Min((int)size, take)];
                Marshal.Copy(p, b, room, b.Length - room);
                return b;
            }
            finally { GlobalUnlock(h); }
        }

        /// <summary>The size is asked from the first bytes, before the whole is copied.</summary>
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
            uint format = RegisterClipboardFormat("PNG");
            if (DibImage.IsPng(Bytes(format, maxBytes, 24), maxBitmapBytes))
            {
                var png = Bytes(format, maxBytes);
                if (png != null) return ClipData.OfPicture(png);
            }
            if (!DibImage.DibFits(Bytes(CF_DIB, long.MaxValue, 40), maxBitmapBytes)) return null;
            var bmp = Bytes(CF_DIB, maxBitmapBytes + (1 << 16), int.MaxValue, 14);      // the header and masks come on top of the pixels
            if (bmp == null) return null;
            DibImage.FillBmpHeader(bmp);
            return new ClipData { Kind = ClipKind.Picture, Bmp = bmp };
        }

        public bool Write(ClipData data)
        {
            var formats = new List<KeyValuePair<uint, byte[]>>();
            // First: should one of them fail, the text is not put there at all
            if (data.Secret) foreach (var mark in ClipWatcher.SecretMarks) formats.Add(new KeyValuePair<uint, byte[]>(RegisterClipboardFormat(mark), new byte[4]));
            if (data.Kind == ClipKind.Text) formats.Add(new KeyValuePair<uint, byte[]>(CF_UNICODETEXT, Encoding.Unicode.GetBytes(data.Text + "\0")));
            else if (data.Kind == ClipKind.Files) formats.Add(new KeyValuePair<uint, byte[]>(CF_HDROP, DibImage.DropList(data.Files)));
            else
            {
                formats.Add(new KeyValuePair<uint, byte[]>(RegisterClipboardFormat("PNG"), data.Png));
                formats.Add(new KeyValuePair<uint, byte[]>(CF_DIB, DibImage.FromPng(data.Png)));
            }
            // All the memory is made ready before the clipboard is emptied, so that running short leaves it as it was
            var handles = formats.Select(f => Global(f.Value)).ToArray();
            bool ok = handles.All(h => h != IntPtr.Zero) && EmptyClipboard();
            for (int i = 0; i < handles.Length; i++)
            {
                if (ok && formats[i].Key != 0 && SetClipboardData(formats[i].Key, handles[i]) != IntPtr.Zero) continue;      // Windows owns the memory now
                ok = false;
                if (handles[i] != IntPtr.Zero) GlobalFree(handles[i]);
            }
            return ok;
        }

        static IntPtr Global(byte[] bytes)
        {
            IntPtr h = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)(uint)bytes.Length);
            if (h == IntPtr.Zero) return h;
            IntPtr p = GlobalLock(h);
            if (p == IntPtr.Zero) { GlobalFree(h); return IntPtr.Zero; }
            Marshal.Copy(bytes, 0, p, bytes.Length);
            GlobalUnlock(h);
            return h;
        }
    }
}
