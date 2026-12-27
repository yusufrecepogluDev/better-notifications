using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace BetterNotifications
{
    /// <summary>The place the user chose. Its name and coordinates never go to the log.</summary>
    sealed class WeatherPlace
    {
        public readonly string Name, Area;
        public readonly double Lat, Lon;        // two decimals: about a kilometre, which is all that is stored or sent

        public WeatherPlace(string name, string area, double lat, double lon)
        {
            Name = Clean(name); Area = Clean(area);
            Lat = Math.Round(lat, 2); Lon = Math.Round(lon, 2);
        }

        /// <summary>One line of a sensible length: it goes into the settings file.</summary>
        static string Clean(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in s ?? "") if (!char.IsControl(c) && c != '\u2028' && c != '\u2029' && sb.Length < 80) sb.Append(c);
            if (sb.Length > 0 && char.IsHighSurrogate(sb[sb.Length - 1])) sb.Length--;
            return sb.ToString().Trim();
        }

        public static bool Same(WeatherPlace a, WeatherPlace b)
        {
            return a == null || b == null ? ReferenceEquals(a, b) : a.Name == b.Name && a.Area == b.Area && a.Lat == b.Lat && a.Lon == b.Lon;
        }
    }

    sealed class WeatherDay { public DateTime Date; public int Code, Rain; public double High, Low; }

    sealed class Forecast
    {
        public double Temp, Feels, Wind;
        public int Code;
        public bool Day, Fahrenheit, Mph;
        public WeatherDay[] Days;
    }

    /// <summary>What goes to Open-Meteo and what comes back. An answer that is not exactly as expected is no answer.</summary>
    static class WeatherData
    {
        public const string SearchBase = "https://geocoding-api.open-meteo.com/v1/search", ForecastBase = "https://api.open-meteo.com/v1/forecast";
        public const int Days = 5, Results = 5;
        static readonly int[] Codes = { 0, 1, 2, 3, 45, 48, 51, 53, 55, 56, 57, 61, 63, 65, 66, 67, 71, 73, 75, 77, 80, 81, 82, 85, 86, 95, 96, 99 };

        public static string SearchUrl(string name, string lang)
        {
            return SearchBase + "?name=" + Uri.EscapeDataString(name) + "&count=" + Results + "&language=" + Uri.EscapeDataString(lang) + "&format=json";
        }

        public static string ForecastUrl(WeatherPlace p, bool fahrenheit, bool mph)
        {
            return ForecastBase + "?latitude=" + Number(p.Lat) + "&longitude=" + Number(p.Lon)
                + "&current=temperature_2m,apparent_temperature,weather_code,is_day,wind_speed_10m"
                + "&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max&forecast_days=" + Days + "&timezone=auto"
                + (fahrenheit ? "&temperature_unit=fahrenheit" : "") + (mph ? "&wind_speed_unit=mph" : "");
        }

        public static string Number(double d) { return d.ToString("0.##", CultureInfo.InvariantCulture); }

        /// <summary>By the region set in Windows (two letters).</summary>
        public static bool Fahrenheit(string region) { return "US LR BS BZ KY PW FM MH PR GU VI AS MP".Split(' ').Contains(region); }
        public static bool Mph(string region) { return "US GB LR BS PR GU VI AS MP".Split(' ').Contains(region); }

        static Dictionary<string, object> Read(byte[] bytes)
        {
            if (bytes == null) return null;
            var d = Json.Parse(Encoding.UTF8.GetString(bytes)) as Dictionary<string, object>;
            return d == null || d.ContainsKey("error") ? null : d;
        }

        static bool Num(object o, double min, double max, out double v)
        {
            v = 0;
            if (!(o is int || o is long || o is decimal || o is double)) return false;
            v = Convert.ToDouble(o, CultureInfo.InvariantCulture);
            return v >= min && v <= max;
        }

        static bool Code(object o, out int code)
        {
            double v;
            code = 0;
            if (!Num(o, 0, 99, out v) || v != Math.Floor(v)) return false;
            code = (int)v;
            return Codes.Contains(code);
        }

        /// <returns>the places found (none: an empty list), or null if this is not an answer to a search</returns>
        public static WeatherPlace[] ParseSearch(byte[] bytes)
        {
            var d = Read(bytes);
            if (d == null) return null;
            object list;
            if (!d.TryGetValue("results", out list)) return d.ContainsKey("generationtime_ms") ? new WeatherPlace[0] : null;      // nothing found: no list at all
            if (!(list is object[] || list is System.Collections.ArrayList)) return null;
            var found = new List<WeatherPlace>();
            foreach (var r in Json.List(d, "results").Take(Results))
            {
                var name = Json.At(r, "name") as string;
                double lat, lon;
                if (name == null || !Num(Json.At(r, "latitude"), -90, 90, out lat) || !Num(Json.At(r, "longitude"), -180, 180, out lon)) return null;
                var area = string.Join(", ", new[] { Json.At(r, "admin1") as string, Json.At(r, "country") as string }.Where(x => !string.IsNullOrEmpty(x) && x != name));
                var p = new WeatherPlace(name, area, lat, lon);
                if (p.Name.Length == 0) return null;
                found.Add(p);
            }
            return found.ToArray();
        }

        /// <summary>The place a typed name surely stands for: the only one found, or the only one with just that name. Case and accents do not count, nor which i it is.</summary>
        public static WeatherPlace Meant(WeatherPlace[] found, string typed)
        {
            if (found == null || found.Length == 0) return null;
            var same = found.Length == 1 ? found : found.Where(p => SameName(p.Name, typed)).Take(2).ToArray();
            return same.Length == 1 ? same[0] : null;
        }

        static bool SameName(string a, string b)
        {
            Func<string, string> plain = s => (s ?? "").Trim().Replace('\u0131', 'i').Replace('\u0130', 'i').Replace('I', 'i');
            return string.Compare(plain(a), plain(b), CultureInfo.InvariantCulture, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace | CompareOptions.IgnoreWidth) == 0;
        }

        /// <returns>null unless everything that is shown is there, in the units asked for and within what weather can be</returns>
        public static Forecast ParseForecast(byte[] bytes, bool fahrenheit, bool mph)
        {
            var d = Read(bytes);
            if (d == null) return null;
            string tu = Json.At(d, "current_units", "temperature_2m") as string, wu = Json.At(d, "current_units", "wind_speed_10m") as string;
            if (tu == null || wu == null || !tu.EndsWith(fahrenheit ? "F" : "C") || !wu.StartsWith(mph ? "mp" : "km")) return null;
            var f = new Forecast { Fahrenheit = fahrenheit, Mph = mph, Days = new WeatherDay[Days] };
            double day;
            if (!Num(Json.At(d, "current", "temperature_2m"), -150, 150, out f.Temp) || !Num(Json.At(d, "current", "apparent_temperature"), -180, 180, out f.Feels)
                || !Num(Json.At(d, "current", "wind_speed_10m"), 0, 600, out f.Wind) || !Code(Json.At(d, "current", "weather_code"), out f.Code)
                || !Num(Json.At(d, "current", "is_day"), 0, 1, out day) || day != 0 && day != 1) return null;
            f.Day = day == 1;
            List<object> date = Json.List(d, "daily", "time"), code = Json.List(d, "daily", "weather_code"), high = Json.List(d, "daily", "temperature_2m_max"),
                low = Json.List(d, "daily", "temperature_2m_min"), rain = Json.List(d, "daily", "precipitation_probability_max");
            if (new[] { date, code, high, low, rain }.Any(x => x.Count < Days)) return null;
            for (int i = 0; i < Days; i++)
            {
                var w = f.Days[i] = new WeatherDay();
                double chance = 0;
                if (!DateTime.TryParseExact(date[i] as string, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out w.Date)
                    || i > 0 && w.Date != f.Days[i - 1].Date.AddDays(1) || !Code(code[i], out w.Code)
                    || !Num(high[i], -150, 150, out w.High) || !Num(low[i], -150, 150, out w.Low) || w.Low > w.High || rain[i] != null && !Num(rain[i], 0, 100, out chance)) return null;
                w.Rain = rain[i] == null ? -1 : (int)Math.Round(chance);      // not every model has it for every day
            }
            return f;
        }
    }

    /// <summary>
    /// The weather as the app holds it: the place, the last answer (in memory only) and what is being asked. Nothing happens
    /// by itself; the page asks when it is opened. UI thread only; answers are brought there by "post".
    /// </summary>
    sealed class WeatherService : IDisposable
    {
        /// <summary>The one the island's page shows.</summary>
        public static WeatherService Current;
        public const int TimeoutMs = 10000, MaxBytes = 256 * 1024;
        /// <summary>After this an answer is not waited for any more. The request has ended long before; its end did not get here.</summary>
        public static readonly TimeSpan Late = TimeSpan.FromMilliseconds(TimeoutMs + 2000);
        public static readonly TimeSpan Fresh = TimeSpan.FromMinutes(30), FirstWait = TimeSpan.FromMinutes(1), LongestWait = TimeSpan.FromMinutes(60);
        /// <summary>Between two tries the user asks for; longer when they say there are too many.</summary>
        public static readonly TimeSpan AgainWait = TimeSpan.FromSeconds(5), TooManyWait = TimeSpan.FromSeconds(60);

        readonly Action<Action> post;
        readonly Action<WeatherPlace> save;
        readonly Func<TimeSpan> uptime;       // not the wall clock, which can be set; it counts sleep
        readonly Func<string> region;
        CancellationTokenSource fetching, searching;
        Forecast forecast;
        TimeSpan at, retryAt, againAt;  // againAt: before this, "try again" does nothing
        TimeSpan fetchedFrom, searchedFrom;
        int failures;                   // of answers in a row, not of a missing connection
        bool failed, off;

        public WeatherPlace Place { get; private set; }
        public Forecast Forecast { get { return forecast; } }
        /// <summary>How old the forecast is.</summary>
        public TimeSpan Age { get { return uptime() - at; } }
        public bool Loading { get { return fetching != null; } }
        /// <summary>The last try did not give an answer.</summary>
        public bool Failed { get { return failed; } }
        public bool Searching { get { return searching != null; } }
        /// <summary>Of the last search; null: none, or it failed.</summary>
        public WeatherPlace[] Found { get; private set; }
        public bool SearchFailed { get; private set; }
        public TimeSpan Uptime { get { return uptime(); } }
        public event Action Changed;

        /// <param name="post">runs something on the UI thread</param>
        /// <param name="save">keeps the chosen place in the settings (null: forget it); it comes back through Use</param>
        public WeatherService(Action<Action> post, Action<WeatherPlace> save, Func<TimeSpan> uptime = null, Func<string> region = null)
        {
            this.post = post; this.save = save;
            this.uptime = uptime ?? (() => TimeSpan.FromMilliseconds(Recent.Ticks()));
            this.region = region ?? (() => { try { return RegionInfo.CurrentRegion.TwoLetterISORegionName; } catch (ArgumentException) { return ""; } });
        }

        void Raise() { if (Changed != null) Changed(); }

        /// <summary>Call whenever the settings change.</summary>
        public void Use(Settings s)
        {
            var p = s.Weather;
            if (!s.Internet) { off = true; Stop(ref fetching); DropSearch(); }
            else if (off) { off = false; Retryable(); }
            if (WeatherPlace.Same(p, Place)) return;
            Place = p;
            Stop(ref fetching);
            forecast = null; Retryable();       // of the old place
            Raise();
        }

        void Retryable() { failed = false; failures = 0; retryAt = againAt = TimeSpan.Zero; }

        public void Choose(WeatherPlace p) { DropSearch(); save(p); }
        public void Forget() { DropSearch(); save(null); }

        static void Stop(ref CancellationTokenSource s)
        {
            var old = s;
            s = null;       // whatever it still brings is not wanted
            if (old != null) old.Cancel();
        }

        /// <summary>
        /// The page is not on screen any more: a search is dropped. A forecast on its way is let in and kept, so that
        /// opening the page again and again asks once.
        /// </summary>
        public void Leave() { DropSearch(); }

        public void DropSearch()
        {
            Stop(ref searching);
            bool had = Found != null || SearchFailed;
            Found = null; SearchFailed = false;
            if (had) Raise();
        }

        public void Dispose() { Changed = null; Stop(ref fetching); DropSearch(); }

        static NetRequest Request(string url)
        {
            return new NetRequest { Url = url, Agent = "BetterNotifications", StepMs = TimeoutMs, TotalMs = TimeoutMs, MaxBytes = MaxBytes };
        }

        /// <param name="done">the answer (empty: none), and the status (0: the server could not be reached)</param>
        void Send(string url, CancellationTokenSource mine, Action<byte[], int> done)
        {
            Net.Send(Request(url), mine.Token).ContinueWith(t =>
            {
                byte[] body = null;
                int status = 0;
                if (t.Status == TaskStatus.RanToCompletion) { if (t.Result != null) { status = t.Result.Status; if (status == 200) body = t.Result.Body; } }
                else if (t.Exception != null)
                {
                    var ex = t.Exception.InnerException;
                    var web = ex as System.Net.WebException;
                    status = ex is TimeoutException || ex is System.IO.IOException || web != null ? Net.StatusOf(web) : -1;
                    Failure(ex);
                }
                bool cancelled = t.IsCanceled;
                post(() => done(cancelled ? null : body ?? new byte[0], status));
            }, TaskContinuationOptions.ExecuteSynchronously);
        }

        /// <summary>The type only: the address, which has the place in it, stays out of the log.</summary>
        static void Failure(Exception ex)
        {
            var web = ex as System.Net.WebException;
            Log.Write("Weather could not be fetched: " + ex.GetType().Name + (web != null ? " " + web.Status : ""));
            if (web != null && web.Response != null) web.Response.Dispose();
        }

        /// <summary>Fetches the forecast if there is a place, the internet may be used, and the last answer is old.</summary>
        public void Refresh()
        {
            GiveUp();
            if (Place == null || !Net.Enabled || fetching != null) return;
            string where = region();
            bool f = WeatherData.Fahrenheit(where), mph = WeatherData.Mph(where);
            if (forecast != null && forecast.Fahrenheit == f && forecast.Mph == mph && Age < Fresh) return;
            if (uptime() < retryAt) return;
            var mine = fetching = new CancellationTokenSource();
            fetchedFrom = uptime();
            againAt = fetchedFrom + AgainWait;
            Raise();
            Send(WeatherData.ForecastUrl(Place, f, mph), mine, (body, status) =>
            {
                if (fetching != mine) return;
                fetching = null;
                if (body != null)
                {
                    var answer = Try(() => WeatherData.ParseForecast(body, f, mph));
                    if (answer != null) { forecast = answer; at = uptime(); Retryable(); }
                    else NoForecast(status);
                }
                Raise();
            });
        }

        void NoForecast(int status)
        {
            // Without a connection nothing reaches them, so there is no reason to wait longer each time
            failed = true;
            if (status == 429) againAt = uptime() + TooManyWait;
            var wait = status == 0 ? FirstWait : TimeSpan.FromTicks(FirstWait.Ticks << Math.Min(failures++, 6));
            retryAt = uptime() + (wait < LongestWait ? wait : LongestWait);
        }

        /// <summary>An answer that cannot even be read is none: nobody waits for ever because of it.</summary>
        static T Try<T>(Func<T> read) where T : class
        {
            try { return read(); }
            catch (Exception ex) { Log.Write("Weather could not be read: " + ex.GetType().Name); return null; }
        }

        /// <summary>How long until what is being asked counts as failed; null: nothing is asked.</summary>
        public TimeSpan? LateIn
        {
            get
            {
                if (searching == null && fetching == null) return null;
                var from = searching == null ? fetchedFrom : fetching == null || searchedFrom < fetchedFrom ? searchedFrom : fetchedFrom;
                var left = from + Late - uptime();
                return left > TimeSpan.Zero ? left : TimeSpan.Zero;
            }
        }

        /// <summary>Ends what has been waited for too long. The page calls it when LateIn is over.</summary>
        public void GiveUp()
        {
            bool search = searching != null && uptime() >= searchedFrom + Late, fetch = fetching != null && uptime() >= fetchedFrom + Late;
            if (search) { Stop(ref searching); SearchFailed = true; }
            if (fetch) { Stop(ref fetching); NoForecast(0); }
            if (search || fetch) { Log.Write("Weather: an answer never arrived"); Raise(); }
        }

        /// <summary>The user asks again, without waiting.</summary>
        public void Retry()
        {
            if (RetryIn > TimeSpan.Zero) return;
            retryAt = TimeSpan.Zero;
            Refresh();
        }

        /// <summary>How long until the user may try again.</summary>
        public TimeSpan RetryIn { get { var left = againAt - uptime(); return left > TimeSpan.Zero ? left : TimeSpan.Zero; } }

        /// <summary>Only when the user presses Enter.</summary>
        public void Search(string text)
        {
            string name = (text ?? "").Trim();
            DropSearch();
            if (name.Length == 0 || !Net.Enabled) { Raise(); return; }
            var mine = searching = new CancellationTokenSource();
            searchedFrom = uptime();
            Raise();
            Send(WeatherData.SearchUrl(name, Lang.Code), mine, (body, status) =>
            {
                if (searching != mine) return;
                searching = null;
                if (body != null)
                {
                    Found = Try(() => WeatherData.ParseSearch(body));
                    SearchFailed = Found == null;
                }
                Raise();
            });
        }
    }
}
