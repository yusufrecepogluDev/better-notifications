using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;

namespace BetterNotifications
{
    /// <summary>
    /// The page "quick": the switches one would otherwise open Windows' settings for. It shows only what was read back.
    /// What the computer has is arranged when the page opens and is not rearranged under the mouse.
    /// </summary>
    sealed class QuickPanel : IslandPanel
    {
        public const int Tile = 1, Link = 2, Level = 3, LevelIcon = 4, Chip = 5, AwakeTitle = 6, Action = 7, PowerKey = 8, Percent = 9;
        public const int Wifi = 0, Bluetooth = 1, Dark = 2, Mic = 3, Alerts = 4;       // tiles
        const float Gap = 6, TileHeight = 62, LevelRow = 28;
        static readonly TimeSpan ArmedFor = TimeSpan.FromSeconds(5);
        static readonly string[] Links = { "ms-settings:nightlight", "ms-settings:notifications", "ms-settings:network-airplanemode" };
        static readonly string[] LinkKeys = { "quick.night", "quick.dnd", "quick.airplane" };
        static readonly int[] Minutes = { 0, 30, 60, 120, -1 };

        /// <summary>What there is room for on the page.</summary>
        sealed class Shape
        {
            public bool Wifi, Bluetooth, Mic, Volume, Airplane, Sleep;
            public List<int> Screens = new List<int>();
            public override string ToString() { return "" + Wifi + Bluetooth + Mic + Volume + Airplane + Sleep + string.Join(",", Screens); }
        }

        QuickService source;
        Shape shape;
        bool mouseOver;
        TimeSpan moved = TimeSpan.FromDays(-1);
        readonly string[] said = new string[5];
        readonly TimeSpan[] changed = new TimeSpan[5];
        QuickAct? armed;
        TimeSpan armedAt;               // the last click or press on the key that asks
        bool counts;                    // the press now held came after a full pause
        int? dragged;                   // the slider that is held
        PanelLayout last;

        public QuickPanel() { }
        public QuickPanel(QuickService source) { Use(source); ForgetTimes(); }

        void Use(QuickService s)
        {
            if (source != null) source.Changed -= OnChanged;
            source = s;
            if (source != null) source.Changed += OnChanged;
        }

        void ForgetTimes()
        {
            moved = TimeSpan.FromDays(-1);
            for (int i = 0; i < 5; i++) { said[i] = null; changed[i] = TimeSpan.FromDays(-1); }
        }

        public override void DrawIcon(Graphics g, RectangleF r, Color c) { QuickIcons.Draw(g, QuickIcon.Sliders, r, c); }
        public override void Start() { if (source == null) Use(QuickService.Current); }
        public override void Dispose() { if (source != null) source.Close(); Use(null); }
        public override void Opened() { if (source != null) source.Open(); }

        public override void Closed()
        {
            armed = null; counts = false; dragged = null; shape = null; mouseOver = false; last = null;
            ForgetTimes();
            if (source != null) source.Close();
        }

        public override void MouseOver(bool over)
        {
            mouseOver = over;
            if (!over) OnChanged();       // what had to wait is arranged now
        }

        TimeSpan Now { get { return source == null ? TimeSpan.Zero : source.Uptime; } }
        bool Settled(TimeSpan since) { return Now - since >= SettleTime; }
        internal QuickAct? Armed { get { return armed; } }

        public override int TickMs
        {
            get
            {
                if (!IsOpen || source == null) return 0;
                int ms = source.FailWait();
                Action<TimeSpan> also = t => { int m = (int)Math.Ceiling(t.TotalMilliseconds); if (m > 0 && (ms == 0 || m < ms)) ms = m; };
                if (armed != null) also(armedAt + ArmedFor - Now);
                if (source.AwakeMinutes > 0) also(TimeSpan.FromSeconds(30));
                return ms;
            }
        }

        public override void Tick()
        {
            if (armed != null && Now - armedAt >= ArmedFor) armed = null;
            OnChanged();
        }

        // ------------------------------------------------------------------ what is there

        Shape Present()
        {
            var s = source;
            var p = new Shape
            {
                Wifi = !s.RadiosKnown || s.Wifi.Present,
                Bluetooth = !s.RadiosKnown || s.Bluetooth.Present,
                Mic = !s.Mic.Known || s.Mic.Present,
                Volume = !s.Out.Known || s.Out.Present,
                Sleep = s.ShowSleep,
            };
            p.Airplane = p.Wifi || p.Bluetooth;
            p.Screens.AddRange(s.Screens());
            // one place while nobody has answered
            if (p.Screens.Count == 0 && !(s.LightsKnown[0] && s.LightsKnown[1])) p.Screens.Add(0);
            return p;
        }

        void Arrange()
        {
            string before = shape == null ? null : shape.ToString();
            if (shape == null || !mouseOver && dragged == null) shape = Present();
            else
            {
                // under the mouse only an empty place is filled
                var free = source.Screens().Where(t => !shape.Screens.Contains(t)).ToList();
                for (int i = 0; i < shape.Screens.Count && free.Count > 0; i++)
                    if (source.Level(shape.Screens[i]) == null) { shape.Screens[i] = free[0]; free.RemoveAt(0); moved = Now; }
            }
            if (before != null && before != shape.ToString()) moved = Now;
        }

        // ------------------------------------------------------------------ what it says

        internal string State(int tile)
        {
            var s = source;
            switch (tile)
            {
                case Wifi:
                case Bluetooth:
                    bool wifi = tile == Wifi;
                    var r = wifi ? s.Wifi : s.Bluetooth;
                    if (s.RadiosKnown && !r.Present) return Lang.T("quick.none");
                    if (!s.RadiosFresh || (wifi ? s.WifiBusy : s.BluetoothBusy)) return "…";
                    if (s.Failed(wifi ? "wifi" : "bluetooth")) return Lang.T("quick.failed");
                    if (r.Denied) return Lang.T("quick.denied");
                    if (r.Disabled) return Lang.T("quick.disabled");
                    return Lang.T(wifi ? r.On ? "quick.wifi.on" : "quick.wifi.off" : r.On ? "quick.on" : "quick.off");
                case Dark:
                    if (!s.ThemeFresh || s.ThemeBusy) return "…";
                    if (s.Failed("dark")) return Lang.T("quick.failed");
                    if (!s.Theme.Present) return Lang.T("quick.none");
                    return Lang.T(s.Dark ? "quick.on" : s.Theme.AppsDark || s.Theme.WindowsDark ? "quick.partly" : "quick.off");
                case Mic:
                    if (s.Mic.Known && !s.Mic.Present) return Lang.T("quick.none");
                    if (!s.Mic.Fresh || s.MicBusy) return "…";
                    if (s.Failed("mic")) return Lang.T("quick.failed");
                    return Lang.T(s.Mic.Muted ? "quick.muted" : "quick.on");
                default:
                    if (!s.AlertsMuted) return Lang.T("quick.alerts.mute");
                    return s.AlertsUntil == DateTime.MaxValue ? Lang.T("quick.paused") : Lang.T("quick.until", s.AlertsUntil.ToShortTimeString());
            }
        }

        bool Usable(int tile)
        {
            var s = source;
            if (tile == Wifi) return s.RadiosFresh && s.Wifi.Present && !s.Wifi.Disabled && !s.WifiBusy;
            if (tile == Bluetooth) return s.RadiosFresh && s.Bluetooth.Present && !s.Bluetooth.Disabled && !s.BluetoothBusy;
            if (tile == Dark) return s.ThemeFresh && s.Theme.Present && !s.ThemeBusy;
            if (tile == Mic) return s.Mic.Fresh && s.Mic.Present && !s.MicBusy;
            return true;
        }

        /// <summary>Lit: the thing is switched on; for the microphone and the alerts, that it is silenced.</summary>
        bool On(int tile)
        {
            var s = source;
            if (!Usable(tile)) return false;
            return tile == Wifi ? s.Wifi.On && !s.RadiosUnread : tile == Bluetooth ? s.Bluetooth.On && !s.RadiosUnread : tile == Dark ? s.Dark : tile == Mic ? s.Mic.Muted : s.AlertsMuted;
        }

        internal float Shown(int target) { var l = source.Level(target); return l == null ? 0 : l.Shown; }
        internal bool Failed(int target) { return source.Failed(target); }
        internal bool Failed(QuickAct act) { return source.Failed(act); }

        internal string AwakeText()
        {
            if (source.Failed("awake")) return Lang.T("quick.failed");
            int chosen = source.AwakeMinutes;
            if (chosen == 0) return Lang.T("quick.off");
            if (chosen < 0) return Lang.T("quick.awake.forever");
            int m = (int)Math.Ceiling(source.AwakeLeft.TotalMinutes);
            return m < 60 ? Lang.T("quick.awake.min", m) : Lang.T("quick.awake.hour", m / 60, m % 60);
        }

        // ------------------------------------------------------------------ layout

        public override float Build(PanelLayout l)
        {
            last = l;
            if (source == null) return 0;
            Arrange();
            float w = PanelLayout.Width, third = (w - 2 * Gap) / 3, y = 0;
            int col = 0;
            foreach (int t in new[] { Wifi, Bluetooth, Dark, Mic, Alerts })
            {
                if (t == Wifi && !shape.Wifi || t == Bluetooth && !shape.Bluetooth || t == Mic && !shape.Mic) continue;
                int span = t == Wifi ? 2 : 1;       // room to say what it does
                if (col + span > 3) { col = 0; y += TileHeight + Gap; }
                var it = l.Add(Tile, t, col * (third + Gap), y, span * third + (span - 1) * Gap, TileHeight);
                string now = State(t) + On(t);
                if (said[t] != null && said[t] != now) changed[t] = Now;
                said[t] = now;
                it.Tag = now;
                it.Enabled = Usable(t);
                col += span;
            }
            y += TileHeight + 8;

            int links = shape.Airplane ? 3 : 2;
            for (int i = 0; i < links; i++) l.Add(Link, i, i * (w + Gap) / links, y, (w - (links - 1) * Gap) / links, 26);
            y += 32;

            foreach (int t in shape.Screens) y = AddLevel(l, t, y);
            if (shape.Volume) y = AddLevel(l, QuickService.Volume, y);
            if (shape.Mic) y = AddLevel(l, QuickService.MicLevel, y);
            y += 6;

            l.Text(AwakeTitle, 0, 0, y, w, 18);
            y += 20;
            for (int i = 0; i < Minutes.Length; i++) l.Add(Chip, i, i * w / Minutes.Length, y, w / Minutes.Length, 26).Tag = source.AwakeMinutes == Minutes[i];
            y += 34;

            for (int i = 0; i < 3; i++) l.Add(Action, i, i * (third + Gap), y, third, 44);
            y += 44 + Gap;
            int keys = shape.Sleep ? 3 : 2;
            float kw = (w - (keys - 1) * Gap) / keys;
            for (int i = 3 - keys; i < 3; i++)
            {
                var it = l.Add(PowerKey, i, (i - (3 - keys)) * (kw + Gap), y, kw, 44);
                // Never disabled while it waits: an impatient click has to be seen, for it starts the wait again
                it.Tag = armed == (QuickAct)((int)QuickAct.Sleep + i);
            }
            return y + 44;
        }

        float AddLevel(PanelLayout l, int target, float y)
        {
            float w = PanelLayout.Width;
            var level = source.Level(target);
            l.Text(LevelIcon, target + 2, 0, y, 26, LevelRow);
            var it = l.Slider(Level, target + 2, 30, y, w - 30 - 42, LevelRow);
            it.Enabled = level != null && level.Fresh && level.Present;
            l.Text(Percent, target + 2, w - 40, y, 40, LevelRow);
            return y + LevelRow;
        }

        // ------------------------------------------------------------------ drawing

        public override void Draw(IslandCanvas c, PanelLayout l)
        {
            if (source == null) return;
            foreach (var it in l.Items)
            {
                var r = it.Rect;
                switch (it.Id)
                {
                    case Tile: DrawTile(c, it); break;
                    case Link: DrawLink(c, it); break;
                    case Level:
                        var level = source.Level(it.Index - 2);
                        c.Slider(r, level == null || !level.Fresh ? 0 : level.Shown, it.Enabled, c.Lit(it));
                        break;
                    case LevelIcon: DrawLevelIcon(c, r, it.Index - 2); break;
                    case Percent:
                        var of = source.Level(it.Index - 2);
                        string text = of == null || !of.Fresh ? source.LightsKnown[0] && source.LightsKnown[1] && of == null ? "–" : "…"
                            : (int)Math.Round(of.Shown * 100) + "%";
                        // not taken: the true level, marked
                        if (source.Failed(it.Index - 2)) c.Fill(new Rectangle(r.X + c.S(3), r.Y + c.S(5), r.Width - c.S(3), r.Height - c.S(10)), Color.FromArgb(170, IslandIcons.Alert), 7);
                        c.LabelEnd(text, r, IslandCanvas.Small, false, source.Failed(it.Index - 2) ? 250 : 150);
                        break;
                    case AwakeTitle:
                        int half = r.Width * 2 / 5;
                        c.Label(Lang.T("quick.awake"), new Rectangle(c.Rtl ? r.Right - half : r.X, r.Y, half, r.Height), IslandCanvas.Small, true, 200);
                        c.LabelEnd(AwakeText(), new Rectangle(c.Rtl ? r.X : r.X + half, r.Y, r.Width - half, r.Height), IslandCanvas.Small, false, source.AwakeMinutes != 0 ? 230 : 130);
                        break;
                    case Chip:
                        bool on = it.Tag is bool && (bool)it.Tag;
                        var chip = new Rectangle(r.X + c.S(1), r.Y, r.Width - c.S(2), r.Height);
                        c.Plate(chip, on ? 70 : c.Lit(it) ? 40 : 16, 8);
                        c.Label(it.Index == 0 ? Lang.T("quick.off") : it.Index == 4 ? "∞" : Lang.T("quick.for" + Minutes[it.Index]), chip, it.Index == 4 ? 15 : IslandCanvas.Small, on, on ? 250 : 180, true);
                        break;
                    case Action:
                        c.Plate(r, c.Lit(it) ? 40 : 20, 10);
                        var act = (QuickAct)it.Index;
                        Stacked(c, r, it.Index == 0 ? QuickIcon.Lock : it.Index == 1 ? QuickIcon.Snip : QuickIcon.Tasks,
                            source.Failed(act) ? Lang.T("quick.failed") : Lang.T(it.Index == 0 ? "quick.lock" : it.Index == 1 ? "quick.shot" : "quick.tasks"), 235);
                        break;
                    case PowerKey: DrawPower(c, it); break;
                }
            }
        }

        /// <summary>A picture above its name.</summary>
        static void Stacked(IslandCanvas c, Rectangle r, QuickIcon icon, string name, int alpha)
        {
            QuickIcons.Draw(c.G, icon, c.Middle(new Rectangle(r.X, r.Y + c.S(5), r.Width, c.S(18)), 16), IslandCanvas.White(alpha));
            c.Label(name, new Rectangle(r.X + c.S(2), r.Y + c.S(24), r.Width - c.S(4), c.S(17)), IslandCanvas.Small, false, alpha, true);
        }

        void DrawTile(IslandCanvas c, Item it)
        {
            var r = it.Rect;
            bool on = On(it.Index), usable = it.Enabled;
            c.Plate(r, on ? c.Lit(it) ? 78 : 60 : c.Lit(it) ? 40 : usable ? 20 : 12, 12);
            var white = IslandCanvas.White(usable ? 240 : 100);
            var icon = c.Middle(new Rectangle(r.X, r.Y + c.S(5), r.Width, c.S(20)), 17);
            if (it.Index == Mic) IslandIcons.Draw(c.G, Glyph.Mic, icon, white, on, false);
            else if (it.Index == Alerts) IslandIcons.Draw(c.G, Glyph.Bell, icon, white, on, false);
            else QuickIcons.Draw(c.G, it.Index == Wifi ? QuickIcon.Wifi : it.Index == Bluetooth ? QuickIcon.Bluetooth : QuickIcon.Moon, icon, white);
            string name = Lang.T(it.Index == Wifi ? "quick.wifi" : it.Index == Bluetooth ? "quick.bluetooth" : it.Index == Dark ? "quick.dark" : it.Index == Mic ? "quick.mic" : "quick.alerts");
            c.Label(name, new Rectangle(r.X + c.S(3), r.Y + c.S(25), r.Width - c.S(6), c.S(18)), 12.5f, true, usable ? 240 : 110, true);
            c.Label(State(it.Index), new Rectangle(r.X + c.S(3), r.Y + c.S(42), r.Width - c.S(6), c.S(16)), IslandCanvas.Small, false, on ? 220 : usable ? 150 : 90, true);
        }

        /// <summary>No plate, and an arrow out of a window: it leads away and switches nothing.</summary>
        static void DrawLink(IslandCanvas c, Item it)
        {
            var r = it.Rect;
            if (c.Lit(it)) c.Plate(r, 26, 8);
            string name = Lang.T(LinkKeys[it.Index]);
            int mark = c.S(9), space = c.S(4);
            int tw = Math.Min(r.Width - mark - space - c.S(4), (int)Math.Ceiling(IslandCanvas.TextWidth(name, IslandCanvas.Small, false, c.K)) + 1);
            int x = r.X + (r.Width - tw - space - mark) / 2;
            var text = new Rectangle(c.Rtl ? x + mark + space : x, r.Y, tw, r.Height);
            int alpha = c.Lit(it) ? 245 : 180;
            c.Label(name, text, IslandCanvas.Small, false, alpha);
            IslandIcons.Draw(c.G, Glyph.Open, new RectangleF(c.Rtl ? x : x + tw + space, r.Y + (r.Height - mark) / 2f, mark, mark), IslandCanvas.White(alpha), false, false);
        }

        void DrawLevelIcon(IslandCanvas c, Rectangle r, int target)
        {
            var level = source.Level(target);
            bool there = level != null && level.Fresh && level.Present;
            var color = IslandCanvas.White(there ? 220 : 90);
            var at = c.Middle(r, 15);
            if (target == QuickService.Volume) IslandIcons.Draw(c.G, Glyph.Speaker, at, color, there && level.Muted, false);
            else if (target == QuickService.MicLevel) IslandIcons.Draw(c.G, Glyph.Mic, at, color, there && level.Muted, false);
            else
            {
                IslandIcons.Draw(c.G, Glyph.Sun, at, color, false, false);
                // with more screens than one, each has its number
                int place = shape == null ? 0 : shape.Screens.IndexOf(target);
                if (shape != null && shape.Screens.Count > 1)
                    c.Label((place + 1).ToString(), new Rectangle(c.Rtl ? r.X - c.S(2) : r.Right - c.S(7), r.Y + c.S(14), c.S(9), c.S(12)), 9.5f, true, 200, true);
            }
        }

        void DrawPower(IslandCanvas c, Item it)
        {
            var r = it.Rect;
            var act = (QuickAct)((int)QuickAct.Sleep + it.Index);
            string name = Lang.T(it.Index == 0 ? "quick.sleep" : it.Index == 1 ? "quick.restart" : "quick.shutdown");
            if (armed != act && !source.Failed(act))
            {
                c.Plate(r, c.Lit(it) ? 40 : 20, 10);
                Stacked(c, r, it.Index == 0 ? QuickIcon.Sleep : it.Index == 1 ? QuickIcon.Restart : QuickIcon.Power, name, 235);
                return;
            }
            bool asking = armed == act;
            c.Fill(r, Color.FromArgb(asking ? c.Lit(it) ? 210 : 160 : 60, IslandIcons.Alert), 10);
            c.Label(name, new Rectangle(r.X + c.S(2), r.Y + c.S(5), r.Width - c.S(4), c.S(18)), 12.5f, true, 250, true);
            c.Label(Lang.T(asking ? "quick.again" : "quick.failed"), new Rectangle(r.X + c.S(2), r.Y + c.S(23), r.Width - c.S(4), c.S(16)), IslandCanvas.Small, false, 240, true);
        }

        // ------------------------------------------------------------------ input

        /// <summary>The second click counts by when it was pressed, and only after a full pause without any.</summary>
        public override void Press(Item it)
        {
            if (source == null) return;
            // Pressed elsewhere, or the last press that counted was dragged off its key: the question is off
            if (counts || it == null || it.Id != PowerKey)
            {
                counts = false;
                if (armed != null) { armed = null; OnChanged(); }
                if (it == null) return;
            }
            bool again = it.Id == PowerKey && armed == (QuickAct)((int)QuickAct.Sleep + it.Index);
            counts = again && Settled(armedAt) && Settled(moved);
            if (again && !counts) armedAt = Now;
        }

        public override void Click(Item it)
        {
            if (it == null || source == null) return;
            var was = armed;
            bool sure = counts;
            counts = false;
            if (it.Id != PowerKey) armed = null;
            if (!Settled(moved)) { OnChanged(); return; }       // what is there has only just come
            switch (it.Id)
            {
                case Tile:
                    if (!Settled(changed[it.Index])) break;
                    if (it.Index == Wifi || it.Index == Bluetooth)
                    {
                        var r = it.Index == Wifi ? source.Wifi : source.Bluetooth;
                        bool refused = source.RadiosFresh && r.Present && r.Denied;
                        source.ToggleRadio(it.Index == Wifi);
                        if (refused) CloseIsland();
                    }
                    else if (it.Index == Dark) source.ToggleDark();
                    else if (it.Index == Mic) source.ToggleMic();
                    else source.ToggleAlerts();
                    break;
                case Link: source.OpenUri(Links[it.Index]); CloseIsland(); break;
                case Chip: source.SetAwake(Minutes[it.Index]); break;
                case Action:
                    source.Run((QuickAct)it.Index);
                    CloseIsland();
                    break;
                case PowerKey:
                    var act = (QuickAct)((int)QuickAct.Sleep + it.Index);
                    if (was == act && sure && Now - armedAt < ArmedFor) { armed = null; source.Run(act); }
                    else { armed = act; armedAt = Now; }
                    break;
            }
            OnChanged();
        }

        public override void Drag(Item it, Point at, DragStep step)
        {
            if (source == null || last == null || it.Id != Level) return;
            int target = it.Index - 2;
            if (step == DragStep.Start)
            {
                armed = null;
                if (!it.Enabled || !Settled(moved)) return;
                dragged = target;
            }
            if (dragged != target) return;
            source.SetLevel(target, last.SliderValue(it, at), true);
            if (step == DragStep.End) { dragged = null; source.EndDrag(target); }
        }

        public override bool Wheel(Item it, int steps)
        {
            if (source == null || it == null || it.Id != Level || !it.Enabled || !Settled(moved)) return false;
            var level = source.Level(it.Index - 2);
            if (level == null) return false;
            source.SetLevel(it.Index - 2, level.Shown - steps * .05f, false);
            return true;
        }

        // ------------------------------------------------------------------ pictures

        public override string[] Scenes { get { return new[] { "desktop", "laptop", "loading", "failed", "muted" }; } }

        public override void Fake(string scene)
        {
            var s = new QuickService();
            Use(s);
            ForgetTimes();
            shape = null; armed = null;
            if (scene == "loading") return;
            bool desktop = scene == "desktop";
            s.RadiosKnown = s.RadiosFresh = true;
            s.Wifi = new RadioNow { Present = true, On = true };
            s.Bluetooth = new RadioNow { Present = !desktop, On = scene == "laptop" };
            s.Theme = new ThemeNow { Present = true, AppsDark = !desktop, WindowsDark = !desktop };
            s.ThemeFresh = true;
            foreach (var l in new[] { s.Out, s.Mic }) { l.Known = l.Fresh = l.Present = true; l.Read = .62f; }
            s.Mic.Read = .8f;
            s.LightsKnown[0] = s.LightsKnown[1] = true;
            s.Lights[desktop ? 1 : 0].Add(new QuickLevel { Known = true, Present = true, Fresh = true, Read = .45f });
            if (scene == "laptop") s.Lights[1].Add(new QuickLevel { Known = true, Present = true, Fresh = true, Read = .9f });
            if (scene == "laptop") s.FakeAwake(120, TimeSpan.FromMinutes(83));
            if (scene == "failed")
            {
                s.FakeFail("wifi"); s.FakeFail("dark"); s.FakeFail("screen0"); s.FakeFail("awake"); s.FakeFail("actRestart");
                armed = QuickAct.ShutDown; armedAt = TimeSpan.FromDays(-1);
            }
            if (scene == "muted")
            {
                s.Wifi = new RadioNow { Present = true, Denied = true };
                s.Bluetooth = new RadioNow { Present = true, Disabled = true };
                s.Mic.Muted = s.Out.Muted = true;
                s.FakeSleep = false;
                s.FakeAwake(-1, TimeSpan.Zero);
                s.FakeAlerts = true;
            }
        }
    }

    enum QuickIcon { Sliders, Wifi, Bluetooth, Moon, Lock, Snip, Tasks, Sleep, Restart, Power }

    /// <summary>The page's own pictures, drawn as lines like the others on the island.</summary>
    static class QuickIcons
    {
        public static void Draw(Graphics g, QuickIcon icon, RectangleF r, Color c)
        {
            var state = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(c, Math.Max(1.3f, r.Width * .09f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            using (var br = new SolidBrush(c))
            {
                Func<float, float, PointF> p = (x, y) => new PointF(r.X + r.Width * x, r.Y + r.Height * y);
                Func<float, float, float, float, RectangleF> box = (x, y, w, h) => new RectangleF(r.X + r.Width * x, r.Y + r.Height * y, r.Width * w, r.Height * h);
                switch (icon)
                {
                    case QuickIcon.Sliders:
                        float[] knob = { .66f, .32f, .56f };
                        for (int i = 0; i < 3; i++)
                        {
                            float y = .2f + .3f * i;
                            g.DrawLine(pen, p(.08f, y), p(.92f, y));
                            g.FillEllipse(br, box(knob[i] - .11f, y - .11f, .22f, .22f));
                        }
                        break;
                    case QuickIcon.Wifi:
                        g.DrawArc(pen, box(0, .16f, 1f, 1f), 228, 84);
                        g.DrawArc(pen, box(.19f, .37f, .62f, .62f), 228, 84);
                        g.FillEllipse(br, box(.41f, .68f, .18f, .18f));
                        break;
                    case QuickIcon.Bluetooth:
                        g.DrawLines(pen, new[] { p(.26f, .3f), p(.72f, .7f), p(.5f, .92f), p(.5f, .08f), p(.72f, .3f), p(.26f, .7f) });
                        break;
                    case QuickIcon.Moon:
                    case QuickIcon.Sleep:
                        using (var path = new GraphicsPath())
                        {
                            path.AddArc(box(.1f, .1f, .8f, .8f), -20, 260);
                            path.AddBezier(p(.3f, .15f), p(.22f, .56f), p(.55f, .76f), p(.87f, .36f));
                            path.CloseFigure();
                            g.DrawPath(pen, path);
                        }
                        break;
                    case QuickIcon.Lock:
                        using (var body = LayeredForm.Round(box(.16f, .44f, .68f, .48f), r.Width * .1f)) g.DrawPath(pen, body);
                        g.DrawArc(pen, box(.3f, .1f, .4f, .42f), 180, 180);
                        g.DrawLine(pen, p(.3f, .31f), p(.3f, .44f));
                        g.DrawLine(pen, p(.7f, .31f), p(.7f, .44f));
                        break;
                    case QuickIcon.Snip:
                        // the corners of a chosen area
                        g.DrawLines(pen, new[] { p(.1f, .34f), p(.1f, .14f), p(.32f, .14f) });
                        g.DrawLines(pen, new[] { p(.68f, .14f), p(.9f, .14f), p(.9f, .34f) });
                        g.DrawLines(pen, new[] { p(.9f, .66f), p(.9f, .86f), p(.68f, .86f) });
                        g.DrawLines(pen, new[] { p(.32f, .86f), p(.1f, .86f), p(.1f, .66f) });
                        g.DrawEllipse(pen, box(.37f, .37f, .26f, .26f));
                        break;
                    case QuickIcon.Tasks:
                        using (var frame = LayeredForm.Round(box(.08f, .12f, .84f, .76f), r.Width * .1f)) g.DrawPath(pen, frame);
                        g.DrawLines(pen, new[] { p(.2f, .58f), p(.36f, .58f), p(.46f, .34f), p(.58f, .7f), p(.66f, .52f), p(.8f, .52f) });
                        break;
                    case QuickIcon.Restart:
                        g.DrawArc(pen, box(.14f, .14f, .72f, .72f), -60, 300);
                        g.DrawLines(pen, new[] { p(.68f, .02f), p(.68f, .24f), p(.46f, .24f) });
                        break;
                    case QuickIcon.Power:
                        g.DrawArc(pen, box(.12f, .14f, .76f, .76f), -55, 290);
                        g.DrawLine(pen, p(.5f, .06f), p(.5f, .46f));
                        break;
                }
            }
            g.Restore(state);
        }
    }
}
