using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace BetterNotifications
{
    /// <summary>
    /// The last notifications that passed the user's filters, for the island's page. Kept in memory only: nothing of this is
    /// ever written to disk or to the log. UI thread only.
    /// </summary>
    sealed class Recent
    {
        public const int Most = 50;
        const int Side = 64;        // a row's picture is 30 units, this is enough for 200 %
        const long Twice = 3000;    // Windows sometimes publishes the same notification twice

        public static readonly Recent Shared = new Recent();

        public sealed class Entry
        {
            public Toast Toast;
            public Bitmap Picture;          // small; rows of the same person share it
            public bool NameHidden;         // the island could not be hidden from capture when it came
            public long At;                 // of Clock
            internal long Number;
        }

        /// <summary>Newest first.</summary>
        public readonly List<Entry> Rows = new List<Entry>();
        public event Action Changed;
        /// <summary>Does what a click on the card does. Set by the app.</summary>
        public Action<Toast> Open;
        /// <summary>Milliseconds that go on while the computer sleeps and that nobody can set.</summary>
        public Func<long> Clock = Ticks;
        /// <summary>The picture that is there right away, or null. The store disposes it.</summary>
        public Func<Toast, Bitmap> Pictures = Avatars.GetNow;

        bool on;
        long number, seen;

        /// <summary>Only while the page is switched on; off forgets everything.</summary>
        public bool On { get { return on; } set { on = value; if (!on) Clear(); } }

        /// <summary>Something newer than the last look at the page.</summary>
        public bool Unread { get { return Rows.Count > 0 && Rows[0].Number > seen; } }
        public void Look() { seen = number; }

        public void Add(Toast t, bool nameHidden)
        {
            if (!on || t.Skip || t.Ringing || t.FromWindow) return;      // a ringing call is not something to read later; a missed one is
            long now = Clock();
            var e = new Entry { Toast = t, NameHidden = nameHidden, At = now - (long)(Math.Max(0, t.AgeSeconds) * 1000), Number = ++number };
            var same = Rows.Find(x => x.Toast.CountKey == t.CountKey && x.Toast.Body == t.Body && x.Toast.Sender == t.Sender && Math.Abs(e.At - x.At) < Twice);
            if (!nameHidden && t.AppId.Length > 0)
            {
                var had = Rows.Find(x => x.Picture != null && x.Toast.CountKey == t.CountKey && x.Toast.ImageSrc == t.ImageSrc);
                if (had != null) e.Picture = had.Picture;
                else
                    try { using (var b = Pictures(t)) e.Picture = Small(b); }
                    catch (Exception) { }       // initials then
            }
            Rows.Insert(0, e);
            if (same != null) Drop(same);
            while (Rows.Count > Most) Drop(Rows[Rows.Count - 1]);
            Told();
        }

        /// <summary>The card's picture was downloaded. <paramref name="b"/> stays the caller's.</summary>
        public void Picture(Toast t, Bitmap b)
        {
            var mine = Rows.FindAll(x => !x.NameHidden && x.Toast.CountKey == t.CountKey);
            if (mine.Count == 0) return;
            var small = Small(b);
            foreach (var e in mine) { var old = e.Picture; e.Picture = small; Let(old); }
            Told();
        }

        public void Remove(Entry e)
        {
            if (!Rows.Contains(e)) return;
            Drop(e);
            Told();
        }

        public void Clear()
        {
            if (Rows.Count == 0) return;
            while (Rows.Count > 0) Drop(Rows[Rows.Count - 1]);
            Told();
        }

        void Drop(Entry e) { Rows.Remove(e); Let(e.Picture); e.Picture = null; }

        void Let(Bitmap b) { if (b != null && !Rows.Exists(x => ReferenceEquals(x.Picture, b))) b.Dispose(); }

        void Told() { if (Changed != null) Changed(); }

        static Bitmap Small(Bitmap from)
        {
            if (from == null) return null;
            var b = new Bitmap(Side, Side, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(b))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(from, new Rectangle(0, 0, Side, Side));
            }
            return b;
        }

        /// <summary>"now", "5 min", "3 h", "2 d".</summary>
        public string Age(Entry e)
        {
            long min = Math.Max(0, Clock() - e.At) / 60000;
            if (min < 1) return Lang.T("island.notifications.now");
            if (min < 60) return Lang.T("island.notifications.min", min);
            if (min < 1440) return Lang.T("island.notifications.hour", min / 60);
            return Lang.T("island.notifications.day", min / 1440);
        }

        public static long Ticks() { return (long)GetTickCount64(); }

        [DllImport("kernel32.dll")] static extern ulong GetTickCount64();
    }
}
