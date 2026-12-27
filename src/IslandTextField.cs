using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace BetterNotifications
{
    /// <summary>
    /// One line of text that can be edited: the logic of a text box without a window, because the island is a picture.
    /// IslandForm gives it the keys while it has the keyboard; tests call the same methods. The text never goes to the log.
    /// </summary>
    sealed class IslandTextField
    {
        string text = "";
        int caret, anchor;                  // the selection is between them
        float view;                         // how far a long text is pushed out of sight, in pixels
        int blinkFrom;

        /// <summary>Shown while it is empty.</summary>
        public string Hint = "";
        public int MaxLength = 500;
        /// <summary>The text was edited by the user.</summary>
        public event Action Changed;
        /// <summary>Enter. The keyboard stays here, so the next line can follow; IslandPanel.EndTyping gives it back.</summary>
        public event Action Submitted;
        /// <summary>Esc. The keyboard goes back to the window before by itself.</summary>
        public event Action Cancelled;
        // The clipboard, given by the island; tests give their own
        internal Func<string> Paste;
        internal Action<string> Copy;
        /// <summary>Has the keyboard.</summary>
        public bool Focused { get; internal set; }
        /// <summary>Where the caret was drawn last, for the window of an input method (Chinese, Japanese, Korean).</summary>
        internal Rectangle CaretAt;

        public string Text { get { return text; } set { text = Clean(value); if (text.Length > MaxLength) text = Cut(text, MaxLength); caret = anchor = text.Length; view = 0; } }
        public int Caret { get { return caret; } }
        public int SelectionStart { get { return Math.Min(caret, anchor); } }
        public int SelectionLength { get { return Math.Abs(caret - anchor); } }
        public string Selected { get { return text.Substring(SelectionStart, SelectionLength); } }

        /// <summary>Written from right to left: by its first letter, or by the language while there is none.</summary>
        public bool RightToLeft
        {
            get
            {
                foreach (char c in text) if (char.IsLetter(c)) return Lang.StartsRightToLeft(text);
                return Lang.RightToLeft;
            }
        }

        public void SelectAll() { anchor = 0; caret = text.Length; Touch(); }

        // ------------------------------------------------------------------ keys

        /// <returns>true if the key was for the text box</returns>
        public bool Key(Keys key, bool ctrl, bool shift)
        {
            bool back = key == Keys.Left, ahead = key == Keys.Right;
            if ((back || ahead) && RightToLeft) { bool b = back; back = ahead; ahead = b; }        // the arrows follow the eye
            if (back || ahead)
            {
                if (!shift && !ctrl && SelectionLength > 0) Move(back ? SelectionStart : SelectionStart + SelectionLength, false);
                else Move(ctrl ? Word(caret, ahead) : Step(caret, ahead), shift);
                return true;
            }
            switch (key)
            {
                case Keys.Home: case Keys.Up: Move(0, shift); return true;
                case Keys.End: case Keys.Down: Move(text.Length, shift); return true;
                case Keys.Back: Delete(false, ctrl); return true;
                case Keys.Delete:
                    if (shift && !ctrl) { CopyOut(true); return true; }
                    Delete(true, ctrl); return true;
                case Keys.Enter: if (Submitted != null) Submitted(); return true;
                case Keys.Escape: if (Cancelled != null) Cancelled(); return true;
                case Keys.Insert:
                    if (ctrl) CopyOut(false); else if (shift) PasteIn();
                    return true;
            }
            if (!ctrl) return false;
            switch (key)
            {
                case Keys.A: SelectAll(); return true;
                case Keys.C: CopyOut(false); return true;
                case Keys.X: CopyOut(true); return true;
                case Keys.V: PasteIn(); return true;
            }
            return false;
        }

        /// <summary>A typed character. Control characters are the keys above.</summary>
        public void Char(char c) { if (!char.IsControl(c)) Insert(c.ToString()); }

        /// <summary>Puts text in place of the selection: typed, pasted, or finished by an input method.</summary>
        public void Insert(string s)
        {
            s = Clean(s);
            int from = SelectionStart, len = SelectionLength, room = MaxLength - (text.Length - len);
            if (s.Length > room) s = Cut(s, room);
            if (s.Length == 0 && len == 0) return;
            text = text.Remove(from, len).Insert(from, s);
            caret = anchor = from + s.Length;
            Edited();
        }

        void Delete(bool ahead, bool word)
        {
            if (SelectionLength == 0) { int to = word ? Word(caret, ahead) : Step(caret, ahead); if (to == caret) return; anchor = to; }
            int from = SelectionStart;
            text = text.Remove(from, SelectionLength);
            caret = anchor = from;
            Edited();
        }

        void CopyOut(bool cut)
        {
            if (SelectionLength == 0) return;
            if (Copy != null) Copy(Selected);
            if (cut) Delete(true, false);
        }

        void PasteIn() { string s = Paste == null ? null : Paste(); if (!string.IsNullOrEmpty(s)) Insert(s); }

        void Move(int to, bool keep) { caret = to; if (!keep) anchor = to; Touch(); }
        void Edited() { Touch(); if (Changed != null) Changed(); }
        internal void Touch() { blinkFrom = Environment.TickCount; }

        /// <summary>One letter further, never into the middle of an emoji or away from its accent.</summary>
        int Step(int from, bool ahead)
        {
            var starts = StringInfo.ParseCombiningCharacters(text);
            if (ahead) { foreach (int i in starts) if (i > from) return i; return text.Length; }
            for (int i = starts.Length - 1; i >= 0; i--) if (starts[i] < from) return starts[i];
            return 0;
        }

        int Word(int from, bool ahead)
        {
            int i = from;
            if (ahead)
            {
                while (i < text.Length && !char.IsWhiteSpace(text[i])) i++;
                while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
                return i;
            }
            while (i > 0 && char.IsWhiteSpace(text[i - 1])) i--;
            while (i > 0 && !char.IsWhiteSpace(text[i - 1])) i--;
            return i;
        }

        /// <summary>One line: breaks and tabs become spaces, other control characters go.</summary>
        static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new System.Text.StringBuilder(s.Length);
            foreach (char c in s.Replace("\r\n", " ")) { if (c == '\n' || c == '\r' || c == '\t') sb.Append(' '); else if (!char.IsControl(c)) sb.Append(c); }
            return sb.ToString();
        }

        static string Cut(string s, int max) { if (max <= 0) return ""; return s.Substring(0, char.IsHighSurrogate(s[max - 1]) ? max - 1 : max); }

        // ------------------------------------------------------------------ on screen

        const float Size = IslandCanvas.Body, Pad = 10;

        static Font Face(float k) { return new Font("Segoe UI", Size * k, FontStyle.Regular, GraphicsUnit.Pixel); }

        static float WidthOf(string s, Font f)
        {
            if (!EmojiText.NeedsColor(s)) return TextRun.Measure(s, f);
            string t = s.TrimEnd();
            int w;
            using (var b = EmojiText.Render(t, f.Size, 400, Color.White, 0, out w)) return b == null ? TextRun.Measure(s, f) : w - 2 + TextRun.Measure(s.Substring(t.Length), f);
        }

        Rectangle Inner(Rectangle r, float k) { int p = IslandLayout.S(Pad, k); return new Rectangle(r.X + p, r.Y, Math.Max(1, r.Width - 2 * p), r.Height); }

        /// <summary>Puts the caret where the mouse is.</summary>
        internal void PointAt(int x, Rectangle r, float k, bool keep)
        {
            var box = Inner(r, k);
            bool rtl = RightToLeft;
            float want = rtl ? box.Right + view - x : x - box.X + view;
            int best = 0; float off = float.MaxValue;
            using (var f = Face(k))
                for (int i = 0; ; i = Step(i, true))
                {
                    float d = Math.Abs(WidthOf(text.Substring(0, i), f) - want);
                    if (d < off) { off = d; best = i; } else if (d > off) break;
                    if (i >= text.Length) break;
                }
            Move(best, keep);
        }

        internal void Draw(IslandCanvas c, Rectangle r, bool lit)
        {
            c.Plate(r, Focused ? 34 : lit ? 28 : 20, 9);
            if (Focused)
                using (var p = LayeredForm.Round(new RectangleF(r.X + .5f, r.Y + .5f, r.Width - 1, r.Height - 1), 9 * c.K)) using (var pen = new Pen(Color.FromArgb(150, c.Accent), Math.Max(1f, c.K))) c.G.DrawPath(pen, p);
            var box = Inner(r, c.K);
            bool rtl = RightToLeft;
            if (text.Length == 0) { view = 0; c.Label(Hint, box, Size, false, 110); }
            using (var f = Face(c.K))
            {
                float all = WidthOf(text, f), at = WidthOf(text.Substring(0, caret), f), w = box.Width - 1;
                if (!Focused) view = 0;
                else { if (at - view > w) view = at - w; if (at < view) view = at; view = Math.Max(0, Math.Min(view, Math.Max(0, all - w))); }
                Func<float, float> place = v => rtl ? box.Right + view - v : box.X - view + v;
                float line = Size * c.K * 1.34f, y = r.Y + (r.Height - line) / 2;
                var st = c.G.Save();
                c.G.SetClip(new Rectangle(box.X - 1, box.Y, box.Width + 2, box.Height), CombineMode.Intersect);
                if (Focused && SelectionLength > 0)
                {
                    float a = place(WidthOf(text.Substring(0, SelectionStart), f)), b = place(WidthOf(text.Substring(0, SelectionStart + SelectionLength), f));
                    c.Fill(new RectangleF(Math.Min(a, b), y, Math.Abs(b - a), line), Color.FromArgb(110, c.Accent), 3);
                }
                if (text.Length > 0)
                {
                    string s = rtl ? "\u202B" + text + "\u202C" : text;
                    float x = rtl ? place(all) : place(0);
                    int iw;
                    var img = EmojiText.NeedsColor(text) ? EmojiText.Render(s, f.Size, 400, IslandCanvas.White(240), 0, out iw) : null;
                    if (img != null) using (img) c.G.DrawImageUnscaled(img, (int)Math.Round(x - 2), (int)Math.Round(y - 2));
                    else using (var br = new SolidBrush(IslandCanvas.White(240))) using (var sf = new StringFormat(StringFormat.GenericTypographic)) { sf.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces; c.G.DrawString(s, f, br, x, y, sf); }
                }
                c.G.Restore(st);
                float cx = place(at);
                CaretAt = new Rectangle((int)cx, (int)y, Math.Max(1, c.S(1.4f)), (int)line);
                if (!Focused) return;
                int blink = Math.Max(200, SystemInformation.CaretBlinkTime);        // -1: it does not blink
                int ms = unchecked(Environment.TickCount - blinkFrom);
                bool steady = SystemInformation.CaretBlinkTime <= 0;
                if (steady || ms / blink % 2 == 0) using (var br = new SolidBrush(Color.White)) c.G.FillRectangle(br, CaretAt);
                if (!steady) c.Again(blink - ms % blink);
            }
        }
    }
}
