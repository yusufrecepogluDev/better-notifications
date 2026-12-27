using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Text;

namespace BetterNotifications
{
    /// <summary>What a page about the song that plays needs of the island.</summary>
    interface IMediaSource
    {
        MediaInfo Media { get; }
        /// <summary>Where the song is, as the seek bar shows it.</summary>
        TimeSpan MediaPosition { get; }
        void SeekTo(TimeSpan t);
        /// <summary>Windows shows animations.</summary>
        bool MediaMotion { get; }
    }

    /// <summary>
    /// The page "lyrics": the words of the song that plays, the line being sung bright in the middle. It asks only while it is
    /// open; the next frame is when the next line starts, and more only during the short glide to it. Its height never changes.
    /// Unlike a list, its rows move under a resting mouse (the island is only open with the mouse on it): a click right after
    /// they moved is ignored instead.
    /// </summary>
    sealed class LyricsPanel : IslandPanel
    {
        public const int Line = 1, Status = 2, Again = 3, Setup = 4, Credit = 5, Head = 6;
        public const float Height = 212, Top = 24, Bottom = 188, Size = 13.5f;
        const float Foot = 192, TextRow = 19, Gap = 5, Side = 6;
        const int GlideMs = 260, Around = 6;     // rows each side of the middle one that are wrapped: more than fit
        static readonly TimeSpan Looking = TimeSpan.FromSeconds(4);      // after the wheel, before it returns to the song
        public const string CreditUrl = "https://lrclib.net/";

        sealed class Row { public string Text; public string[] Parts; public float Y, H; public LyricLine Timed; }      // Parts: null until it comes near

        LyricsService source;
        readonly Action<string> open;
        Lyrics shown;                   // the words the rows were made of
        Row[] rows = new Row[0];
        float rowsK;
        int anchor;                     // the row the view is at
        float at, from;                 // the row column is moved up by this much; the glide comes from there
        TimeSpan glideStart = TimeSpan.FromDays(-1);
        TimeSpan? moved;                // the rows last moved by themselves or by a click
        int look = -1;                  // the line the wheel looks at
        TimeSpan lookUntil;
        int first;                      // of words without times: the top row
        // what the pictures show
        string fake;
        Lyrics fakeWords;

        public LyricsPanel() : this(null, TrayApp.Open) { }

        public LyricsPanel(LyricsService source, Action<string> open)
        {
            this.open = open;
            Use(source);
        }

        void Use(LyricsService s)
        {
            if (source != null) source.Changed -= OnChanged;
            source = s;
            if (source != null) source.Changed += OnChanged;
        }

        public override Glyph Glyph { get { return Glyph.Note; } }
        /// <summary>A note beside lines of text, to tell it from the media page.</summary>
        public override void DrawIcon(Graphics g, RectangleF r, Color c)
        {
            IslandIcons.Draw(g, Glyph.Note, new RectangleF(r.X, r.Y, r.Width * .66f, r.Height * .66f), c, false, false);
            var state = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(c, Math.Max(1.2f, r.Width * .09f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawLine(pen, r.X + r.Width * .66f, r.Y + r.Height * .5f, r.Right - r.Width * .04f, r.Y + r.Height * .5f);
                g.DrawLine(pen, r.X + r.Width * .12f, r.Y + r.Height * .76f, r.Right - r.Width * .04f, r.Y + r.Height * .76f);
                g.DrawLine(pen, r.X + r.Width * .12f, r.Y + r.Height * .97f, r.X + r.Width * .68f, r.Y + r.Height * .97f);
            }
            g.Restore(state);
        }

        public override bool FollowsMedia { get { return true; } }
        public override void Start() { if (source == null) Use(new LyricsService(Post)); }
        public override void Dispose() { if (source != null) source.Dispose(); Use(null); Reset(); }
        public override bool NothingToShow { get { return Player == null || Player.Media == null; } }
        public override void SettingsChanged(Settings s) { if (source != null) source.Internet(s.Internet); rowsK = 0; }

        public override void Closed()
        {
            if (source != null) source.Leave();
            Reset();
        }

        void Reset() { shown = null; rows = new Row[0]; look = -1; first = 0; moved = null; glideStart = TimeSpan.FromDays(-1); }

        IMediaSource Player { get { try { return Host as IMediaSource; } catch (InvalidOperationException) { return null; } } }
        TimeSpan Now { get { return source == null ? TimeSpan.Zero : source.Uptime; } }

        // ------------------------------------------------------------------ what is there

        LyricsState State { get { return fake != null ? FakeState : source == null ? LyricsState.Nothing : source.State; } }
        Lyrics Words { get { return fake != null ? fakeWords : source == null || source.State != LyricsState.Found ? null : source.Words; } }
        MediaInfo Media { get { var p = Player; return p == null ? null : p.Media; } }
        TimeSpan Position { get { return fake != null ? TimeSpan.FromSeconds(13) : Player == null ? TimeSpan.Zero : Player.MediaPosition; } }

        /// <summary>The line being sung; -1 before the first and for words without times.</summary>
        internal int Sung
        {
            get
            {
                var w = shown;
                if (w == null || w.Timed == null) return -1;
                var t = Position + TimeSpan.FromMilliseconds(30);      // a timer may come a moment early
                int i = -1;
                while (i + 1 < w.Timed.Length && w.Timed[i + 1].At <= t) i++;
                return i;
            }
        }

        internal bool Gliding { get { return Now - glideStart < TimeSpan.FromMilliseconds(GlideMs); } }

        float Drawn
        {
            get
            {
                if (!Gliding) return at;
                float t = (float)((Now - glideStart).TotalMilliseconds / GlideMs), e = 1 - (1 - t) * (1 - t) * (1 - t);
                return from + (at - from) * e;
            }
        }

        // ------------------------------------------------------------------ layout

        /// <summary>How wide it will be, without drawing anything: pictures (emoji, notes) are guessed, generously.</summary>
        static float Wide(string s, Font f)
        {
            if (!EmojiText.NeedsColor(s)) return TextRun.Measure(s, f);
            var plain = new StringBuilder(s.Length);
            int pictures = 0;
            for (var e = StringInfo.GetTextElementEnumerator(s); e.MoveNext(); )
                if (EmojiText.NeedsColor(e.GetTextElement())) pictures++; else plain.Append(e.GetTextElement());
            return TextRun.Measure(plain.ToString(), f) + pictures * 1.4f * f.Size;
        }

        /// <returns>how many of the text's characters fit, never half of one</returns>
        static int Fit(string s, float width, Font f)
        {
            var cuts = StringInfo.ParseCombiningCharacters(s);
            int lo = 1, hi = cuts.Length - 1, fit = 1;
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2;
                if (Wide(s.Substring(0, cuts[mid]), f) <= width) { fit = mid; lo = mid + 1; } else hi = mid - 1;
            }
            return fit < cuts.Length ? cuts[fit] : s.Length;
        }

        /// <summary>Arabic letters on both sides: they are written joined.</summary>
        static bool Joined(string s, int at) { return at > 0 && at < s.Length && Arabic(s[at - 1]) && Arabic(s[at]); }
        static bool Arabic(char c) { return c >= '\u0600' && c <= '\u08FF' && (char.IsLetter(c) || char.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark); }

        /// <summary>
        /// At most two rows: broken at a space if the rest then fits, if the first row is still half full, or if joined letters
        /// would be torn apart; else after the last character that fits. What does not fit into the second is cut there.
        /// </summary>
        public static string[] Wrap(string s, float width, float k)
        {
            using (var f = new Font("Segoe UI Semibold", Size * k, FontStyle.Regular, GraphicsUnit.Pixel))     // as IslandCanvas draws strong text
            {
                if (Wide(s, f) <= width) return new[] { s };
                int end = Fit(s, width, f), space = s.LastIndexOf(' ', Math.Min(end, s.Length - 1));
                if (space > 0 && (Joined(s, end) || Wide(s.Substring(space).TrimStart(), f) <= width || Wide(s.Substring(0, space), f) >= width / 2)) end = space;
                string rest = s.Substring(end).TrimStart();
                // pictures are cut here, or drawing would try one length after another
                if (EmojiText.NeedsColor(rest) && Wide(rest, f) > width) rest = rest.Substring(0, Fit(rest, width - f.Size, f)) + "…";
                return new[] { s.Substring(0, end).TrimEnd(), rest };
            }
        }

        void MakeRows(Lyrics w, float k)
        {
            shown = w; rowsK = k; anchor = 0;
            var lines = w == null ? new string[0] : w.Timed != null ? w.Timed.Select(x => x.Text).ToArray() : w.Plain ?? new string[0];
            rows = lines.Select((x, i) => new Row { Text = x.Length == 0 ? "♪" : x, H = TextRow, Timed = w.Timed == null ? null : w.Timed[i] }).ToArray();
            Stack();
        }

        void Stack()
        {
            float y = 0;
            foreach (var r in rows) { r.Y = y; y += r.H + Gap; }
        }

        /// <summary>Wraps the rows around this one. Those far off stay one row high until the view gets there; the view does not move by it.</summary>
        void Near(int mid)
        {
            bool grew = false;
            float width = IslandLayout.S(PanelLayout.Width - 2 * Side, rowsK);
            for (int i = Math.Max(0, mid - Around); i <= Math.Min(rows.Length - 1, mid + Around); i++)
            {
                if (rows[i].Parts != null) continue;
                rows[i].Parts = Wrap(rows[i].Text, width, rowsK);
                rows[i].H = rows[i].Parts.Length * TextRow;
                grew = true;
            }
            if (!grew) return;
            float was = rows[anchor].Y;
            Stack();
            at += rows[anchor].Y - was; from += rows[anchor].Y - was;
        }

        /// <summary>The topmost row from which the rest fills the page: no scrolling beyond that.</summary>
        int LastTop
        {
            get
            {
                if (rows.Length == 0) return 0;
                Near(rows.Length - 1);
                float end = rows[rows.Length - 1].Y + rows[rows.Length - 1].H;
                int i = 0;
                while (i < rows.Length - 1 && end - rows[i].Y > Bottom - Top) i++;
                return i;
            }
        }

        float Target()
        {
            if (rows.Length == 0) return 0;
            if (shown.Timed == null)
            {
                Near(first);
                anchor = first = Math.Max(0, Math.Min(first, LastTop));
                Near(anchor);
                return rows[anchor].Y;
            }
            int i = Math.Min(look >= 0 ? look : Math.Max(0, Sung), rows.Length - 1);
            Near(i);
            anchor = i;
            return rows[i].Y + rows[i].H / 2 - (Bottom - Top) / 2;
        }

        /// <summary>Takes what plays now to the service, and makes the rows of what it has.</summary>
        void Follow(float k)
        {
            var m = Media;
            if (fake == null && source != null && IsOpen)
            {
                var song = m == null ? null : SongQuery.Of(m.AppId, m.Artist, m.Title, m.Album, m.Length, m.Video);
                source.Want(song, m != null, m != null && m.Playing);
            }
            var w = Words;
            if (look >= 0 && Now >= lookUntil) look = -1;
            bool fresh = !ReferenceEquals(w, shown);
            if (fresh || k != rowsK)
            {
                if (fresh) { look = -1; first = 0; }
                MakeRows(w, k);
                at = from = Target(); glideStart = TimeSpan.FromDays(-1);
                if (fresh) moved = Now;
                return;
            }
            float next = Target();
            if (Math.Abs(next - at) < .5f) return;
            var p = Player;
            from = Drawn;
            bool near = Math.Abs(next - from) < 2 * (Bottom - Top);      // a long jump would pass rows that are not wrapped
            at = next;
            glideStart = near && p != null && p.MediaMotion && shown.Timed != null && source != null ? Now : TimeSpan.FromDays(-1);
            moved = Now;
        }

        public override float Build(PanelLayout l)
        {
            float w = PanelLayout.Width;
            Follow(l.K);
            var state = State;
            l.Text(Head, 0, 0, 0, w, 18);
            l.Add(Credit, 0, w - 104, Foot, 104, 20);
            if (state == LyricsState.Found)
            {
                var m = Media;
                bool seek = fake != null || m != null && m.CanSeek && m.HasTimeline;
                for (int i = 0; i < rows.Length; i++)
                {
                    float y = Top + rows[i].Y - at;
                    if (y < Top - 1 || y + rows[i].H > Bottom + 1) continue;       // only a whole row can be clicked
                    var it = l.Add(Line, i, 0, y, w, rows[i].H);
                    it.Tag = rows[i].Timed;
                    it.Enabled = seek && rows[i].Timed != null && (fake != null || rows[i].Timed.At < m.Length);       // words of a longer recording
                }
                return Height;
            }
            bool button = state == LyricsState.Failed || state == LyricsState.Offline || state == LyricsState.Off;
            l.Text(Status, 0, 0, button ? 52 : 76, w, 50);
            if (state == LyricsState.Off) l.Add(Setup, 0, (w - 180) / 2, 114, 180, 32);
            else if (button) l.Add(Again, 0, (w - 180) / 2, 114, 180, 32).Enabled = source == null || source.RetryIn == TimeSpan.Zero;
            return Height;
        }

        // ------------------------------------------------------------------ time

        public override int TickMs
        {
            get
            {
                if (source == null || fake != null) return 0;
                TimeSpan least = TimeSpan.Zero;
                Action<TimeSpan> soon = t => { if (t > TimeSpan.Zero && (least == TimeSpan.Zero || t < least)) least = t; };
                soon(source.DueIn);
                var state = source.State;
                if (state == LyricsState.Failed || state == LyricsState.Offline) soon(source.RetryIn);
                var m = Media;
                if (state == LyricsState.Found && shown != null && shown.Timed != null)
                {
                    if (look >= 0) soon(lookUntil - Now);
                    int next = Sung + 1;
                    if (m != null && m.Playing && next < shown.Timed.Length)
                        soon(TimeSpan.FromMilliseconds(Math.Max(15, (shown.Timed[next].At - Position).TotalMilliseconds / (m.PlaybackRate > 0 ? m.PlaybackRate : 1))));
                }
                return least == TimeSpan.Zero ? 0 : (int)Math.Min(60000, Math.Max(15, Math.Ceiling(least.TotalMilliseconds)));
            }
        }

        public override void Tick()
        {
            if (source != null && IsOpen) source.Poll();
            OnChanged();
        }

        // ------------------------------------------------------------------ drawing

        internal string Said()
        {
            var s = State;
            return Lang.T(s == LyricsState.Nothing ? "lyr.nothing" : s == LyricsState.NotMusic ? "lyr.unknown" : s == LyricsState.Paused ? "lyr.paused" : s == LyricsState.Loading ? "lyr.loading" : s == LyricsState.Failed ? "lyr.failed" : s == LyricsState.Offline ? "lyr.offline"
                : s == LyricsState.Off ? "lyr.off" : s == LyricsState.Found && Words != null && Words.Instrumental ? "lyr.instrumental" : "lyr.none");
        }

        public override void Draw(IslandCanvas c, PanelLayout l)
        {
            var words = Words;
            foreach (var it in l.Items)
            {
                var r = it.Rect;
                switch (it.Id)
                {
                    case Head:
                        var m = Media;
                        string head = fake != null ? (State == LyricsState.Nothing ? "" : "Paper Kites — Glass Harbour") : m == null ? "" : m.Artist.Length > 0 ? m.Artist + " — " + m.Title : m.Title;
                        c.Label(head, r, IslandCanvas.Small, false, 130, true);
                        break;
                    case Status: c.Label(Said(), r, IslandCanvas.Body, false, 170, true); break;
                    case Setup: c.Plate(r, c.Lit(it) ? 52 : 28, 9); c.Label(Lang.T("wx.settings"), r, 12.5f, true, 235, true); break;
                    case Again: c.Plate(r, c.Lit(it) ? 52 : it.Enabled ? 28 : 12, 9); c.Label(Lang.T("wx.retry"), r, 12.5f, true, it.Enabled ? 235 : 90, true); break;
                    case Line: if (c.Lit(it)) c.Plate(r, 22, 7); break;
                    case Credit:
                        if (c.Lit(it)) c.Plate(r, 26, 6);
                        c.Label("LRCLIB", r, 10.5f, false, c.Lit(it) ? 230 : 110, true);
                        break;
                }
            }
            if (State != LyricsState.Found) return;
            if (words != null && words.Instrumental) { c.Label(Said(), new Rectangle(l.Items[0].Rect.X, l.Items[0].Rect.Y + c.S(80), l.Items[0].Rect.Width, c.S(40)), IslandCanvas.Body, false, 170, true); return; }
            var area = new Rectangle(l.Items[0].Rect.X, l.Items[0].Rect.Y + c.S(Top), l.Items[0].Rect.Width, c.S(Bottom - Top));
            var clip = c.G.Save();
            c.G.SetClip(area, CombineMode.Intersect);
            int sung = Sung;
            float up = Drawn;
            for (int i = 0; i < rows.Length; i++)
            {
                var row = rows[i];
                float y = row.Y - up;
                if (y + row.H <= 0 || y >= Bottom - Top) continue;
                bool now = i == sung;
                int far = Math.Abs(i - (look >= 0 ? look : Math.Max(0, sung)));
                int alpha = shown.Timed == null ? 215 : now ? 250 : look >= 0 ? 165 : far <= 1 ? 140 : far == 2 ? 105 : 75;
                var parts = row.Parts ?? new[] { row.Text };
                for (int p = 0; p < parts.Length; p++)
                    c.Label(parts[p], new Rectangle(area.X + c.S(Side), area.Y + c.S(y + p * TextRow), area.Width - c.S(2 * Side), c.S(TextRow)), Size, now, alpha, true);
            }
            c.G.Restore(clip);
            if (Gliding) c.Again(15);
        }

        // ------------------------------------------------------------------ input

        public override void Click(Item it)
        {
            if (it == null) return;
            if (it.Id == Credit) { open(CreditUrl); CloseIsland(); return; }
            if (it.Id == Setup) { OpenSettings("general"); return; }
            if (source == null) return;
            if (it.Id == Again) { source.Retry(); OnChanged(); return; }
            var line = it.Tag as LyricLine;
            var p = Player;
            // Rows that have just moved: the click was meant for what was there before
            if (it.Id != Line || line == null || p == null || moved != null && Now - moved.Value < SettleTime) return;
            var m = p.Media;
            if (m == null || !m.CanSeek || !m.HasTimeline || shown == null || shown.Timed == null || Array.IndexOf(shown.Timed, line) < 0 || !ReferenceEquals(Words, shown)) return;
            if (line.At >= m.Length) return;       // words of a longer recording
            look = -1;
            p.SeekTo(line.At);
            moved = Now;
            OnChanged();
        }

        public override bool Wheel(Item it, int steps)
        {
            if (shown == null || rows.Length == 0) return false;
            if (shown.Timed == null)
            {
                int was = first;
                first = Math.Max(0, Math.Min(LastTop, first + steps));
                return first != was;
            }
            int now = look >= 0 ? look : Math.Max(0, Sung), next = Math.Max(0, Math.Min(rows.Length - 1, now + steps));
            if (next == now) return false;
            look = next;
            lookUntil = Now + Looking;
            return true;
        }

        // ------------------------------------------------------------------ pictures

        public override string[] Scenes { get { return new[] { "synced", "other", "plain", "instrumental", "loading", "none", "unknown", "paused", "nothing", "offline", "failed", "off" }; } }

        LyricsState FakeState
        {
            get
            {
                return fake == "loading" ? LyricsState.Loading : fake == "none" ? LyricsState.None : fake == "nothing" ? LyricsState.Nothing : fake == "offline" ? LyricsState.Offline
                    : fake == "failed" ? LyricsState.Failed : fake == "unknown" ? LyricsState.NotMusic : fake == "paused" ? LyricsState.Paused : fake == "off" ? LyricsState.Off : LyricsState.Found;
            }
        }

        public override void Fake(string scene)
        {
            fake = scene;
            Reset();
            // All made up. "other": words that read the other way round from the interface
            string[] en = { "the tin boats hum along the quay", "a lantern counts to nine", "", "the lighthouse keeper folds his paper maps and sends them one by one across the sleeping harbour", "nobody asks the moon for change", "the gulls rehearse a slower song", "we paint the morning on a door", "and leave it open" };
            string[] tr = { "teneke kayıklar rıhtımda mırıldanır", "bir fener dokuza kadar sayar", "", "deniz fenerinin bekçisi kâğıt haritalarını katlar ve birer birer uyuyan limanın üstünden yollar", "kimse aydan bozuk para istemez", "martılar ağır bir şarkı dener", "sabahı bir kapıya boyarız", "ve açık bırakırız" };
            string[] ar = { "القوارب الصغيرة تدندن قرب الرصيف", "فانوس يعد حتى التسعة", "", "حارس المنارة يطوي خرائطه الورقية ويرسلها واحدة تلو الأخرى فوق الميناء النائم في هدوء الليل", "لا أحد يطلب من القمر نقودا", "النوارس تجرب أغنية أبطأ", "نرسم الصباح على باب", "ونتركه مفتوحا" };
            var lines = Lang.Code == "tr" ? tr : Lang.Code == "ar" ? ar : en;
            if (scene == "other") lines = Lang.Code == "ar" ? en : ar;
            fakeWords = scene == "synced" || scene == "other" ? new Lyrics { Timed = lines.Select((x, i) => new LyricLine(TimeSpan.FromSeconds(i * 4), x)).ToArray() }
                : scene == "plain" ? new Lyrics { Plain = lines } : scene == "instrumental" ? new Lyrics { Instrumental = true } : null;
        }
    }
}
