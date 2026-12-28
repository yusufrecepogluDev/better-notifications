using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;

namespace BetterNotifications
{
    /// <summary>
    /// The page "tools": units, number bases, colours, text and passwords, one at a time. Everything is worked out here, while
    /// typing. In lists of units and bases a click on a line makes it the one that is typed in.
    /// </summary>
    sealed class ToolsPanel : IslandPanel
    {
        public const int Tab = 1, Group = 2, Box = 3, Line = 4, CopyId = 5, Bad = 6, Swatch = 7, Set = 8, Length = 9, New = 10, Word = 11, LengthText = 12;
        const float LineHigh = 28, CopyWide = 26;
        static readonly string[] Tabs = { "units", "bases", "colour", "text", "password" };
        static readonly int[] Radix = { 10, 16, 2, 8 };
        static readonly string[] RadixName = { "DEC", "HEX", "BIN", "OCT" };
        static readonly string[] SetName = { "a\u2013z", "A\u2013Z", "0\u20139", "#$&" };

        /// <summary>One result.</summary>
        internal sealed class Cell
        {
            public string Head = "", Value, Copy;
            /// <summary>Can be made the one that is typed in; and is.</summary>
            public bool Picks, On;
        }

        readonly IslandTextField units = new IslandTextField { MaxLength = 60, EscClears = true }, bases = new IslandTextField { MaxLength = 90, EscClears = true },
            colour = new IslandTextField { MaxLength = 40, EscClears = true }, text = new IslandTextField { MaxLength = 5000, EscClears = true, KeepBreaks = true };
        readonly ClipOut clip;
        readonly Func<TimeSpan> uptime;
        int tab, group, radix = 10;
        readonly int[] from = new int[Units.All.Length];
        int length = 20;
        readonly bool[] sets = { true, true, true, true };
        string password;                          // only while its tool is on screen
        bool hide;
        internal List<Cell> Cells = new List<Cell>();
        int told = -1;                            // the line whose button was just pressed, whether it worked, and when
        bool toldOk;
        TimeSpan toldAt;
        int opening;                              // goes up with everything that makes an answer of the clipboard too late
        PanelLayout laid;

        public ToolsPanel() : this(null, null) { }

        public ToolsPanel(ClipOut clip, Func<TimeSpan> uptime)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            this.uptime = uptime ?? (() => clock.Elapsed);
            this.clip = clip ?? new ClipOut(a => Post(a));
            Hints();
            units.Text = "1"; bases.Text = "255"; colour.Text = "#3B82F6";
            foreach (var f in new[] { units, bases, colour, text }) f.Changed += () => { Untell(); OnChanged(); };
        }

        void Hints() { units.Hint = Lang.T("tools.hint.number"); bases.Hint = Lang.T("tools.hint.number"); colour.Hint = "#3B82F6, rgb(59, 130, 246)"; text.Hint = Lang.T("tools.hint.text"); }

        internal string Password { get { return password; } }
        public IslandTextField Field { get { return tab == 0 ? units : tab == 1 ? bases : tab == 2 ? colour : tab == 3 ? text : null; } }
        public override bool NothingToShow { get { return true; } }
        public override void SettingsChanged(Settings s) { hide = s.HideFromCapture; Hints(); }
        /// <summary>A password is for its owner's eyes only.</summary>
        bool Visible { get { return !hide || Host.CaptureProtected; } }

        /// <summary>A spanner.</summary>
        public override void DrawIcon(Graphics g, RectangleF r, Color c)
        {
            var mode = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Func<float, float, PointF> p = (x, y) => new PointF(r.X + r.Width * x, r.Y + r.Height * y);
            using (var pen = new Pen(c, Math.Max(1.4f, r.Width * .1f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                g.DrawLine(pen, p(.12f, .88f), p(.52f, .48f));
                g.DrawArc(pen, r.X + r.Width * .46f, r.Y + r.Height * .04f, r.Width * .5f, r.Height * .5f, 0, 270);
                g.DrawLine(pen, p(.71f, .04f), p(.71f, .29f));
                g.DrawLine(pen, p(.71f, .29f), p(.96f, .29f));
            }
            g.SmoothingMode = mode;
        }

        public override void Opened() { opening++; if (tab == 4) Fresh(); }

        public override void Closed()
        {
            Untell();
            text.Text = "";
            password = null;
            Cells = new List<Cell>();
            laid = null;
            TextRun.Forget();       // what was drawn
        }

        public override void Dispose() { Closed(); }

        void Untell() { opening++; told = -1; }

        void Fresh() { Untell(); password = Passwords.Make(length, sets); TextRun.Forget(); }

        public override int TickMs { get { return told >= 0 ? 400 : 0; } }
        public override void Tick() { if (told >= 0 && uptime() - toldAt > TimeSpan.FromMilliseconds(toldOk ? 1500 : 4000)) { told = -1; OnChanged(); } }

        // ------------------------------------------------------------------ results

        List<Cell> Results()
        {
            var list = new List<Cell>();
            if (tab == 0)
            {
                var v = SumText.Value(units.Text);
                var all = Units.All[group].Value;
                for (int i = 0; i < all.Length; i++)
                {
                    string s = v == null ? null : SumText.Say(Units.Convert((double)v.Value, all[from[group]], all[i]), 8);
                    list.Add(new Cell { Head = all[i].Sign, Value = s, Copy = s, Picks = true, On = i == from[group] });
                }
            }
            else if (tab == 1)
            {
                bool minus; ulong v;
                bool ok = Bases.Read(bases.Text, radix, out minus, out v);
                for (int i = 0; i < Radix.Length; i++)
                {
                    string s = ok ? Bases.Write(minus, v, Radix[i]) : null;
                    list.Add(new Cell { Head = RadixName[i], Value = s, Copy = s, Picks = true, On = Radix[i] == radix });
                }
            }
            else if (tab == 2)
            {
                var c = Colours.Read(colour.Text);
                foreach (var s in c == null ? new string[3] : new[] { Colours.AsHex(c.Value), Colours.AsRgb(c.Value), Colours.AsHsl(c.Value) }) list.Add(new Cell { Value = s, Copy = s });
            }
            else if (tab == 3)
            {
                string s = text.Text;
                Action<string, int> count = (key, n) => list.Add(new Cell { Head = Lang.T(key), Value = n.ToString(), Copy = n.ToString() });
                count("tools.characters", TextTools.Characters(s)); count("tools.words", TextTools.Words(s)); count("tools.lines", TextTools.Lines(s));
                foreach (var t in new[] { TextTools.Upper(s), TextTools.Lower(s), TextTools.Title(s) })
                    list.Add(new Cell { Value = ClipItem.OneLine(t, 200), Copy = t.Length == 0 ? null : t.Replace("\n", "\r\n") });
            }
            else list.Add(new Cell { Value = password, Copy = password });
            return list;
        }

        // ------------------------------------------------------------------ layout

        /// <summary>Small buttons one after the other, as wide as their words, on as many lines as they need.</summary>
        static void Chips(PanelLayout l, int id, IList<string> names, ref float y)
        {
            const float gap = 4, high = 24;
            float x = 0, w = PanelLayout.Width;
            for (int i = 0; i < names.Count; i++)
            {
                float wide = Math.Min(w, (float)Math.Ceiling(IslandCanvas.TextWidth(names[i], IslandCanvas.Small, true, l.K) / l.K) + 14);
                if (x > 0 && x + wide > w) { x = 0; y += high + gap; }
                l.Add(id, i, x, y, wide, high).Tag = names[i];
                x += wide + gap;
            }
            y += high + 8;
        }

        public override float Build(PanelLayout l)
        {
            laid = l;
            float w = PanelLayout.Width, y = 0;
            if (tab == 4 && password == null) password = Passwords.Make(length, sets);
            Cells = Results();
            Chips(l, Tab, Tabs.Select(t => Lang.T("tools." + t)).ToArray(), ref y);
            if (tab == 0) { Chips(l, Group, Units.All.Select(u => Lang.T("tools.unit." + u.Key)).ToArray(), ref y); foreach (var i in l.Items) i.KeepsTyping |= i.Id == Group; }
            if (tab == 4) return Secret(l, y);

            l.Field(Box, Field, 0, y, tab == 2 ? w - 40 : w, 32);
            if (tab == 2) l.Text(Swatch, 0, w - 32, y, 32, 32);
            y += 38;
            bool full = tab == 3 && text.WasCut, bad = tab < 3 && Field.Text.Trim().Length > 0 && Cells.All(c => c.Value == null);
            if (full || bad) { l.Text(Bad, 0, 0, y, w, 20).Tag = full ? Lang.T("notes.full", text.MaxLength) : Lang.T(tab == 2 ? "tools.badcolour" : "tools.badnumber"); y += 22; }

            if (tab == 0)
            {
                float half = (w - 8) / 2;
                for (int i = 0; i < Cells.Count; i++) Place(l, i, i % 2 == 0 ? 0 : half + 8, y + i / 2 * LineHigh, half);
                return y + (Cells.Count + 1) / 2 * LineHigh;
            }
            int first = 0;
            if (tab == 3)
            {
                for (; first < 3; first++) { Place(l, first, 0, y, w); y += LineHigh; }
                y += 4;
            }
            for (int i = first; i < Cells.Count; i++) { Place(l, i, 0, y, w); y += LineHigh; }
            return y;
        }

        void Place(PanelLayout l, int i, float x, float y, float w)
        {
            var c = Cells[i];
            var line = c.Picks ? l.Add(Line, i, x, y, w, LineHigh - 2) : l.Text(Line, i, x, y, w, LineHigh - 2);
            line.KeepsTyping = true;
            var copy = l.Add(CopyId, i, x + w - CopyWide, y, CopyWide, LineHigh - 2);       // after the line: found first
            copy.KeepsTyping = true;
            copy.Enabled = c.Copy != null;
        }

        float Secret(PanelLayout l, float y)
        {
            float w = PanelLayout.Width;
            l.Text(LengthText, 0, 0, y, 116, 24);
            l.Slider(Length, 0, 116, y, w - 116 + IslandLayout.SliderPad, 24);
            y += 30;
            Chips(l, Set, SetName, ref y);
            l.Text(Word, 0, 0, y, w, 62);
            y += 68;
            float wide = Math.Min(w - 40, IslandCanvas.TextWidth(Lang.T("tools.new"), IslandCanvas.Body, true, l.K) / l.K + 24);
            l.Add(New, 0, 0, y, wide, 30);
            l.Add(CopyId, 0, w - 34, y, 34, 30);
            return y + 30;
        }

        // ------------------------------------------------------------------ drawing

        public override void Draw(IslandCanvas c, PanelLayout l)
        {
            foreach (var it in l.Items)
            {
                var r = it.Rect;
                switch (it.Id)
                {
                    case Tab: Chip(c, it, it.Index == tab); break;
                    case Group: Chip(c, it, it.Index == group); break;
                    case Set: Chip(c, it, sets[it.Index]); break;
                    case Box: c.Field(it); break;
                    case Bad: c.Label((string)it.Tag, r, IslandCanvas.Small, false, 200); break;
                    case Swatch:
                        var col = Colours.Read(colour.Text);
                        c.Fill(r, col ?? IslandCanvas.White(18), 8);
                        using (var p = LayeredForm.Round(new RectangleF(r.X + .5f, r.Y + .5f, r.Width - 1, r.Height - 1), 8 * c.K)) using (var pen = new Pen(IslandCanvas.White(70))) c.G.DrawPath(pen, p);       // black, too, can be seen
                        break;
                    case Line: DrawLine(c, it, Cells[it.Index]); break;
                    case CopyId: DrawCopy(c, it); break;
                    case LengthText: c.Label(Lang.T("tools.length", length), r, IslandCanvas.Small, false, 200); break;
                    case Length: c.Slider(r, (length - Passwords.Least) / (float)(Passwords.Most - Passwords.Least), true, c.Lit(it)); break;
                    case Word: DrawSecret(c, r); break;
                    case New:
                        c.Plate(r, c.Lit(it) ? 40 : 20, 9);
                        c.Label(Lang.T("tools.new"), r, IslandCanvas.Body, true, 235, true);
                        break;
                }
            }
        }

        static void Chip(IslandCanvas c, Item it, bool on)
        {
            c.Plate(it.Rect, on ? 52 : c.Lit(it) ? 30 : 10, 8);
            c.Label((string)it.Tag, it.Rect, IslandCanvas.Small, on, on ? 245 : 170, true);
        }

        /// <summary>Copying this line has just failed, or the one beside it.</summary>
        bool Failed(int i) { return told >= 0 && !toldOk && tab < 4 && (tab == 0 ? i / 2 == told / 2 : i == told); }

        void DrawLine(IslandCanvas c, Item it, Cell cell)
        {
            var r = it.Rect;
            if (Failed(it.Index))
            {
                // Two short lines side by side have no room for it, both together do
                if (tab == 0 && it.Index % 2 == 1) return;
                if (tab == 0) { int all = c.S(PanelLayout.Width); r = new Rectangle(c.Rtl ? r.Right - all : r.X, r.Y, all, r.Height); }
                c.Plate(r, 10, 8);
                c.Label(Lang.T("island.clipboard.busy"), r, IslandCanvas.Small, false, 225, true);
                return;
            }
            c.Plate(r, cell.On ? 34 : cell.Picks && c.Lit(it) ? 24 : 10, 8);
            int pad = c.S(8), end = c.S(CopyWide);
            var box = new Rectangle(c.Rtl ? r.X + end : r.X + pad, r.Y, r.Width - pad - end, r.Height);
            float head = cell.Head.Length == 0 ? 0 : IslandCanvas.TextWidth(cell.Head, IslandCanvas.Small, false, c.K) + c.S(8);
            if (head > 0) c.Label(cell.Head, box, IslandCanvas.Small, false, cell.On ? 220 : 140);
            var rest = new Rectangle(c.Rtl ? box.X : box.X + (int)head, box.Y, box.Width - (int)head, box.Height);
            string value = cell.Value ?? "\u2013";
            int alpha = cell.Value == null ? 90 : 240;
            if (head > 0) c.LabelEnd(value, rest, IslandCanvas.Body, false, alpha); else c.Label(value, rest, IslandCanvas.Body, false, alpha);
        }

        /// <summary>One sheet behind another, or a tick once it is done.</summary>
        void DrawCopy(IslandCanvas c, Item it)
        {
            if (Failed(it.Index)) return;
            if (c.Lit(it)) c.Plate(it.Rect, 34, 8);
            if (told == it.Index && toldOk) { c.Icon(Glyph.Check, it.Rect, 14, c.Accent); return; }
            var m = c.Middle(it.Rect, 12);
            float s = m.Width * .68f;
            using (var pen = new Pen(IslandCanvas.White(!it.Enabled ? 50 : c.Lit(it) ? 240 : 150), Math.Max(1.2f, 1.3f * c.K)) { LineJoin = LineJoin.Round })
            {
                c.G.DrawLines(pen, new[] { new PointF(m.X + s * .3f, m.Y), new PointF(m.Right, m.Y), new PointF(m.Right, m.Y + s) });
                c.G.DrawRectangle(pen, m.X, m.Bottom - s, s, s);
            }
        }

        /// <summary>On up to three lines, so that all of it can be read. Always from left to right: it is no text.</summary>
        void DrawSecret(IslandCanvas c, Rectangle r)
        {
            c.Plate(r, 14, 9);
            string s = told == 0 && !toldOk ? Lang.T("island.clipboard.busy") : !Visible ? Lang.T("island.clipboard.hidden") : null;
            if (s != null || password == null) { c.Label(s, r, IslandCanvas.Body, false, 200, true); return; }
            const int per = 22;
            int lines = (password.Length + per - 1) / per, high = c.S(19), y = r.Y + (r.Height - lines * high) / 2;
            for (int i = 0; i < lines; i++, y += high)
                c.Label("\u200E" + password.Substring(i * per, Math.Min(per, password.Length - i * per)), new Rectangle(r.X, y, r.Width, high), 14, false, 245, true);
        }

        // ------------------------------------------------------------------ input

        public override void Click(Item it)
        {
            switch (it.Id)
            {
                case Tab:
                    if (tab == it.Index) return;
                    Untell();
                    tab = it.Index;
                    if (tab == 4) Fresh(); else if (password != null) { password = null; TextRun.Forget(); }
                    break;
                case Group: if (group == it.Index) return; Untell(); group = it.Index; break;
                case Line:
                    if (it.Index >= Cells.Count || !Cells[it.Index].Picks) return;
                    Untell();
                    if (tab == 0) from[group] = it.Index; else radix = Radix[it.Index];
                    break;
                case Set:
                    if (sets[it.Index] && sets.Count(s => s) == 1) return;       // something has to be left
                    sets[it.Index] = !sets[it.Index];
                    Fresh();
                    break;
                case New: Fresh(); break;
                case CopyId: Copy(it.Index); return;
                default: return;
            }
            OnChanged();
        }

        void Copy(int i)
        {
            if (i >= Cells.Count || Cells[i].Copy == null) return;
            int now = ++opening;
            clip.Copy(Cells[i].Copy, tab == 4, ok =>
            {
                if (now != opening || !IsOpen) return;       // something else is on screen by now
                told = i; toldOk = ok; toldAt = uptime();
                OnChanged();
            });
        }

        public override void Drag(Item it, Point at, DragStep step)
        {
            if (it.Id != Length || laid == null) return;
            int n = Passwords.Least + (int)Math.Round(laid.SliderValue(it, at) * (Passwords.Most - Passwords.Least));
            if (n != length) { length = n; Fresh(); Cells = Results(); }
            if (step == DragStep.End) OnChanged(); else Redraw();
        }

        // ------------------------------------------------------------------ pictures

        public override string[] Scenes { get { return new[] { "", "bases", "colour", "text", "password", "bad", "busy" }; } }

        public override void Fake(string scene)
        {
            bool tr = Lang.Code == "tr", ar = Lang.Code == "ar";
            Hints();
            hide = false;
            told = -1;
            tab = scene == "" || scene == "bad" || scene == "busy" ? 0 : Array.IndexOf(Tabs, scene);
            units.Text = scene == "bad" ? "abc" : tr ? "12,5" : "12.5";
            bases.Text = "255"; colour.Text = "#3B82F6";
            text.Text = tr ? "Işıl ışıl İstanbul\nikinci satır" : ar ? "مرحبا بالعالم\nالسطر الثاني" : "Hello big world\na second line";
            password = "made-Up4Pictures!only";
            length = password.Length;
            if (scene == "busy") { told = 1; toldOk = false; toldAt = uptime(); }
        }
    }
}
