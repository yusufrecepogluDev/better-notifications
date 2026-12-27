using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;

namespace BetterNotifications
{
    /// <summary>
    /// The page "weather": a box to type a city into until one is chosen, then now and the next days. It is only as tall as
    /// what it shows. The buttons of a place stay where they are; whatever else moves takes no click for a moment (since).
    /// </summary>
    sealed class WeatherPanel : IslandPanel
    {
        public const int Box = 1, Result = 2, Status = 3, Change = 4, Forget = 5, Back = 6, Title = 7, Current = 8, Day = 9, Credit = 10, Age = 11, Setup = 12, Again = 13, Air = 14;
        /// <summary>Heights of the whole page: with the weather, and with only the box.</summary>
        public const float Height = 126, BoxHeight = 54;
        internal const float Side = 64, Named = 42, NamedGap = 10, TempSize = 24;      // of the first line: the buttons, where the temperature starts, and up to the name
        const float Top = 36, Row = 25, Line = 18, CreditWidth = 88;
        public const string CreditUrl = "https://open-meteo.com/";

        WeatherService source;
        readonly Action<string> open;
        public readonly IslandTextField Field = new IslandTextField { MaxLength = 80 };
        bool changing;                  // the box is shown although there is a place
        TimeSpan? held;                 // the box has just taken the place of the pencil or Forget: since when
        WeatherPlace[] seen;            // the last answer that was looked at
        int marked;                     // the row of it that Enter chooses
        float listHeight, keep;         // keep: a row far down was clicked; a page that shrank at once would leave the mouse outside, and the island would close
        /// <summary>What can be clicked, where, and since when it is there: what has only just come takes no click.</summary>
        Dictionary<int, Spot> since;
        sealed class Spot { public Rectangle Rect; public object Tag; public TimeSpan From; }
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
            Field.Changed += () => { if (this.source != null) this.source.DropSearch(); OnChanged(); };
            Field.Submitted += Enter;
            Field.Lines = Mark;
            Use(source);
        }

        void Use(WeatherService s)
        {
            if (source != null) source.Changed -= News;
            source = s;
            if (source != null) source.Changed += News;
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
            since = null;
            held = null;
            keep = 0;
            Field.Text = "";
            if (source != null) source.Leave();
        }

        public override void MouseOver(bool over) { if (!over && keep > 0) { keep = 0; OnChanged(); } }

        /// <summary>A forecast on screen says how old it is; and once more when the box or "try again" takes clicks again, or an answer is overdue.</summary>
        public override int TickMs
        {
            get
            {
                if (source == null) return 0;
                double ms = source.Forecast != null ? 30000 : 0;
                Action<TimeSpan> sooner = t => { double x = Math.Max(1, Math.Ceiling(t.TotalMilliseconds)); if (ms == 0 || x < ms) ms = x; };
                if (Held > TimeSpan.Zero) sooner(Held);
                if (!Searcher && Online && Failed && !Loading && source.RetryIn > TimeSpan.Zero) sooner(source.RetryIn);
                if (source.LateIn != null) sooner(source.LateIn.Value);
                return (int)ms;
            }
        }
        public override void Tick() { if (source != null) source.GiveUp(); OnChanged(); }

        /// <summary>How much longer the box takes no click.</summary>
        TimeSpan Held { get { var left = held == null || source == null ? TimeSpan.Zero : held.Value + SettleTime - source.Uptime; return left > TimeSpan.Zero ? left : TimeSpan.Zero; } }
        bool CanRetry { get { return source == null || source.RetryIn == TimeSpan.Zero; } }
        WeatherPlace Place { get { return fake != null ? fakePlace : source == null ? null : source.Place; } }
        Forecast Answer { get { return fake != null ? fakeForecast : source == null ? null : source.Forecast; } }
        WeatherPlace[] Found { get { return fake != null ? fakeFound : source == null ? null : source.Found; } }
        bool Online { get { return fake != null ? !fake.StartsWith("off") : Net.Enabled; } }
        bool Searching { get { return fake != null ? fake == "searching" : source != null && source.Searching; } }
        bool SearchFailed { get { return fake != null ? fake == "searchfailed" : source != null && source.SearchFailed; } }
        bool Loading { get { return fake != null ? fake == "loading" : source != null && source.Loading; } }
        bool Failed { get { return fake != null ? fake == "failed" || fake == "noweather" : source != null && source.Failed; } }
        TimeSpan Old { get { return fake != null ? FakeAge ?? TimeSpan.FromMinutes(fake == "failed" ? 190 : 12) : source.Age; } }
        bool Searcher { get { return Place == null || changing; } }

        // ------------------------------------------------------------------ layout

        public override float Build(PanelLayout l)
        {
            float h = Searcher ? BuildSearch(l) : BuildPlace(l);
            if (source != null)
            {
                var next = new Dictionary<int, Spot>();
                foreach (var it in l.Items)
                {
                    if (it.Quiet) continue;
                    int key = it.Id * 100 + it.Index;
                    Spot was = null;
                    if (since != null && since.TryGetValue(key, out was) && (was.Rect != it.Rect || !Equals(was.Tag, it.Tag))) was = null;
                    next[key] = was ?? new Spot { Rect = it.Rect, Tag = it.Tag, From = since == null ? source.Uptime - SettleTime : source.Uptime };
                }
                since = next;
            }
            return Math.Max(h, keep);
        }

        float BuildSearch(PanelLayout l)
        {
            float w = PanelLayout.Width;
            bool back = Place != null;
            if (back) l.Add(Back, 0, w - 30, 1, 28, 28);
            if (!Online)
            {
                l.Text(Status, 0, 0, 0, back ? w - 36 : w, 28);
                return Foot(l, 32, Setup);
            }
            // the second press of a double click must not take the keyboard
            l.Field(Box, Field, 0, 0, back ? w - 36 : w, 30).Enabled = Held == TimeSpan.Zero;
            var found = Found;
            if (found == null || found.Length == 0)
            {
                l.Text(Status, 0, 0, Top, w - CreditWidth - 4, Line);
                l.Add(Credit, 0, w - CreditWidth, Top, CreditWidth, Line);
                return BoxHeight;
            }
            int n = Math.Min(found.Length, WeatherData.Results);
            for (int i = 0; i < n; i++) l.Add(Result, i, 0, Top - 2 + i * Row, w, Row).Tag = found[i];
            l.Add(Credit, 0, w - CreditWidth, Top + n * Row, CreditWidth, Line);
            return listHeight = Top + n * Row + Line;
        }

        float BuildPlace(PanelLayout l)
        {
            float w = PanelLayout.Width;
            var f = Answer;
            l.Text(Title, 0, 0, 0, w - Side, 40);
            l.Add(Forget, 0, w - 58, 6, 28, 28);         // not where Back is on the other view
            l.Add(Change, 0, w - 28, 6, 28, 28);
            if (f == null)
            {
                l.Text(Status, 0, 0, 21, w - Side, 17);
                if (!Online) return Foot(l, 46, Setup);
                if (Failed && !Loading) return Foot(l, 46, Again);
                for (int i = 0; i < WeatherData.Days; i++) l.Text(Day, i, i * w / WeatherData.Days, 62, w / WeatherData.Days, 42);     // where the days will be, so that nothing jumps when they come
                l.Add(Credit, 0, w - CreditWidth, Height - Line, CreditWidth, Line);
                return Height;
            }
            l.Text(Current, 0, 0, 0, w - Side, 40);
            l.Text(Air, 0, 0, 42, w, 16);
            for (int i = 0; i < f.Days.Length; i++) l.Text(Day, i, i * w / f.Days.Length, 62, w / f.Days.Length, 42);
            float wide = w - CreditWidth - 4;
            if (!Online) l.Add(Setup, 1, 0, Height - Line, wide, Line);
            else if (Failed && !Loading) l.Add(Again, 1, 0, Height - Line, wide, Line).Enabled = CanRetry;
            else l.Text(Age, 0, 0, Height - Line, wide, Line);
            l.Add(Credit, 0, w - CreditWidth, Height - Line, CreditWidth, Line);
            return Height;
        }

        /// <summary>The last line without a forecast: what can be done about it, and the credit.</summary>
        float Foot(PanelLayout l, float y, int button)
        {
            l.Add(button, 0, 0, y, 170, 24).Enabled = button != Again || CanRetry;
            l.Add(Credit, 0, PanelLayout.Width - CreditWidth, y + 3, CreditWidth, Line);
            return y + 24;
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

        /// <summary>A part of a rectangle, in units from where reading starts.</summary>
        static Rectangle Part(IslandCanvas c, Rectangle r, float x, float y, float w, float h) { return new Rectangle(c.Rtl ? r.Right - c.S(x + w) : r.X + c.S(x), r.Y + c.S(y), c.S(w), c.S(h)); }

        static string Temperature(Forecast f) { return Degrees(f.Temp) + (f.Fahrenheit ? "F" : "C"); }

        public override void Draw(IslandCanvas c, PanelLayout l)
        {
            var f = Answer;
            foreach (var it in l.Items)
            {
                var r = it.Rect;
                switch (it.Id)
                {
                    case Box: c.Field(it); break;
                    case Status:
                        if (Searcher && !Online) c.Label(Said(), r, IslandCanvas.Body, false, 190);
                        else c.Label(Said(), r, IslandCanvas.Small, false, Searcher && (SearchFailed || Found != null) ? 215 : 150);      // what went wrong is to be seen
                        break;
                    case Setup:
                        if (it.Index == 0) { c.Plate(r, c.Lit(it) ? 52 : 28, 8); c.Label(Lang.T("wx.settings"), r, 12, true, 235, true); }
                        else c.Label(Footer(), r, IslandCanvas.Small, false, c.Lit(it) ? 240 : 170);
                        break;
                    case Again:
                        // grey while it would do nothing
                        if (it.Index == 0) { c.Plate(r, c.Lit(it) ? 52 : it.Enabled ? 28 : 12, 8); c.Label(Lang.T("wx.retry"), r, 12, true, it.Enabled ? 235 : 90, true); }
                        else c.Label(Footer(), r, IslandCanvas.Small, false, c.Lit(it) ? 240 : it.Enabled ? 190 : 100);
                        break;
                    case Result:
                        var p = (WeatherPlace)it.Tag;
                        // Enter only reaches the box while it has the keyboard
                        if (it.Index == marked && (Field.Focused || fake != null)) c.Plate(r, 34, 8); else c.Row(it);
                        int name = (int)Math.Min(r.Width * .55f, IslandCanvas.TextWidth(p.Name, IslandCanvas.Body, true, c.K) + c.S(2));
                        int pad = c.S(10), rest = r.Width - name - 3 * pad;
                        c.Label(p.Name, new Rectangle(c.Rtl ? r.Right - pad - name : r.X + pad, r.Y, name, r.Height), IslandCanvas.Body, true, 235);
                        c.Label(p.Area, new Rectangle(c.Rtl ? r.X + pad : r.X + 2 * pad + name, r.Y, rest, r.Height), IslandCanvas.Small, false, 140);
                        break;
                    case Title: DrawTitle(c, r, f); break;
                    case Change: c.Quiet(it, Glyph.Pencil, 14); break;
                    case Forget: case Back: Cross(c, it); break;
                    case Current:
                        WeatherIcons.Draw(c.G, WeatherIcons.Of(f.Code, f.Day), c.Middle(Part(c, r, 0, 0, 36, 40), 34), IslandCanvas.White(235));
                        c.Label(Temperature(f), Part(c, r, Named, 0, 90, 40), TempSize, true, 245);
                        break;
                    case Air: DrawAir(c, r, f); break;
                    case Day: DrawDay(c, r, f, it.Index); break;
                    case Age: c.Label(Footer(), r, IslandCanvas.Small, false, 130); break;
                    case Credit:
                        if (c.Lit(it)) c.Plate(r, 26, 6);
                        c.Label("Open-Meteo.com", r, 10.5f, false, c.Lit(it) ? 230 : 110, true);
                        break;
                }
            }
        }

        /// <summary>The city, after the temperature if there is one, and under it what the sky does.</summary>
        void DrawTitle(IslandCanvas c, Rectangle r, Forecast f)
        {
            var place = Place;
            float x = f == null ? 0 : Named + NamedGap + IslandCanvas.TextWidth(Temperature(f), TempSize, true, c.K) / c.K, w = r.Width / c.K - x;
            float name = Math.Min(w, IslandCanvas.TextWidth(place.Name, 14, true, c.K) / c.K + 2);
            c.Label(place.Name, Part(c, r, x, 2, name, 18), 14, true, 240);
            if (w - name > 40) c.Label(place.Area, Part(c, r, x + name + 7, 3, w - name - 7, 18), IslandCanvas.Small, false, 130);
            if (f != null) c.Label(Words(f.Code), Part(c, r, x, 21, w, 17), IslandCanvas.Small, false, 190);
        }

        /// <summary>One quiet line: how it feels, the wind, and at the far end the chance of rain today.</summary>
        static void DrawAir(IslandCanvas c, Rectangle r, Forecast f)
        {
            // the marks keep "-8°" and "14 km/h" in their own order between right-to-left words
            string feels = Lang.T("wx.feels", "\u200E" + Degrees(f.Feels) + "\u200E"), wind = Lang.T("wx.wind", "\u200E" + (int)Math.Round(f.Wind) + " " + (f.Mph ? "mph" : "km/h") + "\u200E");
            c.Label(feels + "  ·  " + wind, Part(c, r, 2, 0, PanelLayout.Width - 52, 16), IslandCanvas.Small, false, 160);
            int rain = f.Days[0].Rain;
            if (rain < 0) return;
            string chance = "\u200E" + rain.ToString(CultureInfo.InvariantCulture) + "%";
            float tw = IslandCanvas.TextWidth(chance, IslandCanvas.Small, false, c.K) / c.K + 1;
            c.Label(chance, Part(c, r, PanelLayout.Width - 2 - tw, 0, tw, 16), IslandCanvas.Small, false, 160);
            WeatherIcons.Drop(c.G, c.Middle(Part(c, r, PanelLayout.Width - 15 - tw, 0, 11, 16), 10), IslandCanvas.White(rain > 0 ? 160 : 80));
        }

        static void DrawDay(IslandCanvas c, Rectangle r, Forecast f, int i)
        {
            c.Plate(new Rectangle(r.X + c.S(2), r.Y, r.Width - c.S(4), r.Height), f == null ? 8 : 14, 8);
            if (f == null) return;
            var d = f.Days[i];
            string name = Culture().DateTimeFormat.GetAbbreviatedDayName(d.Date.DayOfWeek);
            // the day and its sky side by side, as one thing in the middle
            float all = r.Width / c.K, tw = Math.Min(all - 26, IslandCanvas.TextWidth(name, 11, true, c.K) / c.K + 1), x = (all - tw - 21) / 2;
            c.Label(name, Part(c, r, x, 3, tw, 18), 11, true, 200);
            WeatherIcons.Draw(c.G, WeatherIcons.Of(d.Code, true), c.Middle(Part(c, r, x + tw + 4, 3, 17, 18), 17), IslandCanvas.White(225));
            // the high first, where reading starts
            c.Label(Degrees(d.High), Part(c, r, 3, 22, all / 2 - 3, 16), 12, true, 240, true);
            c.Label(Degrees(d.Low), Part(c, r, all / 2, 22, all / 2 - 3, 16), 12, false, 140, true);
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

        /// <summary>
        /// Enter in the box: searches, or chooses the marked row of what was found. While a search is on its way it does nothing,
        /// so that pressing it again does not start all over. A key that is only held down does not come here (IslandFocus.Down).
        /// </summary>
        void Enter()
        {
            if (source == null || !Searcher) return;
            if (source.Found != null && source.Found.Length > 0) Choose(source.Found[Math.Min(marked, source.Found.Length - 1)]);
            else if (!source.Searching) source.Search(Field.Text);
            OnChanged();
        }

        /// <summary>Up and down in the box move the mark.</summary>
        bool Mark(int by)
        {
            var found = Found;
            if (!Searcher || found == null || found.Length == 0) return false;
            marked = Math.Max(0, Math.Min(found.Length - 1, marked + by));
            OnChanged();
            return true;
        }

        /// <summary>The engine has something new. If a search leaves no doubt which place was meant, that is it.</summary>
        void News()
        {
            var found = source.Found;
            if (found != seen)
            {
                seen = found; marked = 0;
                var only = IsOpen && Searcher ? WeatherData.Meant(found, Field.Text) : null;
                if (only != null) Choose(only);
            }
            OnChanged();
        }

        void Choose(WeatherPlace p)
        {
            changing = false;
            Field.Text = "";
            source.Choose(p);
            source.Refresh();
        }

        /// <summary>It has only just come to where it is: the click may have been meant for what was there before.</summary>
        bool Fresh(Item it)
        {
            Spot s;
            return since != null && since.TryGetValue(it.Id * 100 + it.Index, out s) && source.Uptime - s.From < SettleTime;
        }

        public override void Click(Item it)
        {
            if (it == null || source != null && Fresh(it)) return;
            if (it.Id == Credit) { open(CreditUrl); CloseIsland(); return; }
            if (it.Id == Setup) { OpenSettings("general"); return; }
            if (source == null) return;
            switch (it.Id)
            {
                case Change: keep = 0; changing = true; held = source.Uptime; Field.Text = ""; source.DropSearch(); break;
                case Back: changing = false; Field.Text = ""; source.DropSearch(); break;
                case Forget: keep = 0; changing = false; held = source.Uptime; Field.Text = ""; source.Forget(); break;
                case Again: source.Retry(); break;
                case Result:
                    var p = it.Tag as WeatherPlace;
                    if (source.Found == null || Array.IndexOf(source.Found, p) < 0) return;       // of an older search
                    keep = listHeight;
                    Choose(p);
                    break;
            }
            OnChanged();
        }

        // ------------------------------------------------------------------ pictures

        public override string[] Scenes { get { return new[] { "nocity", "searching", "results", "nomatch", "weather", "night", "loading", "failed", "off", "searchfailed", "offold", "noweather", "offnocity" }; } }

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
            if (scene == "nocity" || scene == "searching" || scene == "results" || scene == "nomatch" || scene == "searchfailed" || scene == "offnocity") return;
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
