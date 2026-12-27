using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;

namespace BetterNotifications
{
    /// <summary>
    /// The page "weather": a box to type a city into until one is chosen, then now and the next days. Its height never
    /// changes, so an answer that comes late moves nothing under the mouse.
    /// </summary>
    sealed class WeatherPanel : IslandPanel
    {
        public const int Box = 1, Result = 2, Status = 3, Change = 4, Forget = 5, Back = 6, Title = 7, Current = 8, Day = 9, Credit = 10, Age = 11, Setup = 12, Again = 13;
        public const float Height = 212;
        const float Top = 36, Row = 30, Foot = 192;
        public const string CreditUrl = "https://open-meteo.com/";

        WeatherService source;
        readonly Action<string> open;
        public readonly IslandTextField Field = new IslandTextField { MaxLength = 80 };
        bool changing;                  // the box is shown although there is a place
        string shown;                   // what can be clicked as it was laid out last, and since when
        TimeSpan moved;
        TimeSpan? held;                 // the box has just taken the place of the pencil or Forget: since when
        // what the pictures show
        WeatherPlace fakePlace;
        Forecast fakeForecast;
        WeatherPlace[] fakeFound;
        string fake;
        internal TimeSpan? FakeAge;

        public WeatherPanel() : this(null, TrayApp.Open) { }

        public WeatherPanel(WeatherService source, Action<string> open)
        {
            this.open = open;
            Field.Hint = Lang.T("wx.city");
            Field.Changed += () => { if (source != null) source.DropSearch(); OnChanged(); };
            Field.Submitted += () => { if (source != null) source.Search(Field.Text); OnChanged(); };
            Use(source);
        }

        void Use(WeatherService s)
        {
            if (source != null) source.Changed -= OnChanged;
            source = s;
            if (source != null) source.Changed += OnChanged;
        }

        public override Glyph Glyph { get { return Glyph.Sun; } }
        public override void DrawIcon(Graphics g, RectangleF r, Color c) { WeatherIcons.Draw(g, WeatherIcon.Partly, r, c); }
        public override void Start() { if (source == null) Use(WeatherService.Current); }
        public override void Dispose() { if (source != null) source.Leave(); Use(null); }
        public override bool NothingToShow { get { return Place == null; } }

        public override void SettingsChanged(Settings s)
        {
            Field.Hint = Lang.T("wx.city");
            if (IsOpen && source != null) source.Refresh();
        }

        public override void Opened() { if (source != null) source.Refresh(); }

        public override void Closed()
        {
            changing = false;
            shown = null;
            held = null;
            Field.Text = "";
            if (source != null) source.Leave();
        }

        /// <summary>A forecast on screen says how old it is.</summary>
        public override int TickMs
        {
            get
            {
                int age = source != null && source.Forecast != null ? 30000 : 0;
                // and once more when the box or "try again" takes clicks again
                var wait = Held;
                if (wait == TimeSpan.Zero && !Searcher && Online && Failed && !Loading && source != null) wait = source.RetryIn;
                if (wait == TimeSpan.Zero) return age;
                int ms = (int)Math.Ceiling(wait.TotalMilliseconds);
                return age > 0 ? Math.Min(age, ms) : ms;
            }
        }
        public override void Tick() { OnChanged(); }

        /// <summary>How much longer the box takes no click.</summary>
        TimeSpan Held { get { var left = held == null || source == null ? TimeSpan.Zero : held.Value + SettleTime - source.Uptime; return left > TimeSpan.Zero ? left : TimeSpan.Zero; } }
        bool CanRetry { get { return source == null || source.RetryIn == TimeSpan.Zero; } }
        WeatherPlace Place { get { return fake != null ? fakePlace : source == null ? null : source.Place; } }
        Forecast Answer { get { return fake != null ? fakeForecast : source == null ? null : source.Forecast; } }
        WeatherPlace[] Found { get { return fake != null ? fakeFound : source == null ? null : source.Found; } }
        bool Online { get { return fake != null ? fake != "off" && fake != "offold" : Net.Enabled; } }
        bool Searching { get { return fake != null ? fake == "searching" : source != null && source.Searching; } }
        bool SearchFailed { get { return fake != null ? fake == "searchfailed" : source != null && source.SearchFailed; } }
        bool Loading { get { return fake != null ? fake == "loading" : source != null && source.Loading; } }
        bool Failed { get { return fake != null ? fake == "failed" || fake == "noweather" : source != null && source.Failed; } }
        TimeSpan Old { get { return fake != null ? FakeAge ?? TimeSpan.FromMinutes(fake == "failed" ? 190 : 12) : source.Age; } }
        bool Searcher { get { return Place == null || changing; } }

        // ------------------------------------------------------------------ layout

        public override float Build(PanelLayout l)
        {
            float w = PanelLayout.Width;
            var place = Place;
            var found = Found;
            string now = (Searcher ? "search " : "place ") + Online + (found == null || !Searcher ? 0 : found.GetHashCode()) + (place == null ? "" : place.Name + place.Lat + " " + place.Lon);
            if (shown != null && shown != now && source != null) moved = source.Uptime;
            shown = now;

            l.Add(Credit, 0, w - 104, Foot, 104, 20);
            if (Searcher)
            {
                if (place != null) l.Add(Back, 0, w - 30, 2, 28, 28);
                if (!Online) Offline(l);
                else
                {
                    // the second press of a double click must not take the keyboard
                    l.Field(Box, Field, 0, 0, place != null ? w - 36 : w, 32).Enabled = Held == TimeSpan.Zero;
                    if (found != null && found.Length > 0)
                        for (int i = 0; i < found.Length && i < WeatherData.Results; i++) l.Add(Result, i, 0, Top + i * Row, w, Row).Tag = found[i];
                    else l.Text(Status, 0, 0, Top, w, 120);
                }
                return Height;
            }
            l.Text(Title, 0, 0, 0, w - 64, 32);
            l.Add(Forget, 0, w - 58, 2, 28, 28);         // not where Back is on the other view
            l.Add(Change, 0, w - 28, 2, 28, 28);
            var f = Answer;
            if (f == null)
            {
                if (!Online) Offline(l);
                else
                {
                    l.Text(Status, 0, 0, Top, w, 120);
                    if (Failed && !Loading) l.Add(Again, 0, (w - 180) / 2, Top + 80, 180, 32).Enabled = CanRetry;
                }
                return Height;
            }
            l.Text(Current, 0, 0, Top, w, 64);
            for (int i = 0; i < f.Days.Length; i++) l.Text(Day, i, i * w / f.Days.Length, 104, w / f.Days.Length, 82);
            if (!Online) l.Add(Setup, 1, 0, Foot, w - 110, 20);
            else if (Failed && !Loading) l.Add(Again, 1, 0, Foot, w - 110, 20).Enabled = CanRetry;
            else l.Text(Age, 0, 0, Foot, w - 110, 20);
            return Height;
        }

        /// <summary>The internet is off: says so, and the way to the switch.</summary>
        void Offline(PanelLayout l)
        {
            l.Text(Status, 0, 0, Top, PanelLayout.Width, 60);
            l.Add(Setup, 0, (PanelLayout.Width - 180) / 2, Top + 68, 180, 32);
        }

        // ------------------------------------------------------------------ drawing

        static CultureInfo Culture()
        {
            try { return CultureInfo.GetCultureInfo(Lang.Code); }
            catch (CultureNotFoundException) { return CultureInfo.CurrentCulture; }
        }

        static string Degrees(double t) { return ((int)Math.Round(t, MidpointRounding.AwayFromZero)).ToString(CultureInfo.InvariantCulture) + "°"; }

        static string Words(int code)
        {
            return Lang.T("wx." + (code == 0 ? "clear" : code == 1 ? "mostlyclear" : code == 2 ? "partly" : code == 3 ? "cloudy" : code < 50 ? "fog" : code < 56 ? "drizzle"
                : code < 58 || code == 66 || code == 67 ? "freezing" : code < 66 ? "rain" : code < 78 ? "snow" : code < 83 ? "showers" : code < 87 ? "snowshowers" : "thunder"));
        }

        string Since()
        {
            var t = Old;
            return t < TimeSpan.FromMinutes(1) ? Lang.T("wx.age.now") : t < TimeSpan.FromHours(1) ? Lang.T("wx.age.min", (int)t.TotalMinutes)
                : t < TimeSpan.FromDays(1) ? Lang.T("wx.age.hour", (int)t.TotalHours) : Lang.T("wx.age.day", (int)t.TotalDays);
        }

        /// <summary>Under the forecast.</summary>
        internal string Footer() { return !Online ? Lang.T("wx.offage", Since()) : Failed && !Loading ? Lang.T("wx.again", Since()) : Since(); }

        internal string Said()
        {
            if (!Online) return Lang.T("wx.off");
            if (!Searcher) return Loading ? Lang.T("wx.loading") : Lang.T("wx.none");
            if (Searching) return Lang.T("wx.searching");
            // Enter only reaches the box while it has the keyboard
            if (SearchFailed) return Lang.T(Field.Focused ? "wx.searchfailed" : "wx.searchclick");
            return Found != null ? Lang.T("wx.nomatch") : Lang.T(Field.Focused ? "wx.enter" : "wx.click");
        }

        public override void Draw(IslandCanvas c, PanelLayout l)
        {
            var f = Answer;
            foreach (var it in l.Items)
            {
                var r = it.Rect;
                switch (it.Id)
                {
                    case Box: c.Field(it); break;
                    case Status: c.Label(Said(), r, IslandCanvas.Body, false, 150, true); break;
                    case Setup:
                        if (it.Index == 0) { c.Plate(r, c.Lit(it) ? 52 : 28, 9); c.Label(Lang.T("wx.settings"), r, 12.5f, true, 235, true); }
                        else c.Label(Footer(), r, IslandCanvas.Small, false, c.Lit(it) ? 240 : 170);
                        break;
                    case Again:
                        // grey while it would do nothing
                        if (it.Index == 0) { c.Plate(r, c.Lit(it) ? 52 : it.Enabled ? 28 : 12, 9); c.Label(Lang.T("wx.retry"), r, 12.5f, true, it.Enabled ? 235 : 90, true); }
                        else c.Label(Footer(), r, IslandCanvas.Small, false, c.Lit(it) ? 240 : it.Enabled ? 190 : 100);
                        break;
                    case Result:
                        var p = (WeatherPlace)it.Tag;
                        c.Row(it);
                        int name = (int)Math.Min(r.Width * .55f, IslandCanvas.TextWidth(p.Name, IslandCanvas.Body, true, c.K) + c.S(2));
                        int pad = c.S(10), rest = r.Width - name - 3 * pad;
                        c.Label(p.Name, new Rectangle(c.Rtl ? r.Right - pad - name : r.X + pad, r.Y, name, r.Height), IslandCanvas.Body, true, 235);
                        c.Label(p.Area, new Rectangle(c.Rtl ? r.X + pad : r.X + 2 * pad + name, r.Y, rest, r.Height), IslandCanvas.Small, false, 140);
                        break;
                    case Title:
                        var place = Place;
                        c.Label(place.Name, new Rectangle(r.X, r.Y, r.Width, c.S(18)), 14, true, 240);
                        c.Label(place.Area, new Rectangle(r.X, r.Y + c.S(17), r.Width, c.S(15)), IslandCanvas.Small, false, 130);
                        break;
                    case Change: c.Quiet(it, Glyph.Pencil, 14); break;
                    case Forget: case Back: Cross(c, it); break;
                    case Current: DrawNow(c, r, f); break;
                    case Day: DrawDay(c, r, f, it.Index); break;
                    case Age: c.Label(Footer(), r, IslandCanvas.Small, false, 130); break;
                    case Credit:
                        if (c.Lit(it)) c.Plate(r, 26, 6);
                        c.Label("Open-Meteo.com", r, 10.5f, false, c.Lit(it) ? 230 : 110, true);
                        break;
                }
            }
        }

        static void DrawNow(IslandCanvas c, Rectangle r, Forecast f)
        {
            // from the start of the row: picture, temperature, then what the sky does
            Func<float, float, Rectangle> part = (x, w) => new Rectangle(c.Rtl ? r.Right - c.S(x + w) : r.X + c.S(x), r.Y, c.S(w), r.Height);
            WeatherIcons.Draw(c.G, WeatherIcons.Of(f.Code, f.Day), c.Middle(part(2, 48), 44), IslandCanvas.White(235));
            c.Label(Degrees(f.Temp) + (f.Fahrenheit ? "F" : "C"), part(56, 96), 30, true, 245);
            var text = part(158, PanelLayout.Width - 158);
            c.Label(Words(f.Code), new Rectangle(text.X, r.Y + c.S(5), text.Width, c.S(20)), 14, true, 235);
            // the marks keep "-8°" and "14 km/h" in their own order between right-to-left words
            c.Label(Lang.T("wx.feels", "\u200E" + Degrees(f.Feels) + "\u200E"), new Rectangle(text.X, r.Y + c.S(25), text.Width, c.S(17)), IslandCanvas.Small, false, 160);
            c.Label(Lang.T("wx.wind", "\u200E" + (int)Math.Round(f.Wind) + " " + (f.Mph ? "mph" : "km/h") + "\u200E"), new Rectangle(text.X, r.Y + c.S(42), text.Width, c.S(17)), IslandCanvas.Small, false, 160);
        }

        static void DrawDay(IslandCanvas c, Rectangle r, Forecast f, int i)
        {
            var d = f.Days[i];
            c.Plate(new Rectangle(r.X + c.S(2), r.Y, r.Width - c.S(4), r.Height), 14, 8);
            c.Label(Culture().DateTimeFormat.GetAbbreviatedDayName(d.Date.DayOfWeek), new Rectangle(r.X, r.Y + c.S(3), r.Width, c.S(16)), IslandCanvas.Small, true, 200, true);
            WeatherIcons.Draw(c.G, WeatherIcons.Of(d.Code, true), c.Middle(new Rectangle(r.X, r.Y + c.S(20), r.Width, c.S(24)), 22), IslandCanvas.White(225));
            // the high first, where reading starts
            int half = r.Width / 2 - c.S(3);
            var first = new Rectangle(c.Rtl ? r.X + r.Width / 2 : r.X + c.S(3), r.Y + c.S(47), half, c.S(17));
            var second = new Rectangle(c.Rtl ? r.X + c.S(3) : r.X + r.Width / 2, first.Y, half, first.Height);
            c.Label(Degrees(d.High), first, 12.5f, true, 240, true);
            c.Label(Degrees(d.Low), second, 12.5f, false, 140, true);
            var rain = new Rectangle(r.X, r.Y + c.S(63), r.Width, c.S(16));
            string chance = d.Rain < 0 ? "–" : d.Rain.ToString(CultureInfo.InvariantCulture) + "%";
            float tw = IslandCanvas.TextWidth(chance, IslandCanvas.Small, false, c.K), dw = c.S(10), x0 = rain.X + (rain.Width - tw - dw - c.S(2)) / 2;
            WeatherIcons.Drop(c.G, new RectangleF(x0, rain.Y + c.S(3), dw, dw), IslandCanvas.White(d.Rain > 0 ? 170 : 80));
            c.Label(chance, new Rectangle((int)(x0 + dw + c.S(2)), rain.Y, (int)Math.Ceiling(tw) + c.S(2), rain.Height), IslandCanvas.Small, false, d.Rain > 0 ? 190 : 100);
        }

        static void Cross(IslandCanvas c, Item it)
        {
            if (c.Lit(it)) c.Plate(it.Rect, 32, 8);
            var m = c.Middle(it.Rect, 10);
            using (var pen = new Pen(IslandCanvas.White(c.Lit(it) ? 240 : 150), Math.Max(1.3f, 1.4f * c.K)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                c.G.DrawLine(pen, m.X, m.Y, m.Right, m.Bottom);
                c.G.DrawLine(pen, m.Right, m.Y, m.X, m.Bottom);
            }
        }

        // ------------------------------------------------------------------ input

        public override void Click(Item it)
        {
            if (it == null) return;
            if (it.Id == Credit) { open(CreditUrl); CloseIsland(); return; }
            if (it.Id == Setup) { OpenSettings("general"); return; }
            if (source == null || source.Uptime - moved < SettleTime) return;      // what is there has only just appeared
            switch (it.Id)
            {
                case Change: changing = true; held = source.Uptime; Field.Text = ""; source.DropSearch(); break;
                case Back: changing = false; Field.Text = ""; source.DropSearch(); break;
                case Forget: changing = false; held = source.Uptime; Field.Text = ""; source.Forget(); break;
                case Again: source.Retry(); break;
                case Result:
                    var p = it.Tag as WeatherPlace;
                    if (source.Found == null || Array.IndexOf(source.Found, p) < 0) return;       // of an older search
                    changing = false;
                    Field.Text = "";
                    source.Choose(p);
                    source.Refresh();
                    break;
            }
            OnChanged();
        }

        // ------------------------------------------------------------------ pictures

        public override string[] Scenes { get { return new[] { "nocity", "searching", "results", "nomatch", "weather", "night", "loading", "failed", "off", "searchfailed", "offold", "noweather" }; } }

        public override void Fake(string scene)
        {
            fake = scene;
            fakePlace = null; fakeForecast = null; fakeFound = null; changing = false;
            Field.Hint = Lang.T("wx.city");
            bool tr = Lang.Code == "tr", ar = Lang.Code == "ar";
            string city = tr ? "Ankara" : ar ? "القاهرة" : "Springfield", country = tr ? "Türkiye" : ar ? "مصر" : "United States";
            Field.Text = scene == "searching" || scene == "results" || scene == "searchfailed" ? city : scene == "nomatch" ? "Qwxz" : "";
            if (scene == "results")
                fakeFound = new[]
                {
                    new WeatherPlace(city, country, 1, 1), new WeatherPlace(city, "Illinois, United States", 2, 2), new WeatherPlace(city, "Missouri, United States", 3, 3),
                    new WeatherPlace(city, "Massachusetts, United States", 4, 4), new WeatherPlace(city + " Gardens", "A very long region name that does not fit, Country", 5, 5),
                };
            if (scene == "nomatch") fakeFound = new WeatherPlace[0];
            if (scene == "nocity" || scene == "searching" || scene == "results" || scene == "nomatch" || scene == "searchfailed") return;
            fakePlace = new WeatherPlace(city, country, 1, 1);
            if (scene == "loading" || scene == "off" || scene == "noweather") return;
            bool night = scene == "night";
            int[] codes = { night ? 0 : 2, 61, 95, 71, 45 };
            fakeForecast = new Forecast { Temp = night ? -3.4 : 21.6, Feels = night ? -8 : 20.4, Wind = 14, Code = codes[0], Day = !night, Days = new WeatherDay[5] };
            for (int i = 0; i < 5; i++)
                fakeForecast.Days[i] = new WeatherDay { Date = new DateTime(2030, 3, 14).AddDays(i), Code = i == 0 ? (night ? 0 : 1) : codes[i], High = night ? -1 - i : 24 - 3 * i, Low = night ? -9 - i : 12 - 3 * i, Rain = new[] { 0, 80, 65, 40, -1 }[i] };
        }
    }

    enum WeatherIcon { Sun, Moon, Partly, PartlyNight, Cloud, Fog, Drizzle, Rain, Snow, Thunder }

    /// <summary>The skies, drawn as lines like the other pictures on the island.</summary>
    static class WeatherIcons
    {
        public static WeatherIcon Of(int code, bool day)
        {
            return code <= 1 ? day ? WeatherIcon.Sun : WeatherIcon.Moon : code == 2 ? day ? WeatherIcon.Partly : WeatherIcon.PartlyNight : code == 3 ? WeatherIcon.Cloud
                : code < 50 ? WeatherIcon.Fog : code < 58 ? WeatherIcon.Drizzle : code < 68 ? WeatherIcon.Rain : code < 78 ? WeatherIcon.Snow
                : code < 83 ? WeatherIcon.Rain : code < 87 ? WeatherIcon.Snow : WeatherIcon.Thunder;
        }

        /// <summary>A raindrop, for the chance of rain.</summary>
        public static void Drop(Graphics g, RectangleF r, Color c)
        {
            using (var br = new SolidBrush(c))
            using (var path = new GraphicsPath())
            {
                float x = r.X + r.Width / 2, w = r.Width * .34f, cy = r.Y + r.Height * .66f;
                path.AddBezier(x, r.Y, x, r.Y + r.Height * .2f, x + w, r.Y + r.Height * .45f, x + w, cy);
                path.AddArc(x - w, cy - w, 2 * w, 2 * w, 0, 180);
                path.AddBezier(x - w, cy, x - w, r.Y + r.Height * .45f, x, r.Y + r.Height * .2f, x, r.Y);
                var mode = g.SmoothingMode;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.FillPath(br, path);
                g.SmoothingMode = mode;
            }
        }

        public static void Draw(Graphics g, WeatherIcon icon, RectangleF r, Color c)
        {
            var state = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(c, Math.Max(1.3f, r.Width * .075f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            using (var br = new SolidBrush(c))
            {
                Func<float, float, PointF> p = (x, y) => new PointF(r.X + r.Width * x, r.Y + r.Height * y);
                switch (icon)
                {
                    case WeatherIcon.Sun: Sun(g, pen, r, .5f, .5f, 1f); break;
                    case WeatherIcon.Moon: Moon(g, pen, r, .5f, .5f, 1f); break;
                    case WeatherIcon.Partly:
                    case WeatherIcon.PartlyNight:
                        var sky = g.Save();
                        using (var cloud = CloudPath(r, .06f, .14f, .86f))
                        {
                            g.SetClip(cloud, CombineMode.Exclude);       // the sun or moon is behind the cloud
                            if (icon == WeatherIcon.Partly) Sun(g, pen, r, .66f, .36f, .68f); else Moon(g, pen, r, .68f, .34f, .62f);
                            g.Restore(sky);
                            g.DrawPath(pen, cloud);
                        }
                        break;
                    case WeatherIcon.Cloud: using (var cloud = CloudPath(r, .02f, 0, 1f)) g.DrawPath(pen, cloud); break;
                    case WeatherIcon.Fog:
                        using (var cloud = CloudPath(r, .06f, -.14f, .88f)) g.DrawPath(pen, cloud);
                        g.DrawLine(pen, p(.14f, .76f), p(.86f, .76f));
                        g.DrawLine(pen, p(.24f, .92f), p(.76f, .92f));
                        break;
                    default:
                        using (var cloud = CloudPath(r, .06f, -.14f, .88f)) g.DrawPath(pen, cloud);
                        if (icon == WeatherIcon.Drizzle)
                            foreach (var at in new[] { p(.3f, .76f), p(.5f, .9f), p(.7f, .76f) }) { float d = r.Width * .09f; g.FillEllipse(br, at.X - d / 2, at.Y - d / 2, d, d); }
                        else if (icon == WeatherIcon.Rain)
                            foreach (float x in new[] { .34f, .54f, .74f }) g.DrawLine(pen, p(x, .74f), p(x - .1f, .94f));
                        else if (icon == WeatherIcon.Snow)
                            foreach (var at in new[] { new[] { .3f, .82f }, new[] { .66f, .82f }, new[] { .48f, .94f } })
                                for (int i = 0; i < 3; i++)
                                {
                                    double a = i * Math.PI / 3;
                                    float dx = (float)Math.Cos(a) * .07f, dy = (float)Math.Sin(a) * .07f;
                                    using (var thin = new Pen(c, pen.Width * .6f) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawLine(thin, p(at[0] - dx, at[1] - dy), p(at[0] + dx, at[1] + dy));
                                }
                        else g.FillPolygon(br, new[] { p(.54f, .6f), p(.32f, .83f), p(.48f, .83f), p(.4f, 1f), p(.7f, .73f), p(.52f, .73f), p(.64f, .6f) });
                        break;
                }
            }
            g.Restore(state);
        }

        static void Sun(Graphics g, Pen pen, RectangleF r, float x, float y, float size)
        {
            float cx = r.X + r.Width * x, cy = r.Y + r.Height * y, s = r.Width * size;
            g.DrawEllipse(pen, cx - .19f * s, cy - .19f * s, .38f * s, .38f * s);
            for (int i = 0; i < 8; i++)
            {
                float dx = (float)Math.Cos(i * Math.PI / 4), dy = (float)Math.Sin(i * Math.PI / 4);
                g.DrawLine(pen, cx + .33f * s * dx, cy + .33f * s * dy, cx + .45f * s * dx, cy + .45f * s * dy);
            }
        }

        static void Moon(Graphics g, Pen pen, RectangleF r, float x, float y, float size)
        {
            float cx = r.X + r.Width * x, cy = r.Y + r.Height * y, s = r.Width * size;
            using (var path = new GraphicsPath())
            {
                path.AddArc(cx - .36f * s, cy - .36f * s, .72f * s, .72f * s, -20, 260);
                path.AddBezier(cx - .18f * s, cy - .312f * s, cx - .26f * s, cy + .06f * s, cx + .06f * s, cy + .24f * s, cx + .338f * s, cy - .123f * s);
                path.CloseFigure();
                g.DrawPath(pen, path);
            }
        }

        /// <summary>A flat-bottomed cloud of three bumps.</summary>
        static GraphicsPath CloudPath(RectangleF r, float x, float y, float size)
        {
            var path = new GraphicsPath();
            Func<float, float, float, float, RectangleF> box = (bx, by, bw, bh) => new RectangleF(r.X + r.Width * (x + bx * size), r.Y + r.Height * (y + by * size), r.Width * bw * size, r.Height * bh * size);
            path.AddArc(box(.02f, .46f, .34f, .34f), 90, 180);
            path.AddArc(box(.19f, .24f, .46f, .46f), 180, 118);
            path.AddArc(box(.54f, .38f, .40f, .42f), 250, 200);
            path.CloseFigure();
            return path;
        }
    }
}
