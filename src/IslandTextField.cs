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
        char high;                          // the first half of an emoji; Windows sends the halves one by one
        // Measuring and drawing a text with an emoji takes milliseconds, and the caret asks for it twice a second
        readonly System.Collections.Generic.Dictionary<int, float> widths = new System.Collections.Generic.Dictionary<int, float>();       // of the first letters, by how many
        string measured; float measuredSize;
        Bitmap picture; string pictureOf; float pictureSize;

        /// <summary>Shown while it is empty.</summary>
        public string Hint = "";
        public int MaxLength = 500;
        /// <summary>The first Esc only empties the box.</summary>
        public bool EscClears;
        /// <summary>Pasted line breaks stay in the text; they are drawn as a sign, for the box has one line.</summary>
        public bool KeepBreaks;
        /// <summary>The text was edited by the user.</summary>
        public event Action Changed;
        /// <summary>Enter. The keyboard stays here, so the next line can follow; IslandPanel.EndTyping gives it back.</summary>
        public event Action Submitted;
        /// <summary>Up (-1) and down (1), for a list that belongs to the box; true if it took them. Else they go to the ends of the text.</summary>
        internal Func<int, bool> Lines;
        /// <summary>Esc. The keyboard goes back to the window before by itself.</summary>
        public event Action Cancelled;
        /// <summary>The island ends writing on Esc, also when the page fails in Cancelled.</summary>
        internal Action Leave;
        // The clipboard, given by the island; tests give their own
        internal Func<string> Paste;
        internal Action<string> Copy;
        /// <summary>Has the keyboard.</summary>
        public bool Focused { get { return focused; } internal set { focused = value; high = '\0'; if (!value) DropPicture(); } }
        bool focused;
        /// <summary>Where the caret was drawn last, for the window of an input method (Chinese, Japanese, Korean).</summary>
        internal Rectangle CaretAt;

        public string Text { get { return text; } set { text = Clean(value); if (text.Length > MaxLength) text = Cut(text, MaxLength); caret = anchor = text.Length; view = 0; WasCut = false; measured = null; widths.Clear(); } }
        /// <summary>What was last put in did not fit, and the rest of it was left out.</summary>
        public bool WasCut { get; private set; }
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
            if ((key == Keys.Up || key == Keys.Down) && !ctrl && !shift && Lines != null && Lines(key == Keys.Up ? -1 : 1)) return true;
            switch (key)
            {
                case Keys.Home: case Keys.Up: Move(0, shift); return true;
                case Keys.End: case Keys.Down: Move(text.Length, shift); return true;
                case Keys.Back: Delete(false, ctrl); return true;
                case Keys.Delete:
                    if (shift && !ctrl) { CopyOut(true); return true; }
                    Delete(true, ctrl); return true;
                case Keys.Enter: if (Submitted != null) Submitted(); return true;
                case Keys.Escape:
                    if (EscClears && text.Length > 0) { Text = ""; Edited(); return true; }
                    try { if (Cancelled != null) Cancelled(); } finally { if (Leave != null) Leave(); } return true;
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
        public void Char(char c)
        {
            char first = high;
            high = '\0';
            if (char.IsHighSurrogate(c)) { high = c; return; }
            if (char.IsLowSurrogate(c)) { if (first != '\0') Insert(new string(new[] { first, c })); return; }
            if (!char.IsControl(c)) Insert(c.ToString());
        }

        /// <summary>Puts text in place of the selection: typed, pasted, or finished by an input method.</summary>
        public void Insert(string s)
        {
            s = Clean(s);
            int from = SelectionStart, len = SelectionLength, room = MaxLength - (text.Length - len);
            WasCut = s.Length > room;
            if (WasCut) s = Cut(s, room);
            if (s.Length == 0 && len == 0) { if (WasCut && Changed != null) Changed(); return; }      // nothing went in: still to be told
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
            WasCut = false;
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
        string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new System.Text.StringBuilder(s.Length);
            s = s.Replace("\r\n", "\n");
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (KeepBreaks && (c == '\n' || c == '\r')) sb.Append('\n');
                else if (c == '\n' || c == '\r' || c == '\t') sb.Append(' ');
                else if (char.IsHighSurrogate(c)) { if (i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) sb.Append(c).Append(s[++i]); }
                else if (!char.IsLowSurrogate(c) && !char.IsControl(c)) sb.Append(c);       // half an emoji is nothing
            }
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

        /// <summary>Letter for letter the text, with a sign for a break.</summary>
        string Drawn { get { return KeepBreaks ? text.Replace('\n', '\u21B5') : text; } }

        /// <summary>Width of the first letters of the text.</summary>
        float WidthTo(int letters, Font f)
        {
            if (letters <= 0) return 0;
            if (measured != text || measuredSize != f.Size) { widths.Clear(); measured = text; measuredSize = f.Size; }
            float w;
            if (!widths.TryGetValue(letters, out w)) widths[letters] = w = WidthOf(Drawn.Substring(0, letters), f);
            return w;
        }

        void DropPicture() { if (picture != null) picture.Dispose(); picture = null; pictureOf = null; }

        Rectangle Inner(Rectangle r, float k) { int p = IslandLayout.S(Pad, k); return new Rectangle(r.X + p, r.Y, Math.Max(1, r.Width - 2 * p), r.Height); }

        /// <summary>Puts the caret where the mouse is.</summary>
        internal void PointAt(int x, Rectangle r, float k, bool keep)
        {
            var box = Inner(r, k);
            bool rtl = RightToLeft;
            float want = rtl ? box.Right + view - x : x - box.X + view;
            // Halving finds the letter in a few steps, also in a long text
            var starts = new System.Collections.Generic.List<int>(StringInfo.ParseCombiningCharacters(text)) { text.Length };
            using (var f = Face(k))
            {
                int lo = 0, hi = starts.Count - 1;
                while (hi - lo > 1) { int mid = (lo + hi) / 2; if (WidthTo(starts[mid], f) <= want) lo = mid; else hi = mid; }
                Move(want - WidthTo(starts[lo], f) <= WidthTo(starts[hi], f) - want ? starts[lo] : starts[hi], keep);
            }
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
                float all = WidthTo(text.Length, f), at = WidthTo(caret, f), w = box.Width - 1;
                if (!Focused) view = 0;
                else { if (at - view > w) view = at - w; if (at < view) view = at; view = Math.Max(0, Math.Min(view, Math.Max(0, all - w))); }
                Func<float, float> place = v => rtl ? box.Right + view - v : box.X - view + v;
                float line = Size * c.K * 1.34f, y = r.Y + (r.Height - line) / 2;
                var st = c.G.Save();
                c.G.SetClip(new Rectangle(box.X - 1, box.Y, box.Width + 2, box.Height), CombineMode.Intersect);
                if (Focused && SelectionLength > 0)
                {
                    float a = place(WidthTo(SelectionStart, f)), b = place(WidthTo(SelectionStart + SelectionLength, f));
                    c.Fill(new RectangleF(Math.Min(a, b), y, Math.Abs(b - a), line), Color.FromArgb(110, c.Accent), 3);
                }
                if (text.Length > 0)
                {
                    string s = rtl ? "\u202B" + Drawn + "\u202C" : Drawn;
                    float x = rtl ? place(all) : place(0);
                    if (pictureOf != s || pictureSize != f.Size)
                    {
                        int iw;
                        DropPicture();
                        picture = EmojiText.NeedsColor(text) ? EmojiText.Render(s, f.Size, 400, IslandCanvas.White(240), 0, out iw) : null;
                        pictureOf = s; pictureSize = f.Size;
                    }
                    if (picture != null) c.G.DrawImageUnscaled(picture, (int)Math.Round(x - 2), (int)Math.Round(y - 2));
                    else using (var br = new SolidBrush(IslandCanvas.White(240))) using (var sf = new StringFormat(StringFormat.GenericTypographic)) { sf.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces; c.G.DrawString(s, f, br, x, y, sf); }
                }
                c.G.Restore(st);
                float cx = place(at);
                CaretAt = new Rectangle((int)cx, (int)y, Math.Max(1, c.S(1.4f)), (int)line);
                if (!Focused) { DropPicture(); return; }
                int blink = Math.Max(200, SystemInformation.CaretBlinkTime);        // -1: it does not blink
                int ms = unchecked(Environment.TickCount - blinkFrom);
                bool steady = SystemInformation.CaretBlinkTime <= 0;
                if (steady || ms / blink % 2 == 0) using (var br = new SolidBrush(Color.White)) c.G.FillRectangle(br, CaretAt);
                if (!steady) c.Again(blink - ms % blink);
            }
        }
    }
}
