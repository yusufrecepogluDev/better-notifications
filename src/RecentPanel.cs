using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;

namespace BetterNotifications
{
    /// <summary>The island's page of recent notifications, to read them after their cards are gone. See Recent.</summary>
    sealed class RecentPanel : IslandPanel
    {
        public const int RowId = 1, DropId = 2, ClearId = 3, EmptyId = 4, AboveId = 5;
        const int Shown = 5, High = 44, Top = 28, LongestText = 200;

        Recent store;
        CardContent content = CardContent.Sender;
        bool started, listening, hide, held;       // held: the mouse is over the page
        bool atTop = true;                          // where the user left the list
        Recent.Entry anchor;                        // the first row on screen
        int first, laid = Shown;           // laid: rows on screen, fewer on a low one

        public RecentPanel() : this(Recent.Shared) { }
        public RecentPanel(Recent store) { this.store = store; }

        public override Glyph Glyph { get { return Glyph.Bell; } }

        /// <summary>A bell, with a dot while there is something that was not looked at.</summary>
        public override void DrawIcon(Graphics g, RectangleF r, Color c)
        {
            IslandIcons.Draw(g, Glyph.Bell, r, c, false, false);
            if (!store.Unread) return;
            float d = r.Width * .38f;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var br = new SolidBrush(Color.FromArgb(c.A, 255, 92, 82))) g.FillEllipse(br, Lang.RightToLeft ? r.X - d * .2f : r.Right - d * .8f, r.Y - d * .2f, d, d);
        }

        public override void Start() { started = true; store.On = true; }
        public override void SettingsChanged(Settings s) { content = s.Content; hide = s.HideFromCapture; store.Sift(s); }
        public override void Opened() { Listen(true); ToTop(); }
        public override void Closed() { Listen(false); ToTop(); held = false; }
        public override bool NothingToShow { get { return store.Rows.Count == 0; } }

        void ToTop() { first = 0; atTop = true; anchor = null; }

        public override void MouseOver(bool over)
        {
            held = over;
            if (over || !atTop || first == 0) return;
            ToTop();
            OnChanged();
        }
        public override void Dispose()
        {
            Listen(false);
            if (started) store.On = false;       // switched off, or the app ends
        }

        void Listen(bool on)
        {
            if (on == listening) return;
            listening = on;
            if (on) store.Changed += More; else store.Changed -= More;
        }

        // Under the mouse, or scrolled away from the top: what is on screen stays where it is
        void More()
        {
            if (held || !atTop)
            {
                int i = store.Rows.IndexOf(anchor);
                if (i >= 0) first = i;
            }
            OnChanged();
        }

        /// <summary>Names and faces, only where the card would show them now.</summary>
        bool Names { get { return content != CardContent.AppOnly && (!hide || Host.CaptureProtected); } }

        /// <summary>Only while the page is on screen: the ages move on.</summary>
        public override int TickMs { get { return 15000; } }

        public override float Build(PanelLayout l)
        {
            int count = store.Rows.Count;
            if (count == 0) { ToTop(); l.Text(EmptyId, 0, 0, 0, PanelLayout.Width, High); return High; }
            float clear = IslandCanvas.TextWidth(Lang.T("island.notifications.clear"), IslandCanvas.Small, false, l.K) / l.K + 20;
            clear = Math.Min(PanelLayout.Width, clear);
            l.Add(ClearId, 0, PanelLayout.Width - clear, 0, clear, 22);
            laid = Math.Max(1, Math.Min(Shown, (int)((l.MostHeight - Top) / High)));
            if (!held && atTop) first = 0;
            first = Math.Max(0, Math.Min(first, held ? count - 1 : count - Math.Min(count, laid)));
            int n = Math.Min(laid, count - first);
            anchor = store.Rows[first];
            if (first == 0 && IsOpen) store.Look();      // the newest is in sight
            int above = 0;
            for (int i = 0; i < first; i++) if (store.IsNew(store.Rows[i])) above++;
            if (above > 0) l.Text(AboveId, 0, 0, 0, 60, 22).Tag = above;
            for (int i = 0; i < n; i++)
            {
                var e = store.Rows[first + i];
                float y = Top + i * High;
                l.Add(RowId, i, 0, y, PanelLayout.Width, High).Tag = e;
                l.Add(DropId, i, PanelLayout.Width - 28, y + (High - 24) / 2, 24, 24).Tag = e;      // after the row: found first
            }
            return Top + n * High;
        }

        /// <summary>The two lines of a row: what the card would have said, each as one line.</summary>
        public void Words(Recent.Entry e, out string head, out string line)
        {
            int count = e.Toast.Count;
            e.Toast.Count = 1;      // a row is one message
            OverlayForm.CardText(e.Toast, content, Names, out head, out line);
            e.Toast.Count = count;
            if (e.Toast.Kind == ToastKind.Call && line == Lang.T("card.call")) line = Lang.T("card.new");      // it does not ring any more
            head = OneLine(head);
            line = OneLine(line);
        }

        static string OneLine(string s)
        {
            s = s.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
            if (s.Length <= LongestText * 2) return s;
            var cuts = StringInfo.ParseCombiningCharacters(s);
            int i = cuts.Length - 1;
            while (i > 0 && cuts[i] > LongestText * 2) i--;
            return s.Substring(0, cuts[i]) + "\u2026";      // far more than fits; never half an emoji
        }

        public override void Draw(IslandCanvas c, PanelLayout l)
        {
            foreach (var it in l.Items)
            {
                var e = it.Tag as Recent.Entry;
                switch (it.Id)
                {
                    case EmptyId: c.Label(Lang.T("island.notifications.empty"), it.Rect, IslandCanvas.Body, false, 170, true); break;
                    case ClearId:
                        if (c.Lit(it)) c.Plate(it.Rect, 32, 8);
                        c.Label(Lang.T("island.notifications.clear"), it.Rect, IslandCanvas.Small, false, c.Lit(it) ? 240 : 170, true);
                        break;
                    case RowId: Row(c, it, e); break;
                    case AboveId: c.Label("\u2191 " + it.Tag, it.Rect, IslandCanvas.Small, true, 235); break;
                    case DropId: Cross(c, it); break;
                }
            }
        }

        void Row(IslandCanvas c, Item it, Recent.Entry e)
        {
            c.Row(it);
            string head, line, age = store.Age(e);
            Words(e, out head, out line);
            Rectangle text;
            var box = c.Lead(it.Rect, 30, 28, out text);
            var t = e.Toast;
            bool names = Names;
            if (names) store.Load(e);
            var icon = t.AppId.Length > 0 ? AppCatalog.IconOf(t.AppId) : null;
            var mode = c.G.InterpolationMode;
            c.G.InterpolationMode = InterpolationMode.HighQualityBicubic;
            if (!names && icon != null) c.G.DrawImage(icon, box);
            else
            {
                Avatars.Draw(c.G, box, names ? e.Picture : null, names ? head : t.Source);
                int mark = c.S(14);
                if (icon != null) c.G.DrawImage(icon, c.Rtl ? box.X - c.S(3) : box.Right - mark + c.S(3), box.Bottom - mark + c.S(2), mark, mark);
            }
            c.G.InterpolationMode = mode;

            var top = new Rectangle(text.X, it.Rect.Y + c.S(5), text.Width, c.S(18));
            int used = (int)Math.Ceiling(IslandCanvas.TextWidth(age, IslandCanvas.Small, false, c.K)) + c.S(8);
            c.LabelEnd(age, top, IslandCanvas.Small, false, 140);
            c.Label(head, new Rectangle(c.Rtl ? top.X + used : top.X, top.Y, top.Width - used, top.Height), IslandCanvas.Body, true, 240);
            c.Label(line, new Rectangle(text.X, it.Rect.Y + c.S(23), text.Width, c.S(16)), 12, false, 180);
        }

        static void Cross(IslandCanvas c, Item it)
        {
            if (c.Lit(it)) c.Plate(it.Rect, 40, 8);
            var r = c.Middle(it.Rect, 8);
            var mode = c.G.SmoothingMode;
            c.G.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(IslandCanvas.White(c.Lit(it) ? 240 : 110), Math.Max(1.2f, 1.3f * c.K)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                c.G.DrawLine(pen, r.Left, r.Top, r.Right, r.Bottom);
                c.G.DrawLine(pen, r.Right, r.Top, r.Left, r.Bottom);
            }
            c.G.SmoothingMode = mode;
        }

        public override void Click(Item it)
        {
            var e = it.Tag as Recent.Entry;
            if (it.Id == ClearId) { store.Clear(); OnChanged(); return; }
            if (e == null || !store.Rows.Contains(e)) return;
            if (it.Id != RowId) { store.Remove(e); OnChanged(); return; }
            CloseIsland();
            store.Open(e.Toast);       // the row goes if that opens something
        }

        public override bool Wheel(Item it, int steps)
        {
            if (!Scroll(ref first, store.Rows.Count, laid, steps)) return false;
            atTop = first == 0;
            anchor = store.Rows[first];
            return true;
        }

        // ------------------------------------------------------------------ pictures and tests

        public override string[] Scenes { get { return new[] { "", "sender", "long", "empty" }; } }

        public override void Fake(string scene)
        {
            long now = 100L * 86400000;
            store = new Recent { On = true, Clock = () => now, Pictures = Face };
            content = scene == "sender" ? CardContent.Sender : CardContent.Message;
            hide = false;
            ToTop();
            if (scene == "empty") return;
            if (scene == "long")
            {
                Made("Alexandra Maria Konstantinopoulou-Whitfield and the whole weekend crew", "", "This message is much longer than one line of the island can ever hold, so it has to be cut", 40);
                Made("Weekend \U0001F3D5\uFE0F\U0001F525 planning", "Ece", "\U0001F600\U0001F600\U0001F389 see you there \U0001F44D\U0001F3FD\U0001F468\u200D\U0001F469\u200D\U0001F467 \U0001F600\U0001F600\U0001F600\U0001F600\U0001F600\U0001F600\U0001F600\U0001F600\U0001F600", 3900);
                Made("\u0633\u0627\u0631\u0629", "", "\u0647\u0644 \u0633\u062A\u0623\u062A\u064A \u063A\u062F\u064B\u0627 \u0625\u0644\u0649 \u0627\u0644\u0627\u062C\u062A\u0645\u0627\u0639\u061F \u0627\u0644\u0645\u0648\u0639\u062F \u0641\u064A \u0627\u0644\u0633\u0627\u0639\u0629 \u0627\u0644\u062B\u0627\u0645\u0646\u0629 \u0645\u0633\u0627\u0621\u064B", 90000);
                store.Look();
                return;
            }
            Made("Selin", "", "Missed voice call", 200000, ToastKind.Call);
            Made("Kerem", "", "I sent you the photos", 11000);
            Made("Raid night", "Mert", "ready in ten?", 3600);
            Made("Ada Kaya", "", "Are we still on for tonight?", 700);
            Made("Deniz", "", "On my way \U0001F697", 320);
            Made("Ece", "", "Thank you!", 20);
            store.Look();
        }

        void Made(string who, string sender, string body, int secondsAgo, ToastKind kind = ToastKind.Direct)
        {
            store.Add(new Toast { AppId = AppCatalog.WhatsAppId, AppName = "WhatsApp", Title = who, Sender = sender, Body = body, Kind = sender.Length > 0 ? ToastKind.Group : kind, AgeSeconds = secondsAgo });
        }

        /// <summary>A drawn face for some of the made-up people; the others get initials.</summary>
        static Bitmap Face(Toast t)
        {
            if (t.Title != "Deniz" && t.Title != "Raid night") return null;
            var b = new Bitmap(96, 96);
            using (var g = Graphics.FromImage(b))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var br = new LinearGradientBrush(new Rectangle(0, 0, 96, 96), t.Title == "Deniz" ? Color.FromArgb(250, 170, 90) : Color.FromArgb(80, 190, 160), Color.FromArgb(70, 60, 130), 60f)) g.FillRectangle(br, 0, 0, 96, 96);
                using (var br = new SolidBrush(Color.FromArgb(120, 255, 255, 255))) { g.FillEllipse(br, 30, 18, 36, 36); g.FillEllipse(br, 16, 58, 64, 60); }
            }
            return b;
        }
    }
}
