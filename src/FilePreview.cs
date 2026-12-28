using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace BetterNotifications
{
    /// <summary>
    /// Jobs one after the other, away from the UI thread and below its priority. The thread is there only while there is work.
    /// A job that hangs (a network folder that is away) cannot be stopped, but it can be left behind: Abandon.
    /// </summary>
    sealed class Lane
    {
        sealed class Crew { public readonly Queue<Action<Func<bool>>> Jobs = new Queue<Action<Func<bool>>>(); public bool Running; public volatile bool Lost; public long Since; }

        /// <summary>So many threads may hang at the same time in the whole app; after that nothing new is begun.</summary>
        const int MostLost = 4;
        static readonly object gate = new object();
        internal static Func<long> Uptime = Recent.Ticks;
        static int lost;
        readonly Action<Action> start;
        Crew crew = new Crew();

        /// <param name="start">runs the work somewhere; for tests</param>
        public Lane(Action<Action> start = null)
        {
            this.start = start ?? (a =>
            {
                var t = new Thread(() => a()) { IsBackground = true, Priority = ThreadPriority.BelowNormal };
                t.SetApartmentState(ApartmentState.STA);       // the shell wants that
                t.Start();
            });
        }

        /// <param name="job">gets a question to ask before it changes anything: is anybody still waiting for it?</param>
        /// <returns>false: too much hangs already, it will not run</returns>
        public bool Run(Action<Func<bool>> job)
        {
            Crew c;
            lock (gate)
            {
                c = crew;
                if (!c.Running && lost >= MostLost) return false;
                c.Jobs.Enqueue(job);
                if (c.Running) return true;
                c.Running = true;
                c.Since = Uptime();
            }
            start(() => Work(c));
            return true;
        }

        static void Work(Crew c)
        {
            while (true)
            {
                Action<Func<bool>> job;
                lock (gate)
                {
                    if (c.Lost) lost--;
                    if (c.Lost || c.Jobs.Count == 0) { c.Running = false; return; }
                    job = c.Jobs.Dequeue();
                    c.Since = Uptime();
                }
                try { job(() => !c.Lost); }
                catch (Exception ex) { Log.Write("A job for the island's pictures failed: " + ex.GetType().Name); }      // the type only: a message names the file
            }
        }

        /// <summary>How long the job under way has been running, in ms.</summary>
        public long Busy { get { lock (gate) return crew.Running ? Uptime() - crew.Since : 0; } }

        /// <summary>Nobody waits any more for what is under way or in the queue.</summary>
        public void Abandon()
        {
            lock (gate)
            {
                if (!crew.Running) return;
                crew.Lost = true;
                crew.Jobs.Clear();
                lost++;
                crew = new Crew();
            }
        }
    }

    /// <summary>
    /// Reads pictures small, with the decoders of Windows (WIC, by hand: WPF would cost the tray many megabytes). The size is
    /// asked first, and what is too large is never decoded; the pixels are scaled while they are read. Not on the UI thread.
    /// </summary>
    static class PictureReader
    {
        public const long MostPixels = 150L * 1000 * 1000, MostBytes = 512L << 20;
        public const int MostSide = 60000;

        /// <summary>Only in the cloud: reading it would download it. Offline, recall on open, recall on data access.</summary>
        public static bool InCloud(FileAttributes a) { return ((int)a & (0x1000 | 0x40000 | 0x400000)) != 0; }

        public static bool SizeAllowed(long w, long h) { return w > 0 && h > 0 && w <= MostSide && h <= MostSide && w * h <= MostPixels; }

        /// <param name="cover">fills w x h and cuts off what is over; else it fits into it and is never made larger</param>
        /// <param name="full">as the picture is seen, that is, turned by its EXIF mark; empty if it could not even be asked</param>
        /// <returns>null: too large, broken, or nothing Windows can decode</returns>
        public static Bitmap Load(string path, int w, int h, bool cover, out Size full)
        {
            full = Size.Empty;
            var held = new List<object>();
            Bitmap bmp = null;
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists || InCloud(info.Attributes) || info.Length > MostBytes || info.Length == 0) return null;
                var factory = (IWICImagingFactory)Hold(held, Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("cacaf262-9370-4615-a13b-9f5539da4c0a"))));
                IWICBitmapDecoder decoder;
                if (factory.CreateDecoderFromFilename(path, IntPtr.Zero, 0x80000000, 0, out decoder) < 0) return null;
                Hold(held, decoder);
                IWICBitmapFrameDecode frame;
                if (decoder.GetFrame(0, out frame) < 0) return null;
                Hold(held, frame);
                uint fw, fh;
                if (frame.GetSize(out fw, out fh) < 0) return null;
                full = new Size((int)Math.Min(int.MaxValue, fw), (int)Math.Min(int.MaxValue, fh));
                if (!SizeAllowed(fw, fh)) return null;
                int turn = Orientation(frame, held);
                bool side = turn >= 5;
                full = side ? new Size((int)fh, (int)fw) : new Size((int)fw, (int)fh);
                int tw = side ? h : w, th = side ? w : h;      // the room, as the file lies
                double scale = cover ? Math.Max((double)tw / fw, (double)th / fh) : Math.Min(1, Math.Min((double)tw / fw, (double)th / fh));
                // the cap is for a picture that is a mere line: covering the room would make it endless
                uint sw = (uint)Math.Max(1, Math.Min(4096, Math.Round(fw * scale))), sh = (uint)Math.Max(1, Math.Min(4096, Math.Round(fh * scale)));

                Guid kind, jpeg = new Guid("19e4a5aa-5662-4fc5-a0c0-1758028e1057");
                bool early = decoder.GetContainerFormat(out kind) >= 0 && kind == jpeg;      // a JPEG can be decoded small to begin with; the others may have a palette, which cannot be scaled
                IWICBitmapSource from = (IWICBitmapSource)frame;
                if (early) from = Scaled(factory, from, sw, sh, held);
                from = Converted(factory, from, held);
                if (!early) from = Scaled(factory, from, sw, sh, held);
                if (from == null) return null;

                bmp = new Bitmap((int)sw, (int)sh, PixelFormat.Format32bppPArgb);
                var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.WriteOnly, bmp.PixelFormat);
                int hr;
                try { hr = from.CopyPixels(IntPtr.Zero, (uint)data.Stride, (uint)(data.Stride * bmp.Height), data.Scan0); }
                finally { bmp.UnlockBits(data); }
                if (hr < 0) { bmp.Dispose(); return null; }
                if (turn > 1) bmp.RotateFlip(Turn(turn));
                if (cover && (bmp.Width != w || bmp.Height != h))
                {
                    var cut = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
                    using (var g = Graphics.FromImage(cut)) g.DrawImage(bmp, new Rectangle((w - bmp.Width) / 2, (h - bmp.Height) / 2, bmp.Width, bmp.Height));
                    bmp.Dispose();
                    bmp = cut;
                }
                return bmp;
            }
            catch (Exception) { if (bmp != null) bmp.Dispose(); return null; }      // whatever a broken file does to a decoder
            finally { for (int i = held.Count - 1; i >= 0; i--) Marshal.ReleaseComObject(held[i]); }      // at once: the file is not to stay open
        }

        static object Hold(List<object> held, object o) { held.Add(o); return o; }

        static IWICBitmapSource Scaled(IWICImagingFactory f, IWICBitmapSource from, uint w, uint h, List<object> held)
        {
            IWICBitmapScaler s;
            if (from == null || f.CreateBitmapScaler(out s) < 0) return null;
            Hold(held, s);
            return s.Initialize(from, w, h, 3) < 0 ? null : (IWICBitmapSource)s;      // 3: Fant, the mean of the pixels
        }

        static IWICBitmapSource Converted(IWICImagingFactory f, IWICBitmapSource from, List<object> held)
        {
            IWICFormatConverter c;
            if (from == null || f.CreateFormatConverter(out c) < 0) return null;
            Hold(held, c);
            var argb = new Guid("6fddc324-4e03-4bfe-b185-3d77768dc910");
            return c.Initialize(from, ref argb, 0, IntPtr.Zero, 0, 0) < 0 ? null : (IWICBitmapSource)c;
        }

        /// <summary>1 to 8, as EXIF counts.</summary>
        static int Orientation(IWICBitmapFrameDecode frame, List<object> held)
        {
            IWICMetadataQueryReader q;
            if (frame.GetMetadataQueryReader(out q) < 0 || q == null) return 1;
            Hold(held, q);
            foreach (var at in new[] { "/app1/ifd/{ushort=274}", "/ifd/{ushort=274}" })      // JPEG, TIFF
            {
                var v = new PropVariant();
                if (q.GetMetadataByName(at, ref v) < 0) continue;
                int n = v.Type == 18 ? v.Value : 0;      // VT_UI2
                PropVariantClear(ref v);
                if (n >= 1 && n <= 8) return n;
            }
            return 1;
        }

        static RotateFlipType Turn(int n)
        {
            return n == 2 ? RotateFlipType.RotateNoneFlipX : n == 3 ? RotateFlipType.Rotate180FlipNone : n == 4 ? RotateFlipType.Rotate180FlipX : n == 5 ? RotateFlipType.Rotate90FlipX
                : n == 6 ? RotateFlipType.Rotate90FlipNone : n == 7 ? RotateFlipType.Rotate270FlipX : RotateFlipType.Rotate270FlipNone;
        }

        [StructLayout(LayoutKind.Explicit, Size = 24)]
        struct PropVariant { [FieldOffset(0)] public ushort Type; [FieldOffset(8)] public ushort Value; }
        [DllImport("ole32.dll")] static extern int PropVariantClear(ref PropVariant v);

        // Only what is used has its real shape; the others hold the places before it
        [ComImport, Guid("ec5ec8a9-c395-4314-9c77-54d7a935ff70"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IWICImagingFactory
        {
            [PreserveSig] int CreateDecoderFromFilename([MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr vendor, uint access, int metadata, out IWICBitmapDecoder decoder);
            void CreateDecoderFromStream_(); void CreateDecoderFromFileHandle_(); void CreateComponentInfo_(); void CreateDecoder_(); void CreateEncoder_(); void CreatePalette_();
            [PreserveSig] int CreateFormatConverter(out IWICFormatConverter converter);
            [PreserveSig] int CreateBitmapScaler(out IWICBitmapScaler scaler);
        }

        [ComImport, Guid("9edde9e7-8dee-47ea-99df-e6faf2ed44bf"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IWICBitmapDecoder
        {
            void QueryCapability_(); void Initialize_();
            [PreserveSig] int GetContainerFormat(out Guid format);
            void GetDecoderInfo_(); void CopyPalette_(); void GetMetadataQueryReader_(); void GetPreview_(); void GetColorContexts_(); void GetThumbnail_(); void GetFrameCount_();
            [PreserveSig] int GetFrame(uint index, out IWICBitmapFrameDecode frame);
        }

        [ComImport, Guid("00000120-a8f2-4877-ba0a-fd2b6645fb94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IWICBitmapSource
        {
            [PreserveSig] int GetSize(out uint w, out uint h);
            void GetPixelFormat_(); void GetResolution_(); void CopyPalette_();
            [PreserveSig] int CopyPixels(IntPtr all, uint stride, uint size, IntPtr to);
        }

        [ComImport, Guid("3b16811b-6a43-4ec9-a813-3d930c13b940"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IWICBitmapFrameDecode
        {
            [PreserveSig] int GetSize(out uint w, out uint h);
            void GetPixelFormat_(); void GetResolution_(); void CopyPalette_(); void CopyPixels_();
            [PreserveSig] int GetMetadataQueryReader(out IWICMetadataQueryReader reader);
        }

        [ComImport, Guid("00000301-a8f2-4877-ba0a-fd2b6645fb94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IWICFormatConverter
        {
            void GetSize_(); void GetPixelFormat_(); void GetResolution_(); void CopyPalette_(); void CopyPixels_();
            [PreserveSig] int Initialize(IWICBitmapSource from, ref Guid format, int dither, IntPtr palette, double alpha, int paletteKind);
        }

        [ComImport, Guid("00000302-a8f2-4877-ba0a-fd2b6645fb94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IWICBitmapScaler
        {
            void GetSize_(); void GetPixelFormat_(); void GetResolution_(); void CopyPalette_(); void CopyPixels_();
            [PreserveSig] int Initialize(IWICBitmapSource from, uint w, uint h, int mode);
        }

        [ComImport, Guid("30989668-e1c9-4597-b395-458eedb808df"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IWICMetadataQueryReader
        {
            void GetContainerFormat_(); void GetLocation_();
            [PreserveSig] int GetMetadataByName([MarshalAs(UnmanagedType.LPWStr)] string name, ref PropVariant value);
        }
    }

    enum PreviewKind { Loading, Picture, Text, Nothing, Cloud, Missing, Slow }

    /// <summary>What a look into a file found.</summary>
    sealed class PreviewResult
    {
        public PreviewKind Kind;
        public Bitmap Picture;
        public Size Full;               // of a picture file, in its own pixels; empty for a thumbnail
        public string[] Lines;          // of a text, wrapped
        public bool More;               // the text goes on
        public bool Known;              // size and date are
        public long Bytes;
        public DateTime Date;
    }

    /// <summary>Looks into a file without changing, starting or downloading anything. Not on the UI thread.</summary>
    static class PreviewReader
    {
        public const int MostLines = 200, MostText = 64 * 1024;
        const int LongestLine = 2000;
        static readonly HashSet<string> Pictures = Set("jpg jpeg jpe jfif png bmp dib gif tif tiff webp ico heic heif avif jxr");
        // text by its name: also taken if it is in the old code page of this PC
        static readonly HashSet<string> Texts = Set("txt text log md markdown csv tsv ini cfg conf json xml yml yaml toml html htm css js cs c h cpp hpp java py ps1 bat cmd sh sql srt vtt reg inf nfo tex lrc");
        // readable, but not meant for reading
        static readonly HashSet<string> NotTexts = Set("pdf rtf ai eps ps");
        static HashSet<string> Set(string s) { return new HashSet<string>(s.Split(' '), StringComparer.OrdinalIgnoreCase); }

        /// <param name="w">the room for a picture, in pixels</param>
        /// <param name="columns">letters in a line of text</param>
        public static PreviewResult Read(string path, int w, int h, int columns)
        {
            var r = new PreviewResult { Kind = PreviewKind.Nothing };
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists) { r.Kind = PreviewKind.Missing; return r; }      // a folder too: it has no preview
                r.Known = true; r.Bytes = info.Length; r.Date = info.LastWriteTime;
                if (PictureReader.InCloud(info.Attributes)) { r.Kind = PreviewKind.Cloud; return r; }
                string end = info.Extension.TrimStart('.');
                if (Pictures.Contains(end)) r.Picture = PictureReader.Load(path, w, h, false, out r.Full);
                else if (!NotTexts.Contains(end))
                {
                    bool more;
                    string text = Text(path, Texts.Contains(end), out more);
                    if (text != null) { r.Lines = Lines(text, columns, ref more); r.More = more; r.Kind = PreviewKind.Text; return r; }
                }
                if (r.Picture == null && !(Pictures.Contains(end) && TooLarge(r))) r.Picture = Thumbnail(path, w, h);
                if (r.Picture != null) r.Kind = PreviewKind.Picture;
            }
            catch (FileNotFoundException) { r.Kind = PreviewKind.Missing; }
            catch (DirectoryNotFoundException) { r.Kind = PreviewKind.Missing; }
            catch (Exception ex) { Log.Write("No preview of a file: " + ex.GetType().Name); }       // locked, no right to read it
            return r;
        }

        /// <summary>Then the shell is not asked either: it would have to decode it as well.</summary>
        static bool TooLarge(PreviewResult r) { return r.Bytes > PictureReader.MostBytes || !r.Full.IsEmpty && !PictureReader.SizeAllowed(r.Full.Width, r.Full.Height); }

        /// <returns>null: it is not text</returns>
        static string Text(string path, bool byName, out bool more)
        {
            byte[] b;
            using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096))
            {
                b = new byte[MostText + 1];
                int n = 0, got;
                while (n < b.Length && (got = f.Read(b, n, b.Length - n)) > 0) n += got;
                more = n > MostText;
                Array.Resize(ref b, Math.Min(n, MostText));
            }
            return Decode(b, more, byName);
        }

        /// <summary>By its mark, else UTF-16 by where its zeros are, else strict UTF-8, else (only for a file that is text by its name) the code page of this PC.</summary>
        /// <param name="cut">the bytes end anywhere, perhaps inside a letter</param>
        internal static string Decode(byte[] b, bool cut, bool byName)
        {
            if (b.Length >= 4 && b[0] == 0xFF && b[1] == 0xFE && b[2] == 0 && b[3] == 0) return Encoding.UTF32.GetString(b, 4, (b.Length - 4) / 4 * 4);
            if (b.Length >= 2 && b[0] == 0xFF && b[1] == 0xFE) return Encoding.Unicode.GetString(b, 2, (b.Length - 2) / 2 * 2);
            if (b.Length >= 2 && b[0] == 0xFE && b[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(b, 2, (b.Length - 2) / 2 * 2);
            int zeros = 0, odd = 0, control = 0, look = Math.Min(b.Length, 4096);
            for (int i = 0; i < look; i++)
            {
                if (b[i] == 0) { zeros++; odd += i & 1; }
                else if (b[i] < 32 && b[i] != 9 && b[i] != 10 && b[i] != 13 && b[i] != 12 && b[i] != 27) control++;
            }
            if (control * 50 > look) return null;
            if (zeros > 0)
            {
                if (zeros * 10 < look * 4 || control > 0) return null;
                if (odd * 20 > zeros * 19) return Encoding.Unicode.GetString(b, 0, b.Length / 2 * 2);
                return odd * 20 < zeros ? Encoding.BigEndianUnicode.GetString(b, 0, b.Length / 2 * 2) : null;
            }
            int from = b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF ? 3 : 0, to = b.Length;
            if (cut)
            {
                int start = to - 1;
                while (start > from && start > to - 4 && (b[start] & 0xC0) == 0x80) start--;
                if (start >= from && b[start] >= 0xC0) to = start;      // a letter that may be cut in two
            }
            try { return new UTF8Encoding(false, true).GetString(b, from, to - from); }
            catch (DecoderFallbackException) { return byName ? Encoding.Default.GetString(b) : null; }
        }

        /// <summary>The first lines, wrapped, with nothing in them that would not draw or would turn the writing around.</summary>
        internal static string[] Lines(string text, int columns, ref bool more)
        {
            var made = new List<string>();
            int at = 0, count = 0;
            while (at < text.Length)
            {
                if (count++ == MostLines) { more = true; break; }
                int end = text.IndexOfAny(new[] { '\r', '\n' }, at);
                if (end < 0) end = text.Length;
                Wrap(Clean(text.Substring(at, Math.Min(end - at, LongestLine))) + (end - at > LongestLine ? "\u2026" : ""), columns, made);
                at = end + (end + 1 < text.Length && text[end] == '\r' && text[end + 1] == '\n' ? 2 : 1);
            }
            return made.ToArray();
        }

        static string Clean(string s)
        {
            var sb = new StringBuilder(s.Length);
            foreach (char c in s)
            {
                if (c == '\t') sb.Append(' ', 4 - sb.Length % 4);
                else if (c < 32 || c == 127 || c >= '\u202A' && c <= '\u202E' || c >= '\u2066' && c <= '\u2069' || c == '\uFEFF') continue;
                else sb.Append(c);
            }
            return sb.ToString().TrimEnd();
        }

        static void Wrap(string s, int columns, List<string> to)
        {
            while (true)
            {
                int n = 0, wide = 0, space = -1;
                while (n < s.Length)
                {
                    int one = Wide(s[n]) ? 2 : 1;
                    if (wide + one > columns) break;
                    wide += one;
                    if (s[n] == ' ') space = n;
                    n++;
                }
                if (n == s.Length) { to.Add(s); return; }
                if (s[n] == ' ') space = n;
                if (space > columns / 3 && s.Substring(0, space).Trim().Length > 0) { to.Add(s.Substring(0, space)); s = s.Substring(space + 1); continue; }
                if (n > 1 && char.IsLowSurrogate(s[n])) n--;
                to.Add(s.Substring(0, Math.Max(1, n)));
                s = s.Substring(Math.Max(1, n));
            }
        }

        /// <summary>Letters of Chinese, Japanese and Korean take the room of two.</summary>
        static bool Wide(char c) { return c >= '\u1100' && (c <= '\u115F' || c >= '\u2E80' && c <= '\uA4CF' || c >= '\uAC00' && c <= '\uD7A3' || c >= '\uF900' && c <= '\uFAFF' || c >= '\uFF00' && c <= '\uFF60'); }

        /// <summary>The picture Windows itself has or makes of a file (PDF, video, Office), never its mere icon.</summary>
        static Bitmap Thumbnail(string path, int w, int h)
        {
            var iid = typeof(IShellItemImageFactory).GUID;
            object o;
            if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out o) < 0) return null;
            IntPtr bits = IntPtr.Zero;
            try
            {
                const int ThumbnailOnly = 8;
                if (((IShellItemImageFactory)o).GetImage(new SIZE { W = w, H = h }, ThumbnailOnly, out bits) < 0 || bits == IntPtr.Zero) return null;
                using (var b = Image.FromHbitmap(bits)) return new Bitmap(b);
            }
            finally
            {
                if (bits != IntPtr.Zero) DeleteObject(bits);
                Marshal.ReleaseComObject(o);
            }
        }

        [StructLayout(LayoutKind.Sequential)] struct SIZE { public int W, H; }
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHCreateItemFromParsingName(string path, IntPtr context, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out object item);
        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItemImageFactory { [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr bitmap); }
    }

    /// <summary>The one file that is being looked at. UI thread only; the reading is done elsewhere, and not waited for longer than Patience.</summary>
    sealed class FilePreview
    {
        public const int Patience = 8000;
        readonly Action<Action> post;
        readonly Lane lane;
        readonly Func<string, int, int, int, PreviewResult> read;
        int asked;
        long since;
        internal Func<long> Uptime = Recent.Ticks;

        public PreviewResult Result { get; private set; }      // null: nothing is looked at
        /// <summary>The first line of a text that is seen.</summary>
        public int First;
        public event Action Changed;

        public FilePreview(Action<Action> post, Lane lane = null, Func<string, int, int, int, PreviewResult> read = null)
        {
            this.post = post; this.lane = lane ?? new Lane(); this.read = read ?? PreviewReader.Read;
        }

        public bool Loading { get { return Result != null && Result.Kind == PreviewKind.Loading; } }

        public void Open(string path, int w, int h, int columns)
        {
            Drop();
            int mine = asked;
            since = Uptime();
            Result = new PreviewResult { Kind = PreviewKind.Loading };
            bool runs = lane.Run(alive =>
            {
                var r = read(path, w, h, columns);
                if (!alive()) { Free(r); return; }
                post(() =>
                {
                    if (mine != asked) { Free(r); return; }      // the page was left, or another file is looked at
                    Result = r;
                    if (Changed != null) Changed();
                });
            });
            if (!runs) Result = new PreviewResult { Kind = PreviewKind.Slow };
        }

        /// <summary>Call now and then while Loading.</summary>
        public void Watch()
        {
            if (!Loading || Uptime() - since < Patience) return;
            asked++;
            lane.Abandon();
            Result = new PreviewResult { Kind = PreviewKind.Slow };
            if (Changed != null) Changed();
        }

        /// <summary>Lets go of everything that was read.</summary>
        public void Drop()
        {
            asked++;
            if (Loading) lane.Abandon();       // the next file does not wait for this one
            Free(Result);
            Result = null;
            First = 0;
        }

        static void Free(PreviewResult r) { if (r != null && r.Picture != null) { r.Picture.Dispose(); r.Picture = null; } }

        /// <summary>Made up, for the pictures and tests.</summary>
        internal void Set(PreviewResult r) { Drop(); Result = r; }
    }
}
