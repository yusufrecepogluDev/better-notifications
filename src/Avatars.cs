using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Net;
using System.Threading;

namespace BetterNotifications
{
    /// <summary>
    /// Loads the picture a notification refers to. Most apps point to a file on disk; WhatsApp Desktop gives a
    /// web address on its own picture server. Only that server is ever contacted, nothing else.
    /// </summary>
    static class Avatars
    {
        const int MaxBytes = 4 * 1024 * 1024, MaxCached = 24, Side = 160;
        static readonly Dictionary<string, Bitmap> cache = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, string> cachedFrom = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static readonly object gate = new object();

        static Avatars()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        }

        /// <summary>Returns a picture that is available right away (file or cache), otherwise null. Caller disposes.</summary>
        public static Bitmap GetNow(Toast t)
        {
            Bitmap b = null;
            string file = LocalPath(t);
            if (file != null) b = FromFile(file);
            if (b != null) { Remember(t, b); return b; }
            lock (gate)
            {
                Bitmap c;
                return cache.TryGetValue(t.CountKey, out c) ? (Bitmap)c.Clone() : null;
            }
        }

        /// <summary>True if we have no picture yet, or the person changed it.</summary>
        public static bool NeedsDownload(Toast t)
        {
            if (!IsAllowedUrl(t.ImageSrc)) return false;
            string from;
            lock (gate) return !cachedFrom.TryGetValue(t.CountKey, out from) || from != WithoutQuery(t.ImageSrc);
        }

        /// <summary>The part after ? is a signature that changes while the picture stays the same.</summary>
        static string WithoutQuery(string url) { int q = url.IndexOf('?'); return q < 0 ? url : url.Substring(0, q); }

        /// <summary>Downloads in the background and calls back on a worker thread. The callback owns the bitmap.</summary>
        public static void Download(Toast t, Action<Bitmap> done)
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    var b = Fetch(t.ImageSrc);
                    if (b == null) return;
                    Remember(t, b);
                    done(b);
                }
                catch (Exception ex)
                {
                    var web = ex as WebException;
                    Log.Write("Picture could not be downloaded: " + ex.GetType().Name + (web != null ? " " + web.Status : ""));
                    if (web != null && web.Response != null) web.Response.Dispose();       // or its connection stays taken
                }
            });
        }

        public static bool IsAllowedUrl(string src)
        {
            Uri u;
            return Uri.TryCreate(src, UriKind.Absolute, out u) && u.Scheme == "https" && u.IsDefaultPort
                && u.Host.EndsWith(".whatsapp.net", StringComparison.OrdinalIgnoreCase);
        }

        static Bitmap Fetch(string url)
        {
            var rq = (HttpWebRequest)WebRequest.Create(url);
            rq.Timeout = rq.ReadWriteTimeout = 5000;
            rq.AllowAutoRedirect = false;
            using (var rs = (HttpWebResponse)rq.GetResponse())
            {
                if (rs.StatusCode != HttpStatusCode.OK) return null;
                using (var s = rs.GetResponseStream()) return Decode(ReadAll(s));
            }
        }

        static void Remember(Toast t, Bitmap b)
        {
            string key = t.CountKey;
            lock (gate)
            {
                Bitmap old;
                if (cache.TryGetValue(key, out old)) old.Dispose();
                else if (cache.Count >= MaxCached)
                {
                    foreach (var c in cache.Values) c.Dispose();
                    cache.Clear();
                    cachedFrom.Clear();
                }
                cache[key] = (Bitmap)b.Clone();
                cachedFrom[key] = WithoutQuery(t.ImageSrc);
            }
        }

        static string LocalPath(Toast t)
        {
            string src = t.ImageSrc;
            try
            {
                if (src.Length > 2 && src[1] == ':') return src.Replace('/', '\\');
                Uri u;
                if (!Uri.TryCreate(src, UriKind.Absolute, out u)) return null;
                if (u.IsFile) return u.IsUnc ? null : u.LocalPath;
                if (u.Scheme != "ms-appdata") return null;
                // ms-appdata:///local/x.png lives in the sending app's own package folder
                string p = Uri.UnescapeDataString(u.AbsolutePath).TrimStart('/').Replace('/', '\\');
                int cut = p.IndexOf('\\'), bang = t.AppId.IndexOf('!');
                if (cut < 0 || bang < 0 || p.Contains("..")) return null;
                string folder = p.StartsWith("temp", StringComparison.OrdinalIgnoreCase) ? "TempState"
                    : p.StartsWith("roaming", StringComparison.OrdinalIgnoreCase) ? "RoamingState" : "LocalState";
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", t.AppId.Substring(0, bang), folder, p.Substring(cut + 1));
            }
            catch { return null; }
        }

        static Bitmap FromFile(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    return Decode(ReadAll(fs));
            }
            catch { return null; }
        }

        static byte[] ReadAll(Stream s)
        {
            using (var ms = new MemoryStream())
            {
                var buf = new byte[16384];
                int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0)
                {
                    ms.Write(buf, 0, n);
                    if (ms.Length > MaxBytes) throw new InvalidDataException("picture too large");
                }
                return ms.ToArray();
            }
        }

        static Bitmap Decode(byte[] bytes)
        {
            using (var ms = new MemoryStream(bytes))
            using (var img = Image.FromStream(ms))
            {
                int s = Math.Min(img.Width, img.Height), d = Math.Min(s, Side);
                var b = new Bitmap(d, d, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(b))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(img, new Rectangle(0, 0, d, d), new Rectangle((img.Width - s) / 2, (img.Height - s) / 2, s, s), GraphicsUnit.Pixel);
                }
                return b;
            }
        }

        // ------------------------------------------------------------------ drawing

        static readonly Color[] Tints =
        {
            Color.FromArgb(0x3F, 0x7C, 0x85), Color.FromArgb(0x8A, 0x5A, 0x44), Color.FromArgb(0x5B, 0x6E, 0x3F),
            Color.FromArgb(0x7A, 0x4E, 0x6B), Color.FromArgb(0x4A, 0x5F, 0x8C),
        };

        /// <summary>Round picture; if there is none, initials on a flat colour that stays the same per name.</summary>
        public static void Draw(Graphics g, RectangleF r, Bitmap img, string name)
        {
            var st = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (img != null)
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                using (var scaled = new Bitmap((int)Math.Ceiling(r.Width), (int)Math.Ceiling(r.Height), System.Drawing.Imaging.PixelFormat.Format32bppPArgb))
                {
                    using (var sg = Graphics.FromImage(scaled))
                    {
                        sg.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        sg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        sg.DrawImage(img, new Rectangle(0, 0, scaled.Width, scaled.Height));
                    }
                    // A texture brush gives a smooth edge; clipping to a circle does not
                    using (var tb = new TextureBrush(scaled)) { tb.TranslateTransform(r.X, r.Y); g.FillEllipse(tb, r); }
                }
            }
            else
            {
                using (var br = new SolidBrush(Tints[(int)((uint)Hash(name) % Tints.Length)])) g.FillEllipse(br, r);
                string ini = Initials(name);
                using (var f = new Font("Segoe UI Semibold", r.Height * 0.38f, FontStyle.Regular, GraphicsUnit.Pixel))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString(ini, f, Brushes.White, new RectangleF(r.X, r.Y + r.Height * 0.02f, r.Width, r.Height), sf);
            }
            g.Restore(st);
        }

        public static string Initials(string name)
        {
            string s = "";
            foreach (var p in (name ?? "").Split(new[] { ' ', '#', '-', '_' }, StringSplitOptions.RemoveEmptyEntries))
                if (char.IsLetterOrDigit(p[0]) && s.Length < 2) s += p.Substring(0, 1);
            return s.Length == 0 ? "?" : s.ToUpper(System.Globalization.CultureInfo.CurrentCulture);
        }

        static int Hash(string s)
        {
            unchecked { int h = 23; foreach (char c in s ?? "") h = h * 31 + c; return h; }
        }
    }
}
