using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace BetterNotifications
{
    enum ClipKind { Text, Picture, Files }

    /// <summary>What was copied. A picture is a PNG, except on the way in from the clipboard, where it may still be a bitmap (a BMP file).</summary>
    sealed class ClipData
    {
        public ClipKind Kind;
        public string Text;
        public byte[] Png, Bmp;
        public string[] Files;
        /// <summary>For writing: marked so that clipboard histories, Windows' and ours, leave it out.</summary>
        public bool Secret;

        public static ClipData OfText(string text) { return new ClipData { Kind = ClipKind.Text, Text = text }; }
        public static ClipData OfPicture(byte[] png) { return new ClipData { Kind = ClipKind.Picture, Png = png }; }
        public static ClipData OfFiles(params string[] files) { return new ClipData { Kind = ClipKind.Files, Files = files }; }
    }

    /// <summary>One entry. Only Pinned and Time change once it is made, and the arrays are never written to, so a copy of the list can be saved from another thread.</summary>
    sealed class ClipItem
    {
        public readonly ClipData Data;
        public bool Pinned { get; internal set; }
        public DateTime Time { get; internal set; }      // UTC, when it was last copied
        internal Guid Id = Guid.NewGuid();              // what a stored picture's file is named after
        public readonly long Bytes;
        /// <summary>Picture size in pixels, else 0.</summary>
        public readonly int Width, Height;
        /// <summary>One short line. Empty for a picture: the interface words that itself, with Width and Height.</summary>
        public readonly string Preview;

        public ClipKind Kind { get { return Data.Kind; } }

        internal ClipItem(ClipData data, DateTime time)
        {
            Data = data; Time = time;
            Bytes = SizeOf(data);
            if (data.Kind == ClipKind.Picture)
            {
                Width = BigEndian(data.Png, 16); Height = BigEndian(data.Png, 20);
                Preview = "";
            }
            else Preview = OneLine(data.Kind == ClipKind.Text ? data.Text : string.Join(", ", data.Files.Select(NameOf).ToArray()), ClipHistory.PreviewLength);
        }

        internal static long SizeOf(ClipData d)
        {
            if (d.Kind == ClipKind.Text) return d.Text.Length * 2L;
            if (d.Kind == ClipKind.Picture) return d.Png.Length;
            return d.Files.Sum(f => f.Length * 2L);
        }

        static int BigEndian(byte[] b, int at) { return b.Length < at + 4 ? 0 : b[at] << 24 | b[at + 1] << 16 | b[at + 2] << 8 | b[at + 3]; }

        /// <summary>The last part of a path; a drive keeps its letter.</summary>
        internal static string NameOf(string path)
        {
            string p = path.TrimEnd('\\', '/');
            int cut = p.LastIndexOfAny(new[] { '\\', '/' });
            return cut < 0 ? p : p.Substring(cut + 1);
        }

        /// <summary>White space of any kind becomes one space; a long text ends in an ellipsis.</summary>
        internal static string OneLine(string text, int max)
        {
            var b = new StringBuilder();
            bool space = false;
            foreach (char c in text)
            {
                if (char.IsWhiteSpace(c) || char.IsControl(c)) { space = b.Length > 0; continue; }
                if (space) { b.Append(' '); space = false; }
                b.Append(c);
                if (b.Length > max) break;
            }
            if (b.Length <= max) return b.ToString();
            int end = max - 1;
            if (char.IsHighSurrogate(b[end - 1])) end--;      // never half an emoji
            return b.ToString(0, end).TrimEnd() + "\u2026";
        }
    }

    /// <summary>
    /// The clipboard history: newest first. Makes no Windows calls; used from one thread.
    /// Pinned entries and the newest one are never pushed out by the limits.
    /// </summary>
    sealed class ClipHistory
    {
        public const int PreviewLength = 80, SearchLength = 20000;
        internal int Finds;

        public readonly int MaxCount;
        public readonly long MaxBytes, MaxItemBytes;
        readonly List<ClipItem> items = new List<ClipItem>();

        /// <summary>After any change. The argument is true when the person removed something, which should reach the disk at once.</summary>
        public event Action<bool> Changed;
        /// <summary>On Clear, before Changed.</summary>
        public event Action Cleared;

        public ClipHistory(int maxCount = 50, long maxBytes = 24 << 20, long maxItemBytes = 8 << 20)
        {
            MaxCount = maxCount; MaxBytes = maxBytes; MaxItemBytes = maxItemBytes;
        }

        public IList<ClipItem> Items { get { return items.AsReadOnly(); } }
        /// <summary>One of the texts is longer than a search looks.</summary>
        public bool HasLongText { get { return items.Any(i => i.Kind == ClipKind.Text && i.Data.Text.Length > SearchLength); } }
        public long Bytes { get { return items.Sum(i => i.Bytes); } }

        bool Fits(ClipData d)
        {
            if (d == null) return false;
            if (d.Kind == ClipKind.Text ? d.Text == null || d.Text.Trim().Length == 0 : d.Kind == ClipKind.Picture ? d.Png == null || d.Png.Length == 0 : d.Files == null || d.Files.Length == 0) return false;
            long n = ClipItem.SizeOf(d);
            return n <= MaxItemBytes && n <= MaxBytes;
        }

        static bool Same(ClipData a, ClipData b)
        {
            if (a.Kind != b.Kind) return false;
            if (a.Kind == ClipKind.Text) return a.Text == b.Text;
            if (a.Kind == ClipKind.Picture) return a.Png.SequenceEqual(b.Png);
            return a.Files.SequenceEqual(b.Files, StringComparer.OrdinalIgnoreCase);
        }

        /// <returns>false if it was empty or too big to keep</returns>
        public bool Add(ClipData data) { return Add(data, DateTime.UtcNow); }

        public bool Add(ClipData data, DateTime time)
        {
            if (!Fits(data)) return false;
            var item = items.FirstOrDefault(i => Same(i.Data, data));
            if (item != null) { items.Remove(item); item.Time = time; }
            else item = new ClipItem(data, time);
            items.Insert(0, item);
            Trim();
            Raise(false);
            return true;
        }

        /// <summary>Puts back what was stored, newest first, behind anything copied since the start.</summary>
        internal void Restore(ClipData data, DateTime time, bool pinned, Guid id)
        {
            if (!Fits(data)) return;
            var same = items.FirstOrDefault(i => Same(i.Data, data));
            if (same != null) { same.Pinned |= pinned; return; }      // copied again before the old one could be read
            items.Add(new ClipItem(data, time) { Pinned = pinned, Id = id });
            Trim();
        }

        /// <summary>After a run of Restore.</summary>
        internal void Restored() { Raise(false); }

        void Trim()
        {
            long total = Bytes;
            for (int i = items.Count - 1; i > 0 && (items.Count > MaxCount || total > MaxBytes); i--)
                if (!items[i].Pinned) { total -= items[i].Bytes; items.RemoveAt(i); }
        }

        /// <summary>Pinning stops short of the limits, so that there is always room for the next copy.</summary>
        /// <returns>false if the item is gone or there is no room to pin it</returns>
        public bool Pin(ClipItem item, bool pinned)
        {
            if (!items.Contains(item)) return false;
            if (item.Pinned == pinned) return true;
            if (pinned && (items.Count(i => i.Pinned) >= MaxCount - 1 || items.Where(i => i.Pinned).Sum(i => i.Bytes) + item.Bytes > MaxBytes - MaxItemBytes)) return false;
            item.Pinned = pinned;
            if (!pinned) Trim();
            Raise(false);
            return true;
        }

        public void Delete(ClipItem item) { if (items.Remove(item)) Raise(true); }

        /// <summary>The last Clear took the pinned entries too.</summary>
        internal bool ClearedPinned { get; private set; }

        /// <summary>Removes all but the pinned entries, or everything.</summary>
        public void Clear(bool pinnedToo = false)
        {
            ClearedPinned = pinnedToo;
            items.RemoveAll(i => pinnedToo || !i.Pinned);
            var h = Cleared; if (h != null) h();
            Raise(true);
        }

        /// <summary>Entries whose text or file paths contain the words, ignoring case and accents. An empty search gives everything; pictures have no text.</summary>
        public List<ClipItem> Find(string query)
        {
            Finds++;
            if (string.IsNullOrEmpty(query)) return items.ToList();
            string q = Folded(query);
            return items.Where(i => i.Kind == ClipKind.Text ? Filter.Has(Folded(Head(i.Data.Text)), q)
                : i.Kind == ClipKind.Files && i.Data.Files.Any(f => Filter.Has(Folded(f), q))).ToList();
        }

        /// <summary>What of a text is searched: folding megabytes at every key would hold up the window.</summary>
        static string Head(string s) { return s.Length > SearchLength ? s.Substring(0, SearchLength) : s; }

        /// <summary>Line breaks count as spaces and all four Turkish i's as one: someone searching may not have them on the keyboard.</summary>
        static string Folded(string s) { return ClipItem.OneLine(s, int.MaxValue).Replace('\u0130', 'i').Replace('\u0131', 'i').Replace('I', 'i'); }

        void Raise(bool removed) { var h = Changed; if (h != null) h(removed); }
    }
}
