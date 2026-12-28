using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;

namespace BetterNotifications
{
    /// <summary>The page "weather", with a made-up web and clock: nothing here goes online. All places are made up or large cities.</summary>
    static partial class Tests
    {
        static void WeatherTests()
        {
            string lang = Lang.Code;
            var log = Log.Folder;
            try
            {
                foreach (var test in new Action[] { WeatherParsing, WeatherAddresses, WeatherNothingUntilAsked, WeatherSearchAndChoose, WeatherMeant, WeatherHeights, WeatherFetchRules, WeatherLate, WeatherOff, WeatherRows, WeatherSettings, WeatherInIsland, WeatherKeyboard, WeatherOffline, WeatherFits, WeatherArabicWind, WeatherAgainPause })
                {
                    Lang.Use("en");
                    try { test(); }
                    catch (Exception e) { Eq("", e.GetType().Name + " " + e.StackTrace, test.Method.Name); }      // the others still run
                }
            }
            finally { Lang.Use(lang); }
        }

        const string SearchJson = "{\"results\":[{\"name\":\"Springfield\",\"admin1\":\"Illinois\",\"country\":\"United States\",\"latitude\":39.80172,\"longitude\":-89.64371},"
            + "{\"name\":\"Springfield\",\"country\":\"Canada\",\"latitude\":49.93,\"longitude\":-96.69}],\"generationtime_ms\":0.6}";

        static string ForecastJson(string temp = "21.6", string tempUnit = "\u00B0C", string windUnit = "km/h")
        {
            return "{\"current_units\":{\"temperature_2m\":\"" + tempUnit + "\",\"wind_speed_10m\":\"" + windUnit + "\"},"
                + "\"current\":{\"temperature_2m\":" + temp + ",\"apparent_temperature\":20,\"weather_code\":2,\"is_day\":1,\"wind_speed_10m\":14.2},"
                + "\"daily\":{\"time\":[\"2030-03-14\",\"2030-03-15\",\"2030-03-16\",\"2030-03-17\",\"2030-03-18\"],\"weather_code\":[1,61,95,71,45],"
                + "\"temperature_2m_max\":[24,21,18,15,12],\"temperature_2m_min\":[12,9,6,3,0],\"precipitation_probability_max\":[0,80,65,40,5]}}";
        }

        static Forecast Parsed(string json, bool f = false, bool mph = false) { return WeatherData.ParseForecast(System.Text.Encoding.UTF8.GetBytes(json), f, mph); }
        static WeatherPlace[] Places(string json) { return WeatherData.ParseSearch(System.Text.Encoding.UTF8.GetBytes(json)); }

        static void WeatherParsing()
        {
            var f = Parsed(ForecastJson());
            Eq("21.6 20 14.2 2 True", f.Temp.ToString(System.Globalization.CultureInfo.InvariantCulture) + " " + f.Feels + " " + f.Wind.ToString(System.Globalization.CultureInfo.InvariantCulture) + " " + f.Code + " " + f.Day, "now");
            Eq("5 24 12 80 61", f.Days.Length + " " + f.Days[0].High + " " + f.Days[0].Low + " " + f.Days[1].Rain + " " + f.Days[1].Code, "five days");
            foreach (var bad in new[]
            {
                "", "{}", "<html>", "[1]", "{\"error\":true,\"reason\":\"no\"}",
                ForecastJson().Replace("\"temperature_2m\":21.6,", ""), ForecastJson("null"), ForecastJson("\"21\""), ForecastJson("9999"), ForecastJson("1e999"),
                ForecastJson().Replace("\"weather_code\":2,", "\"weather_code\":4,"), ForecastJson().Replace("\"is_day\":1", "\"is_day\":2"),
                ForecastJson().Replace("[24,21,18,15,12]", "[24,21,18,15]"),
                ForecastJson().Replace("[12,9,6,3,0]", "[30,9,6,3,0]"), ForecastJson().Replace("2030-03-16", "2030-03-19"), ForecastJson().Replace("\"wind_speed_10m\":14.2", "\"wind_speed_10m\":-1"),
                ForecastJson().Substring(0, 200),
            })
                Eq(true, Parsed(bad) == null, "no weather out of: " + (bad.Length > 60 ? bad.Substring(bad.Length - 60) : bad));
            Eq(true, Parsed(ForecastJson(), true, false) == null && Parsed(ForecastJson(), false, true) == null, "other units than asked for are not shown");
            Eq(true, Parsed(ForecastJson("70", "\u00B0F", "mp/h"), true, true) != null, "Fahrenheit and miles");

            var found = Places(SearchJson);
            Eq("2 Springfield|Illinois, United States|39.8|-89.64", found.Length + " " + found[0].Name + "|" + found[0].Area + "|" + WeatherData.Number(found[0].Lat) + "|" + WeatherData.Number(found[0].Lon), "places, rounded to two decimals");
            Eq(0, Places("{\"generationtime_ms\":0.2}").Length, "nothing found");
            Eq(true, Places("{}") == null && Places("") == null && Places("{\"error\":true}") == null && Places("{\"results\":5}") == null
                && Places("{\"results\":[{\"name\":\"x\",\"latitude\":\"1\",\"longitude\":2}]}") == null && Places("{\"results\":[{\"name\":\"x\",\"latitude\":100,\"longitude\":2}]}") == null, "not an answer");
            Eq("a b", new WeatherPlace("a\r\n b\u0000", "", 0, 0).Name, "one line in the settings file");
            var dry = Parsed(ForecastJson().Replace("[0,80,65,40,5]", "[0,80,null,40,5]"));
            Eq("80 -1 40", dry == null ? "no weather" : dry.Days[1].Rain + " " + dry.Days[2].Rain + " " + dry.Days[3].Rain, "a day without a chance of rain is only without that");
        }

        static void WeatherAddresses()
        {
            var p = new WeatherPlace("Springfield", "", 39.80172, -89.6);
            Eq("https://api.open-meteo.com/v1/forecast?latitude=39.8&longitude=-89.6&current=temperature_2m,apparent_temperature,weather_code,is_day,wind_speed_10m&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max&forecast_days=5&timezone=auto",
                WeatherData.ForecastUrl(p, false, false), "the forecast, with nothing of the name");
            Eq(true, WeatherData.ForecastUrl(p, true, true).EndsWith("&temperature_unit=fahrenheit&wind_speed_unit=mph"), "units");
            Eq("https://geocoding-api.open-meteo.com/v1/search?name=New%20York%26x%3D1&count=5&language=tr&format=json", WeatherData.SearchUrl("New York&x=1", "tr"), "the name cannot add parameters");
            Eq("True True False False False True", string.Join(" ", new[] { WeatherData.Fahrenheit("US"), WeatherData.Mph("US"), WeatherData.Fahrenheit("GB"), WeatherData.Fahrenheit("TR"), WeatherData.Mph("TR"), WeatherData.Mph("GB") }), "by region");
        }

        /// <summary>A service and its page, with a clock and a web of our own. Saving goes through real settings text.</summary>
        sealed class Sky : IDisposable
        {
            public readonly FakeWeb Web = new FakeWeb();
            public TimeSpan Time = TimeSpan.FromDays(3);        // the uptime
            readonly Func<int> doubleClick = IslandPanel.DoubleClickTime;
            public Settings Settings = new Settings();
            public readonly WeatherService Service;
            public readonly WeatherPanel Page;
            public readonly FakeIsland Island = new FakeIsland();
            public readonly List<string> Opened = new List<string>();
            public string Region = "TR";
            readonly Queue<Action> ui = new Queue<Action>();       // what the service posts to the UI thread, which is this one
            void Post(Action a) { lock (ui) ui.Enqueue(a); }
            /// <summary>Waits for something to be posted, and runs all of it.</summary>
            public void Pump()
            {
                Until(() => { lock (ui) return ui.Count > 0; }, 2000);
                while (true)
                {
                    Action a;
                    lock (ui) { if (ui.Count == 0) return; a = ui.Dequeue(); }
                    a();
                }
            }

            public Sky(WeatherPlace place = null)
            {
                IslandPanel.DoubleClickTime = () => 500;
                Settings.Weather = place;
                Service = new WeatherService(Post, p => { Settings.Weather = p; Settings = Settings.Parse(Settings.Serialize()); Service.Use(Settings); }, () => Time, () => Region);
                Service.Use(Settings);
                Page = new WeatherPanel(Service, Opened.Add);
                Page.Host = Island;
            }
            public void Open() { Page.IsOpen = true; Page.Opened(); }
            public void Close() { Page.IsOpen = false; Page.Closed(); }
            public void Type(string text) { Page.Field.Text = ""; Page.Field.Insert(text); }
            public void Enter() { Page.Field.Key(System.Windows.Forms.Keys.Enter, false, false); }
            public PanelLayout Lay() { var l = new PanelLayout(1f, false); Page.Build(l); return l; }
            public void Press(int id, int index = 0) { var it = Lay().Find(id, index); Time += TimeSpan.FromSeconds(1); Page.Click(it); }
            public void Reply(string body, int status = 200) { Web.Open[Web.Count - 1].SetResult(FakeWeb.Ok(body, status)); Pump(); }
            public void Dispose() { Page.Dispose(); Service.Dispose(); Web.Dispose(); IslandPanel.DoubleClickTime = doubleClick; }
        }

        sealed class FakeIsland : IIslandHost
        {
            public readonly List<string> Did = new List<string>();
            public Settings Settings { get { return new Settings(); } }
            public void Rebuild(IslandPanel panel) { }
            public void Redraw(IslandPanel panel) { }
            public void CloseIsland() { Did.Add("close"); }
            public void OpenSettings(string page) { Did.Add("settings " + page); }
            public void EndTyping() { }
            public void Post(Action action) { action(); }
            public bool CaptureProtected { get { return true; } }
        }

        static readonly WeatherPlace Town = new WeatherPlace("Springfield", "Illinois", 39.8, -89.64);

        static void WeatherNothingUntilAsked()
        {
            using (var s = new Sky())
            {
                s.Open();
                Eq(true, s.Page.NothingToShow && s.Lay().Find(WeatherPanel.Box) != null && s.Page.TickMs == 0, "no place: a box, nothing ticks");
                s.Type("Spring");
                s.Page.Tick();
                Eq(0, s.Web.Count, "nothing is sent before Enter");
                s.Type("   "); s.Enter();
                Eq(0, s.Web.Count, "nor for an empty box");
                s.Type("Spring"); s.Enter();
                Eq(1, s.Web.Count, "Enter sends");
                var r = s.Web.Asked[0];
                Eq(WeatherData.SearchUrl("Spring", "en") + "|BetterNotifications|10000|262144|null", r.Url + "|" + r.Agent + "|" + r.TotalMs + "|" + r.MaxBytes + "|" + (r.Body ?? "null"), "the request");
            }
        }

        static void WeatherSearchAndChoose()
        {
            using (var s = new Sky())
            {
                s.Open();
                s.Type("Spring"); s.Enter();
                Eq(true, s.Service.Searching && s.Lay().Find(WeatherPanel.Status) != null, "searching, said so");
                s.Reply(SearchJson);
                var l = s.Lay();
                Eq(true, l.Find(WeatherPanel.Result, 1) != null && l.Find(WeatherPanel.Status) == null && s.Settings.Weather == null, "rows, nothing chosen yet");
                s.Type("Springs");
                Eq(true, s.Lay().Find(WeatherPanel.Result) == null, "the box says something else: the rows go");
                s.Type("Spring"); s.Enter(); s.Reply("{\"generationtime_ms\":1}");
                Eq(true, s.Service.Found.Length == 0 && s.Lay().Find(WeatherPanel.Status) != null, "nothing found");
                s.Enter(); s.Reply("oops", 500);
                Eq(true, s.Service.SearchFailed && s.Service.Found == null, "failed");
                s.Enter(); s.Reply(SearchJson);
                s.Press(WeatherPanel.Result, 1);
                var p = s.Settings.Weather;
                Eq("Springfield|Canada|49.93|-96.69", p.Name + "|" + p.Area + "|" + WeatherData.Number(p.Lat) + "|" + WeatherData.Number(p.Lon), "the row clicked is what is saved");
                Eq(true, s.Page.Field.Text == "" && s.Web.Asked[s.Web.Count - 1].Url == WeatherData.ForecastUrl(p, false, false), "and its weather is asked for");
                Eq(true, s.Service.Loading && s.Lay().Find(WeatherPanel.Status) != null && s.Lay().Find(WeatherPanel.Current) == null, "loading");
                s.Reply(ForecastJson());
                Eq(true, s.Lay().Find(WeatherPanel.Current) != null && s.Lay().Find(WeatherPanel.Day, 4) != null && s.Page.TickMs > 0, "shown");

                s.Press(WeatherPanel.Change);
                Eq(true, s.Lay().Find(WeatherPanel.Box) != null && s.Settings.Weather != null, "changing keeps the place");
                s.Press(WeatherPanel.Back);
                Eq(true, s.Lay().Find(WeatherPanel.Current) != null, "back");
                s.Press(WeatherPanel.Forget);
                Eq(true, s.Settings.Weather == null && s.Service.Forecast == null && s.Lay().Find(WeatherPanel.Box) != null, "forgotten, with its weather");
                Eq(false, s.Settings.Serialize().Contains("Weather"), "nothing of it stays in the settings");
            }
        }

        static void WeatherFetchRules()
        {
            using (var s = new Sky(Town))
            {
                Eq(0, s.Web.Count, "nothing until the page is opened");
                s.Open();
                Eq(1, s.Web.Count, "opened: asked");
                s.Reply(ForecastJson());
                s.Time += TimeSpan.FromMinutes(29); s.Page.Tick(); s.Close(); s.Open();
                Eq(1, s.Web.Count, "younger than half an hour");
                s.Time += TimeSpan.FromMinutes(2); s.Page.Tick();
                Eq(1, s.Web.Count, "no timer asks, only opening");
                s.Close(); s.Open();
                Eq(2, s.Web.Count, "older: asked again");
                s.Reply("{}");
                Eq(true, s.Service.Failed && s.Service.Forecast != null && s.Lay().Find(WeatherPanel.Current) != null, "a bad answer keeps the last one, with its age");
                s.Time += TimeSpan.FromSeconds(59); s.Close(); s.Open();
                Eq(2, s.Web.Count, "after a failure at least a minute");
                s.Time += TimeSpan.FromSeconds(2); s.Close(); s.Open();
                Eq(3, s.Web.Count, "then again");
                s.Reply("", 503);
                s.Time += TimeSpan.FromSeconds(61); s.Close(); s.Open();
                Eq(3, s.Web.Count, "the wait grows");
                s.Time += TimeSpan.FromSeconds(61); s.Close(); s.Open();
                Eq(4, s.Web.Count, "two minutes");
                s.Web.Open[3].SetException(new System.Net.WebException("x https://example.test/?latitude=39.8"));
                s.Pump();
                Eq(true, s.Service.Failed, "no connection");
                Eq(false, File.Exists(Log.FilePath) && (File.ReadAllText(Log.FilePath).Contains("39.8") || File.ReadAllText(Log.FilePath).Contains("Springfield")), "the place never goes to the log");
                s.Time += TimeSpan.FromSeconds(61); s.Close(); s.Open();
                Eq(5, s.Web.Count, "no connection: tried again after a minute");
                s.Reply(ForecastJson());
                s.Region = "US"; s.Close(); s.Open();
                Eq(true, s.Web.Count == 6 && s.Web.Asked[5].Url.Contains("fahrenheit"), "another region: asked in its units");
                s.Close();
            }
            using (var s = new Sky(Town))
            {
                s.Open(); s.Reply("{}");
                Eq(true, s.Service.Forecast == null && s.Lay().Find(WeatherPanel.Status) != null && s.Lay().Find(WeatherPanel.Current) == null, "no answer yet: no weather, no numbers");
            }
        }

        static void WeatherLate()
        {
            using (var s = new Sky(Town))
            {
                s.Open();
                for (int i = 0; i < 20; i++) { s.Close(); s.Open(); }
                Eq("1 False", s.Web.Count + " " + s.Web.Tokens[0].IsCancellationRequested, "20 quick opens make one request, which is let finish");
                s.Close();
                s.Web.Open[0].TrySetResult(FakeWeb.Ok(ForecastJson()));
                s.Pump();
                Eq(true, s.Service.Forecast != null && !s.Service.Failed, "and its answer is kept, though the page was closed");
                s.Time += TimeSpan.FromHours(1); s.Open();
                Eq(2, s.Web.Count, "asked again when it is old");
                s.Settings.Weather = new WeatherPlace("Ankara", "", 39.92, 32.85);
                s.Service.Use(s.Settings);
                s.Web.Open[1].TrySetResult(FakeWeb.Ok(ForecastJson()));
                s.Pump();
                Eq(true, s.Service.Forecast == null, "an answer for the old place is dropped");
                s.Service.Refresh(); s.Reply(ForecastJson());
                s.Settings.Weather = Town;
                s.Service.Use(s.Settings);
                Eq(true, s.Service.Forecast == null, "a place changed in the settings leaves no old weather");
                s.Press(WeatherPanel.Change);
                s.Type("a"); s.Enter(); s.Type("ab"); s.Enter();
                Eq(true, s.Web.Tokens[s.Web.Count - 2].IsCancellationRequested, "a new search drops the one before");
                s.Web.Open[s.Web.Count - 2].TrySetResult(FakeWeb.Ok(SearchJson));
                s.Pump();
                Eq(true, s.Service.Found == null && s.Service.Searching, "also its late answer");
                s.Close();
                s.Web.Open[s.Web.Count - 1].TrySetResult(FakeWeb.Ok(SearchJson));
                s.Pump();
                Eq(true, s.Service.Found == null && !s.Service.Searching, "closed: no rows either");
                s.Open();
                Eq(true, s.Lay().Find(WeatherPanel.Box) == null, "and the box for changing is put away");
            }
        }

        static void WeatherOff()
        {
            using (var s = new Sky(Town))
            {
                s.Open(); s.Reply(ForecastJson());
                Net.Switch(false);
                s.Settings.Internet = false; s.Service.Use(s.Settings); s.Page.SettingsChanged(s.Settings);
                s.Time += TimeSpan.FromHours(2); s.Close(); s.Open();
                Eq(1, s.Web.Count, "off: nothing is asked");
                var l = s.Lay();
                Eq(true, l.Find(WeatherPanel.Current) != null && l.Find(WeatherPanel.Setup, 1) != null, "the last answer stays, the page says it is off");
                s.Press(WeatherPanel.Setup, 1);
                Eq("settings general", string.Join(",", s.Island.Did), "and offers the settings");
            }
            using (var s = new Sky())
            {
                Net.Switch(false);
                s.Open();
                var l = s.Lay();
                Eq(true, l.Find(WeatherPanel.Box) == null && l.Find(WeatherPanel.Status) != null && l.Find(WeatherPanel.Setup) != null, "off with no place: no box, the way to the switch");
                s.Type("Spring"); s.Enter();
                Eq(0, s.Web.Count, "nothing sent");
            }
            using (var s = new Sky(Town))
            {
                s.Open();
                Net.Switch(false);
                s.Pump();
                Eq(true, !s.Service.Loading && !s.Service.Failed && s.Web.Tokens[0].IsCancellationRequested, "switched off on the way: cancelled");
                Net.Switch(true);
                s.Page.SettingsChanged(s.Settings);
                Eq(2, s.Web.Count, "back on with the page open: asked");
                s.Page.Click(s.Lay().Find(WeatherPanel.Credit));
                Eq("https://open-meteo.com/ close", s.Opened.Single() + " " + s.Island.Did.Single(), "the credit opens their site in the browser");
            }
        }

        static void WeatherKeyboard()
        {
            using (var s = new Sky())
            {
                s.Open();
                Eq("Click the box to type a city", s.Page.Said(), "without the keyboard Enter goes elsewhere: click first");
                s.Page.Field.Focused = true;
                Eq(Lang.T("wx.enter"), s.Page.Said(), "with it: Enter");
                s.Type("Spring"); s.Enter(); s.Reply("oops", 500);
                Eq("The search failed. Press Enter again.", s.Page.Said(), "failed, box in use");
                s.Page.Field.Focused = false;
                Eq("The search failed. Click the box.", s.Page.Said(), "failed, keyboard elsewhere");
            }
        }

        static void WeatherOffline()
        {
            using (var s = new Sky(Town))
            {
                s.Open();
                for (int i = 0; i < 10; i++)
                {
                    s.Web.Open[s.Web.Count - 1].SetException(new System.Net.WebException("x"));
                    s.Pump();
                    s.Close(); s.Time += TimeSpan.FromSeconds(61); s.Open();
                }
                Eq(11, s.Web.Count, "offline: a minute at most, however long it lasts");
                for (int i = 0; i < 5; i++) { s.Reply("", 503); s.Close(); s.Time += TimeSpan.FromMinutes(61); s.Open(); }
                s.Reply("", 503);
                s.Close(); s.Time += TimeSpan.FromSeconds(61); s.Open();
                int before = s.Web.Count;
                Net.Switch(false); s.Settings.Internet = false; s.Service.Use(s.Settings);
                Net.Switch(true); s.Settings.Internet = true; s.Service.Use(s.Settings); s.Page.SettingsChanged(s.Settings);
                Eq(before + 1, s.Web.Count, "the switch going on starts afresh");
                s.Reply("", 503);
                var again = s.Lay().Find(WeatherPanel.Again);
                Eq(true, again != null, "failed with nothing to show: a button to try again");
                if (again != null) { s.Time += TimeSpan.FromSeconds(5); s.Press(WeatherPanel.Again); Eq(before + 2, s.Web.Count, "it asks at once"); s.Reply(ForecastJson()); }
                s.Time += TimeSpan.FromHours(3); s.Close(); s.Open();
                s.Reply("", 503);
                Eq(true, s.Lay().Find(WeatherPanel.Again, 1) != null && s.Lay().Find(WeatherPanel.Age) == null, "failed with an old forecast: the foot is the button");
                Eq(true, s.Page.Footer().StartsWith(Lang.T("wx.age.hour", 3)), "the age first");
                int n = s.Web.Count;
                if (s.Lay().Find(WeatherPanel.Again, 1) != null) { s.Time += TimeSpan.FromSeconds(5); s.Press(WeatherPanel.Again, 1); }
                Eq(n + 1, s.Web.Count, "and it asks");
                s.Reply(ForecastJson());
                s.Time += TimeSpan.FromHours(2);
                Eq(TimeSpan.FromHours(2), s.Service.Age, "age by the uptime, which counts sleep");
                Net.Switch(false); s.Settings.Internet = false; s.Service.Use(s.Settings); s.Page.SettingsChanged(s.Settings);
                Eq(true, s.Page.Footer().Contains(Lang.T("wx.age.hour", 2)), "off: the old forecast still says how old it is");
            }
        }

        static void WeatherAgainPause()
        {
            foreach (int status in new[] { 503, 429 })
                using (var s = new Sky(Town))
                {
                    s.Open(); s.Reply("", status);
                    var button = s.Lay().Find(WeatherPanel.Again);
                    Eq(false, button.Enabled, status + ": greyed right after a try");
                    Eq(true, s.Page.TickMs > 0 && s.Page.TickMs <= 60000, "and will be drawn again");
                    for (int i = 0; i < 50; i++) s.Page.Click(s.Lay().Find(WeatherPanel.Again));
                    Eq(1, s.Web.Count, "50 clicks: nothing");
                    s.Time += TimeSpan.FromSeconds(6); s.Page.Tick();
                    Eq(status == 503, s.Lay().Find(WeatherPanel.Again).Enabled, status + ": after five seconds");
                    s.Time += TimeSpan.FromSeconds(55); s.Page.Tick();
                    Eq(true, s.Lay().Find(WeatherPanel.Again).Enabled, "after a minute");
                    Eq(0, s.Page.TickMs, "nothing ticks then");
                    s.Press(WeatherPanel.Again);
                    Eq(2, s.Web.Count, "and it asks");
                }
            using (var service = new WeatherService(a => a(), p => { }))
                Eq(true, Math.Abs((service.Uptime - TimeSpan.FromMilliseconds(Recent.Ticks())).TotalSeconds) < 5, "the age goes by the system's uptime, not the wall clock");
        }

        /// <summary>Every text of the page fits where it is drawn, in every language.</summary>
        static void WeatherFits()
        {
            var cut = new List<string>();
            foreach (float k in new[] { 1f, 1.5f, 2f })
            foreach (var code in Lang.Available.Select(x => x.Key))
            {
                Lang.Use(code);
                Action<string> told = t => cut.Add(code + ": " + t);
                foreach (var word in "clear mostlyclear partly cloudy fog drizzle freezing rain snow showers snowshowers thunder".Split(' '))
                    if (IslandCanvas.TextWidth(Lang.T("wx." + word), IslandCanvas.Small, false, k) > (PanelLayout.Width - WeatherPanel.Side - WeatherPanel.Named - WeatherPanel.NamedGap) * k - IslandCanvas.TextWidth("-38\u00B0C", WeatherPanel.TempSize, true, k)) told(Lang.T("wx." + word));
                using (var page = new WeatherPanel(null, x => { }))
                    foreach (var scene in page.Scenes.Concat(new[] { "searchfailed", "offold" }))
                        foreach (var age in new[] { TimeSpan.Zero, TimeSpan.FromMinutes(59), TimeSpan.FromHours(23), TimeSpan.FromDays(99) })
                            foreach (var focus in new[] { false, true })
                            {
                                page.Fake(scene);
                                page.FakeAge = age;
                                page.Field.Focused = focus;
                                var l = new PanelLayout(k, Lang.RightToLeft);
                                page.Build(l);
                                using (var bmp = new Bitmap(800, 400))
                                using (var g = Graphics.FromImage(bmp))
                                    page.Draw(new IslandCanvas { G = g, K = k, Cut = t => { if (!t.Contains("very long region") && !t.Contains("Gardens") && !t.Contains("United States")) told(t); } }, l);
                            }
            }
            Lang.Use("en");
            foreach (var t in cut.Distinct()) Console.WriteLine("  cut " + t);
            Eq(0, cut.Distinct().Count(), "no text of the weather page is cut");
        }

        /// <summary>"14 km/h" reads in its own order between Arabic words: the marks that do it must reach the drawing.</summary>
        static void WeatherArabicWind()
        {
            Lang.Use("ar");
            Func<string, string> draw = speed =>
            {
                using (var font = new Font("Segoe UI", 20, FontStyle.Regular, GraphicsUnit.Pixel))
                using (var bmp = new Bitmap(300, 40))
                {
                    using (var g = Graphics.FromImage(bmp)) TextRun.Make(Lang.T("wx.wind", speed), font, 400, Color.White, 290, 0).Draw(g, 2, 2);
                    using (var ms = new MemoryStream()) { bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png); return Convert.ToBase64String(ms.ToArray()); }
                }
            };
            Eq(false, draw("\u200E14 km/h\u200E") == draw("14 km/h"), "the left-to-right marks are not thrown away");
            Lang.Use("en");
        }

        static void WeatherRows()
        {
            using (var s = new Sky(Town))
            {
                s.Open(); s.Reply(ForecastJson());
                s.Press(WeatherPanel.Change);
                var back = s.Lay().Find(WeatherPanel.Back).Rect;
                s.Press(WeatherPanel.Back);
                Eq(false, s.Lay().Find(WeatherPanel.Forget).Rect.IntersectsWith(back), "Forget is not where Back was");
                s.Press(WeatherPanel.Change);
                s.Press(WeatherPanel.Back);
                s.Lay();
                s.Time += TimeSpan.FromMilliseconds(450);
                s.Page.Click(s.Lay().Find(WeatherPanel.Forget));
                Eq(true, s.Settings.Weather != null, "a slow double click (500 ms here) does not reach Forget");
                // the second press of a double click on the pencil or Forget must not take the keyboard
                Eq(true, s.Lay().Find(WeatherPanel.Change) != null, "place view");
                s.Time += TimeSpan.FromSeconds(1);
                foreach (var id in new[] { WeatherPanel.Change, WeatherPanel.Forget })
                {
                    s.Press(id);
                    Eq(false, s.Lay().Find(WeatherPanel.Box).Enabled, "the box that has just appeared does not take a click");
                    Eq(true, s.Page.TickMs > 0 && s.Page.TickMs <= 500, "until a moment later");
                    s.Time += TimeSpan.FromMilliseconds(501);
                    s.Page.Tick();
                    Eq(true, s.Lay().Find(WeatherPanel.Box).Enabled, "then it does");
                    Eq(true, s.Page.TickMs == 0 || s.Page.TickMs == 30000, "and the short tick stops");
                    if (id == WeatherPanel.Change) { s.Press(WeatherPanel.Back); s.Time += TimeSpan.FromSeconds(1); }
                }
            }
            using (var s = new Sky())
            {
                s.Open();
                Eq(true, s.Lay().Find(WeatherPanel.Box).Enabled, "a box that was there on opening is not held back");
                s.Type("Spring"); s.Enter(); s.Lay();
                s.Reply(SearchJson);
                var row = s.Lay().Find(WeatherPanel.Result, 0);
                s.Time += TimeSpan.FromMilliseconds(100);
                s.Page.Click(row);
                Eq(true, s.Settings.Weather == null, "a row that has just appeared is not clicked");
                s.Time += TimeSpan.FromMilliseconds(400);
                s.Page.Click(row);
                Eq(true, s.Settings.Weather != null, "a moment later it is");
                // the second click of a double click lands where the buttons of the place are now
                s.Page.Click(s.Lay().Find(WeatherPanel.Forget));
                Eq(true, s.Settings.Weather != null, "a double click does not go on to forget it");
                s.Time += TimeSpan.FromSeconds(1);
                s.Page.Click(row);
                Eq("Springfield|Illinois, United States", s.Settings.Weather.Name + "|" + s.Settings.Weather.Area, "a row of an earlier list does nothing");
                // a forecast that comes late moves nothing
                var before = s.Lay().Find(WeatherPanel.Forget).Rect;
                s.Reply(ForecastJson());
                Eq(before, s.Lay().Find(WeatherPanel.Forget).Rect, "the buttons stay where they are");
                s.Page.Click(s.Lay().Find(WeatherPanel.Forget));
                Eq(true, s.Settings.Weather == null, "and can be used at once");
            }
        }

        static void WeatherMeant()
        {
            Func<string, string[], string> meant = (typed, names) => { var p = WeatherData.Meant(names.Select((n, i) => new WeatherPlace(n, "", i, i)).ToArray(), typed); return p == null ? "-" : p.Name + p.Lat; };
            foreach (var typed in new[] { "\u0130stanbul", "istanbul", "ISTANBUL", " \u0131stanbul " }) Eq("\u0130stanbul1", meant(typed, new[] { "\u0130stanbul Airport", "\u0130stanbul" }), "every i is an i");
            Eq("Diyarbak\u0131r0", meant("DIYARBAKIR", new[] { "Diyarbak\u0131r", "Diyar" }), "also in the middle");
            Eq("K\u00F6ln0 S\u00E3o Paulo1", meant("koln", new[] { "K\u00F6ln", "Kolno" }) + " " + meant("sao paulo", new[] { "x", "S\u00E3o Paulo" }), "accents do not count");
            Eq("Elsewhere0", meant("x", new[] { "Elsewhere" }), "the only one found");
            Eq("- - -", meant("Springfield", new[] { "Springfield", "springfield" }) + " " + meant("Spring", new[] { "Springfield", "Springs" }) + " " + meant("x", new string[0]), "two of that name, none, nothing found: asked");
        }

        /// <summary>A row far down is clicked and the page gets shorter: the mouse must not be left outside, or the island would close.</summary>
        static void WeatherHeights()
        {
            Func<Sky, float> height = x => x.Page.Build(new PanelLayout(1f, false));
            using (var s = new Sky())
            {
                s.Open();
                s.Type("Spring"); s.Enter();
                s.Reply("{\"results\":[" + string.Join(",", Enumerable.Range(0, 5).Select(i => "{\"name\":\"Springs\",\"latitude\":" + i + ",\"longitude\":1}")) + "]}");
                float list = height(s);
                Eq(true, list > WeatherPanel.Height && list < 185, "five rows: as tall as they are");
                s.Page.MouseOver(true);
                s.Press(WeatherPanel.Result, 4);
                Eq(list, height(s), "chosen: the height stays while the mouse is there");
                s.Reply(ForecastJson());
                s.Page.MouseOver(false);
                Eq(WeatherPanel.Height, height(s), "then it goes");
                Eq(true, WeatherPanel.Height <= 130 && WeatherPanel.BoxHeight <= 70, "compact");
            }
            using (var s = new Sky(Town))
            {
                s.Open();
                float before = height(s);
                s.Time += TimeSpan.FromSeconds(1);
                s.Reply("", 503);
                Eq(true, height(s) < before, "no weather: shorter");
                s.Page.Click(s.Lay().Find(WeatherPanel.Credit));
                Eq(0, s.Opened.Count, "what has just moved takes no click");
                s.Time += TimeSpan.FromSeconds(6); s.Page.Click(s.Lay().Find(WeatherPanel.Again));
                Eq("2 True", s.Web.Count + " " + (s.Page.TickMs > 0), "asked again");
                s.Time += TimeSpan.FromSeconds(13); s.Page.Tick();
                Eq("False True", s.Service.Loading + " " + s.Service.Failed, "an answer that never comes: not loading for ever");
            }
        }

        static void WeatherSettings()
        {
            var s = new Settings { Weather = new WeatherPlace("A=b [c]", "d, e", -33.868, 151.209) };
            var back = Settings.Parse(s.Serialize()).Weather;
            Eq("A=b [c]|d, e|-33.87|151.21", back.Name + "|" + back.Area + "|" + WeatherData.Number(back.Lat) + "|" + WeatherData.Number(back.Lon), "kept, two decimals");
            Eq(true, Settings.Parse("WeatherPlace=x\nWeatherLat=abc\nWeatherLon=1").Weather == null && Settings.Parse("WeatherPlace=x\nWeatherLat=NaN\nWeatherLon=1").Weather == null
                && Settings.Parse("WeatherPlace=x").Weather == null, "a damaged line is no place");
            s.Internet = false;
            var reset = Ui.SettingsProcess.Reset(s);
            Eq("False A=b [c]", reset.Internet + " " + (reset.Weather == null ? "none" : reset.Weather.Name), "Reset settings does not go online again, nor lose the place");
            s.Internet = true;
            var mine = new Settings();
            Ui.SettingsProcess.Merge(mine, s);
            Eq("A=b [c]", mine.Weather.Name, "the settings window takes over what was chosen on the island, or would undo it");
            Ui.SettingsProcess.Merge(mine, new Settings());
            Eq(true, mine.Weather == null, "and what was forgotten");

            var info = IslandPanels.Find("weather");
            Eq(true, info != null && info.OnByDefault && new Settings().PageOn(info) && IslandPanels.All[IslandPanels.All.Length - 2] == info, "the last page but the wallpaper, on by default");
        }

        static void WeatherInIsland()
        {
            string dir = Path.Combine(Path.GetTempPath(), "bn-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                using (var s = new Sky(Town))
                using (var f = new IslandForm(new Settings { Island = IslandMode.Compact, IslandMedia = false, IslandDiscord = false, IslandHub = false }, x => x(), Path.Combine(dir, "i.ini"), Path.Combine(dir, "d.dat"), new FakeWorld()))
                {
                    var page = new WeatherPanel(s.Service, s.Opened.Add);
                    f.Registry = new[] { new PanelInfo("weather", true, () => page) };
                    f.RunHeadless(false);
                    Eq(0, s.Web.Count, "the island closed: nothing");
                    f.Open_();
                    Eq(1, s.Web.Count, "opened on the page: asked");
                    var size = f.CurrentLayout.Size;
                    s.Reply(ForecastJson());
                    Eq(size, f.CurrentLayout.Size, "a forecast that comes does not change the island's size");
                    Eq(true, f.CurrentLayout.Panel.Find(WeatherPanel.Current) != null && f.Ticking, "shown; its age is kept up while open");
                    using (var b = f.Snapshot()) Eq(true, b.Width > 100, "drawn");
                    f.Collapse();
                    Eq(false, f.Ticking, "closed: nothing ticks");
                    // every scene draws, in every language
                    foreach (var code in Lang.Available.Select(x => x.Key))
                    {
                        Lang.Use(code);
                        using (var fake = new WeatherPanel(null, s.Opened.Add))
                            foreach (var scene in fake.Scenes)
                            {
                                fake.Fake(scene);
                                var l = new PanelLayout(1.5f, Lang.RightToLeft);
                                fake.Build(l);
                                using (var bmp = new Bitmap(600, 340))
                                using (var g = Graphics.FromImage(bmp)) fake.Draw(new IslandCanvas { G = g, K = 1.5f }, l);
                            }
                    }
                    Lang.Use("en");
                }
            }
            finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
        }
    }
}
