using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace BetterNotifications
{
    /// <summary>The clocks and the one timer that reminders need. The tests bring their own.</summary>
    interface IAlarm : IDisposable
    {
        DateTime UtcNow { get; }
        /// <summary>Time since Windows started, sleep included. Setting the clock does not move it.</summary>
        TimeSpan Uptime { get; }
        void Set(TimeSpan wait, Action ring);
        void Stop();
        /// <summary>The clock was set, or the PC woke up.</summary>
        event Action Jumped;
    }

    sealed class SystemAlarm : IAlarm
    {
        [DllImport("kernel32.dll")]
        static extern ulong GetTickCount64();

        readonly Timer timer;
        Action ring;
        public event Action Jumped;

        public SystemAlarm()
        {
            timer = new Timer(_ => JsonFile.Guard("alarm", () => { var r = ring; if (r != null) r(); }));
            SystemEvents.TimeChanged += OnTime;
            SystemEvents.PowerModeChanged += OnPower;
        }

        public DateTime UtcNow { get { return DateTime.UtcNow; } }
        public TimeSpan Uptime { get { return TimeSpan.FromMilliseconds(GetTickCount64()); } }
        public void Set(TimeSpan wait, Action r) { ring = r; try { timer.Change((long)Math.Ceiling(wait.TotalMilliseconds), Timeout.Infinite); } catch (ObjectDisposedException) { } }
        public void Stop() { ring = null; try { timer.Change(Timeout.Infinite, Timeout.Infinite); } catch (ObjectDisposedException) { } }

        void OnTime(object sender, EventArgs e) { TimeZoneInfo.ClearCachedData(); Jump(); }
        void OnPower(object sender, PowerModeChangedEventArgs e) { if (e.Mode == PowerModes.Resume) Jump(); }
        // Windows tells the UI thread, and what follows may write the file: not there
        internal void Jump() { var j = Jumped; if (j != null) ThreadPool.QueueUserWorkItem(_ => JsonFile.Guard("clock change", j)); }

        public void Dispose()
        {
            SystemEvents.TimeChanged -= OnTime;
            SystemEvents.PowerModeChanged -= OnPower;
            ring = null;
            timer.Dispose();
        }
    }

    /// <summary>
    /// One small file of JSON. Saving is put off a moment (but never for long), happens on a pool thread and never writes over
    /// the file itself: the new text goes beside it and takes its place, and the one before stays as .bak. A file that cannot
    /// be understood is kept as .broken-* and the .bak is used. A file that cannot be opened is tried again until it can,
    /// and nothing is written before that.
    /// </summary>
    sealed class JsonFile : IDisposable
    {
        public static Action<string> Report = m => Log.Write(m);
        /// <summary>Changes that never stop are still saved this often (ms).</summary>
        public static int LongestDelay = 3000;

        public static Func<string> Stamp = () => DateTime.UtcNow.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture);

        readonly string path;
        readonly Func<object> content;
        readonly object state = new object(), writing = new object();
        readonly Timer timer;
        readonly int delay;
        readonly Stopwatch since = new Stopwatch();      // the oldest change not yet saved
        Func<Dictionary<string, object>, bool, bool> read;
        int tries;
        bool dirty, disposed, forget;
        volatile bool blocked;

        /// <summary>Not read yet: something else holds the file.</summary>
        public bool Blocked { get { return blocked; } }
        /// <summary>It could be read after all. On a pool thread, or the one that called Flush.</summary>
        public event Action Loaded;

        public JsonFile(string folder, string name, Func<object> content, int delay = 400)
        {
            path = Path.Combine(folder, name);
            this.content = content;
            this.delay = delay;
            timer = new Timer(_ => Guard("save", () => { Flush(); }));
        }

        /// <summary>Logs the kind of an error and nothing it says: that could quote somebody's text.</summary>
        public static void Guard(string what, Action a)
        {
            try { a(); }
            catch (Exception e) { try { Report("Reminders and notes, " + what + ": " + e.GetType().Name); } catch (Exception) { } }
        }

        /// <param name="read">with true it merges in what was in the file, locking what it touches, and must not take twice what is
        /// there already; with false it only looks. False back when some of it made no sense.</param>
        public void Load(Func<Dictionary<string, object>, bool, bool> read)
        {
            this.read = read;
            lock (writing) { blocked = !TryLoad(); }
            if (blocked) lock (state) timer.Change(1000, Timeout.Infinite);
        }

        bool TryLoad()
        {
            bool main = File.Exists(path);
            foreach (var file in new[] { path, path + ".bak" })
            {
                if (!File.Exists(file)) continue;
                string text;
                try { text = File.ReadAllText(file, Encoding.UTF8); }
                catch (IOException) { return false; }
                catch (UnauthorizedAccessException) { return false; }
                var data = Json.Parse(text) as Dictionary<string, object>;
                bool whole = data != null && read(data, false);
                // the copy first: were it to fail after the merge, the next try would bring back what has been deleted since
                if (!whole && !Aside(file, data == null)) return false;
                if (data != null)
                {
                    read(data, true);
                    if (file != path || !whole) Changed();
                    return true;
                }
            }
            if (main) Changed();
            return true;
        }

        bool Aside(string file, bool move)
        {
            try
            {
                string to = file + ".broken-" + Stamp();
                if (move) File.Move(file, to); else File.Copy(file, to);
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        /// <summary>Something changed: save soon. Cheap, and safe to call with the data locked.</summary>
        public void Changed()
        {
            lock (state)
            {
                if (disposed) return;
                if (!dirty) since.Restart();
                dirty = true;
                timer.Change(Math.Max(0, Math.Min(delay, LongestDelay - (int)since.ElapsedMilliseconds)), Timeout.Infinite);
            }
        }

        /// <summary>The next save leaves no older content in the .bak either: it becomes a copy of the new file.</summary>
        public void ForgetBackup() { lock (state) forget = true; }

        /// <summary>Saves now what is waiting, for the end of the Windows session.</summary>
        /// <returns>false when it could not; it is tried again later</returns>
        public bool Flush()
        {
            bool late = false, done = Write(ref late);
            var l = Loaded;
            if (late && l != null) l();
            return done;
        }

        bool Write(ref bool late)
        {
            lock (writing)
            {
                if (blocked)
                {
                    if (!TryLoad())
                    {
                        // often at first, then now and then
                        lock (state) if (!disposed) timer.Change(++tries < 20 ? 500 : 5000, Timeout.Infinite);
                        return false;
                    }
                    blocked = false;
                    late = true;
                }
                bool clean;
                lock (state) { if (!dirty) return true; dirty = false; clean = forget; forget = false; }
                bool saved = false;
                try
                {
                    var bytes = new UTF8Encoding(false).GetBytes(Json.Write(content()));
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    string tmp = path + ".tmp";
                    using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        f.Write(bytes, 0, bytes.Length);
                        f.Flush(true);
                    }
                    if (File.Exists(path)) File.Replace(tmp, path, path + ".bak", true);
                    else File.Move(tmp, path);
                    if (clean) File.Copy(path, path + ".bak", true);
                    saved = true;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                finally
                {
                    if (!saved) lock (state) { forget |= clean; dirty = true; since.Restart(); if (!disposed) timer.Change(5000, Timeout.Infinite); }      // busy or full: again later
                }
                return saved;
            }
        }

        public void Dispose()
        {
            lock (state) disposed = true;
            timer.Dispose();
            // whoever holds the file for a moment is waited for; more than that would hold up closing
            bool done = false;
            for (int i = 0; i < 10 && !done; i++)
            {
                if (i > 0) Thread.Sleep(60);
                Guard("last save", () => done = Flush());
            }
        }

        // ---- reading values back ----

        public static string Time(DateTime t) { return t.ToString("o", CultureInfo.InvariantCulture); }

        public static bool Time(object o, string key, out DateTime t)
        {
            return DateTime.TryParseExact(Json.Str(o, key) ?? "", "o", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out t);
        }
    }

    sealed class Reminder
    {
        public string Id, Text;
        public DateTime Due;            // UTC
        /// <summary>Ticked off by the user.</summary>
        public bool Done;
        /// <summary>Has been announced.</summary>
        public bool Rang;
        /// <summary>The user was really shown that it rang.</summary>
        public bool Shown;
        public Reminder Copy() { return (Reminder)MemberwiseClone(); }
    }

    sealed class Countdown
    {
        public string Id, Text;
        public TimeSpan Length;
        public bool Paused;
        internal TimeSpan End, Rest;    // in uptime while running; what is left while paused
        internal DateTime Rang;         // UTC, once it has rung
        internal bool Shown;
        internal DateTime Seen;         // UTC, when it was shown
        /// <param name="uptime">IAlarm.Uptime, as Reminders.Left does</param>
        public TimeSpan Left(TimeSpan uptime) { var t = Paused ? Rest : End - uptime; return t < TimeSpan.Zero ? TimeSpan.Zero : t; }
        public Countdown Copy() { return (Countdown)MemberwiseClone(); }
    }

    /// <summary>Something whose time has come.</summary>
    sealed class Ring
    {
        public string Id, Text;
        public bool IsTimer;
        /// <summary>It came due while the app was not running.</summary>
        public bool Missed;
        public DateTime Due;            // UTC
    }

    /// <summary>
    /// Reminders and countdown timers. One timer, set to the nearest due time; none when nothing waits.
    /// Events come on a pool thread. Reminders follow the wall clock, countdowns the time that really passes.
    /// </summary>
    sealed class Reminders : IDisposable
    {
        public static readonly int[] Presets = { 1, 3, 5, 10, 15, 30, 45, 60 };      // minutes
        /// <summary>A timer that rang, was shown and then ignored is kept this long.</summary>
        static readonly TimeSpan RungKept = TimeSpan.FromDays(1);
        /// <summary>Longest sleep: should Windows not say that it slept, nothing is later than this.</summary>
        public static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(10);

        readonly IAlarm alarm;
        readonly JsonFile file;
        readonly object gate = new object();
        readonly List<Reminder> list = new List<Reminder>();
        readonly List<Countdown> timers = new List<Countdown>();
        readonly Dictionary<string, Countdown> rungTimers = new Dictionary<string, Countdown>();     // until dealt with
        readonly HashSet<string> unshown = new HashSet<string>();    // rang before, never shown: to be told again
        readonly HashSet<string> missed = new HashSet<string>();     // read from the file already overdue
        bool started, stopped, disposed;

        /// <summary>One call for everything that is due at the same moment.</summary>
        public event Action<IList<Ring>> Due;
        /// <summary>Something was added, changed or removed.</summary>
        public event Action Changed;

        public Reminders(string folder, IAlarm alarm)
        {
            this.alarm = alarm;
            file = new JsonFile(folder, "reminders.json", Snapshot);
            file.Loaded += OnLoaded;
            file.Load(Read);
            alarm.Jumped += OnJump;
        }

        /// <summary>The saved reminders are not in yet, because something holds their file. What is added meanwhile is kept.</summary>
        public bool Loading { get { return file.Blocked; } }
        /// <summary>Saves now what is waiting. False when it could not.</summary>
        public bool Flush() { return file.Flush(); }

        /// <summary>Call after subscribing, and again after Stop: reports what was missed or never shown, and sets the timer.</summary>
        public void Start()
        {
            lock (gate)
            {
                if (stopped)
                {
                    foreach (var r in list) if (!r.Done && !r.Rang && r.Due <= alarm.UtcNow) missed.Add(r.Id);
                    foreach (var c in timers) if (!c.Paused && c.End <= alarm.Uptime) missed.Add(c.Id);
                }
                foreach (var r in list) if (!r.Done && r.Rang && !r.Shown) unshown.Add(r.Id);
                foreach (var c in rungTimers.Values) if (!c.Shown) unshown.Add(c.Id);
                started = true; stopped = false;
            }
            Check();
        }

        /// <summary>Nothing rings until Start. Nothing is written here and now: what waits is saved a moment later as usual.</summary>
        public void Stop()
        {
            lock (gate) { if (!started) return; started = false; stopped = true; alarm.Stop(); }
        }

        /// <summary>Timers that rang and have not been dealt with.</summary>
        public IList<Ring> Rung { get { lock (gate) { DropIgnored(); return rungTimers.Values.Select(c => new Ring { Id = c.Id, Text = c.Text, IsTimer = true, Due = c.Rang }).OrderBy(r => r.Due).ToList(); } } }

        /// <summary>Something has come due and is not dealt with.</summary>
        public bool AnyDue { get { lock (gate) { DropIgnored(); return rungTimers.Count > 0 || list.Any(r => !r.Done && r.Due <= alarm.UtcNow); } } }

        bool Ignored(Countdown c) { return c.Shown && alarm.UtcNow - c.Seen > RungKept; }

        void DropIgnored()      // with the gate held
        {
            var old = rungTimers.Values.Where(Ignored).Select(c => c.Id).ToList();
            foreach (var id in old) rungTimers.Remove(id);
            if (old.Count > 0) file.Changed();
        }

        /// <summary>Done with a timer that rang.</summary>
        public bool Dismiss(string id)
        {
            bool gone;
            lock (gate) gone = rungTimers.Remove(id);
            if (gone) Touch();
            return gone;
        }

        /// <summary>The user was shown these; they are not told again at the next start.</summary>
        public void MarkShown(IEnumerable<string> ids)
        {
            var set = new HashSet<string>(ids);
            lock (gate)
            {
                foreach (var r in list) if (set.Contains(r.Id) && r.Rang) r.Shown = true;
                foreach (var c in rungTimers.Values) if (!c.Shown && set.Contains(c.Id)) { c.Shown = true; c.Seen = alarm.UtcNow; }
            }
            file.Changed();
        }

        public IList<Reminder> All { get { lock (gate) return list.OrderBy(r => r.Due).Select(r => r.Copy()).ToList(); } }
        public IList<Countdown> Timers { get { lock (gate) return timers.Select(t => t.Copy()).ToList(); } }
        public TimeSpan Left(Countdown c) { return c.Left(alarm.Uptime); }

        public Reminder Add(string text, DateTime dueUtc)
        {
            var r = new Reminder { Id = NewId(), Text = text ?? "", Due = Utc(dueUtc) };
            lock (gate) list.Add(r);
            Touch();
            return r.Copy();
        }

        public bool Edit(string id, string text, DateTime dueUtc)
        {
            return With(id, r =>
            {
                if (r.Due != Utc(dueUtc)) { r.Due = Utc(dueUtc); r.Rang = false; r.Shown = false; r.Done = false; }
                r.Text = text ?? "";
            });
        }

        public bool SetDone(string id, bool done)
        {
            // one that is un-ticked after its time does not ring again
            return With(id, r => { r.Done = done; if (!done && r.Due <= alarm.UtcNow) r.Rang = r.Shown = true; });
        }

        public bool Remove(string id)
        {
            bool gone;
            lock (gate) gone = list.RemoveAll(r => r.Id == id) > 0;
            if (gone) Touch();
            return gone;
        }

        public void ClearDone()
        {
            lock (gate) list.RemoveAll(r => r.Done);
            Touch();
        }

        /// <summary>Again in so many minutes: a reminder moves, a timer that rang starts anew.</summary>
        public bool Snooze(string id, int minutes)
        {
            if (minutes <= 0) return false;
            if (With(id, r => { r.Due = alarm.UtcNow.AddMinutes(minutes); r.Rang = false; r.Shown = false; r.Done = false; })) return true;
            lock (gate)
            {
                Countdown c;
                if (!rungTimers.TryGetValue(id, out c)) return false;
                rungTimers.Remove(id);
                c.Length = TimeSpan.FromMinutes(minutes);
                c.End = alarm.Uptime + c.Length;
                c.Shown = false;
                timers.Add(c);
            }
            Touch();
            return true;
        }

        /// <returns>null when the length is not between a moment and a year</returns>
        public Countdown StartTimer(TimeSpan length, string text = "")
        {
            if (length <= TimeSpan.Zero || length > TimeSpan.FromDays(366)) return null;
            var c = new Countdown { Id = NewId(), Text = text ?? "", Length = length, End = alarm.Uptime + length };
            lock (gate) timers.Add(c);
            Touch();
            return c.Copy();
        }

        public bool Pause(string id) { return Timer(id, c => { if (c.Paused) return false; c.Rest = c.Left(alarm.Uptime); c.Paused = true; return true; }); }
        public bool Resume(string id) { return Timer(id, c => { if (!c.Paused) return false; c.End = alarm.Uptime + c.Rest; c.Paused = false; return true; }); }
        public bool Cancel(string id) { return Timer(id, c => timers.Remove(c)); }

        bool With(string id, Action<Reminder> change)
        {
            lock (gate)
            {
                var r = list.FirstOrDefault(x => x.Id == id);
                if (r == null) return false;
                change(r);
            }
            Touch();
            return true;
        }

        bool Timer(string id, Func<Countdown, bool> change)
        {
            lock (gate)
            {
                var c = timers.FirstOrDefault(x => x.Id == id);
                if (c == null || !change(c)) return false;
            }
            Touch();
            return true;
        }

        static string NewId() { return Guid.NewGuid().ToString("N"); }
        static DateTime Utc(DateTime t) { return t.Kind == DateTimeKind.Local ? t.ToUniversalTime() : DateTime.SpecifyKind(t, DateTimeKind.Utc); }

        void Touch()
        {
            file.Changed();
            lock (gate) Arm();
            Tell();
        }

        // one listener's fault must not keep the others from hearing, or end the process from a timer thread
        void Tell()
        {
            var c = Changed;
            if (c != null) foreach (Action one in c.GetInvocationList()) JsonFile.Guard("listener", one);
        }

        void OnJump() { file.Changed(); Check(); }      // a countdown's end on the wall clock has moved
        void OnRing() { Check(); }
        void OnLoaded() { Check(); Tell(); }

        void Check()
        {
            var rings = new List<Ring>();
            lock (gate)
            {
                if (!started || disposed) return;
                DateTime now = alarm.UtcNow;
                TimeSpan up = alarm.Uptime;
                foreach (var r in list)
                {
                    bool again = unshown.Remove(r.Id);
                    if (r.Done || !again && (r.Rang || r.Due > now)) continue;
                    r.Rang = true;
                    rings.Add(new Ring { Id = r.Id, Text = r.Text, Due = r.Due, Missed = missed.Remove(r.Id) || again });
                }
                foreach (var c in rungTimers.Values)
                    if (unshown.Remove(c.Id)) rings.Add(new Ring { Id = c.Id, Text = c.Text, IsTimer = true, Due = c.Rang, Missed = true });
                foreach (var c in timers.Where(t => !t.Paused && t.End <= up).ToList())
                {
                    timers.Remove(c);
                    rungTimers[c.Id] = c;
                    c.Rang = now + (c.End - up); c.Shown = false;
                    rings.Add(new Ring { Id = c.Id, Text = c.Text, IsTimer = true, Due = c.Rang, Missed = missed.Remove(c.Id) });
                }
                if (rings.Count > 0) file.Changed();
                Arm();
            }
            if (rings.Count == 0) return;
            // on disk that it rang, whatever happens next; and announced even if that fails
            JsonFile.Guard("save", () => file.Flush());
            var due = Due;
            var sorted = rings.OrderBy(r => r.Due).ToList();
            if (due != null) foreach (Action<IList<Ring>> one in due.GetInvocationList()) { var listener = one; JsonFile.Guard("listener", () => listener(sorted)); }
            Tell();
        }

        void Arm()
        {
            if (!started || disposed) return;
            var waits = list.Where(r => !r.Done && !r.Rang).Select(r => r.Due - alarm.UtcNow)
                .Concat(timers.Where(t => !t.Paused).Select(t => t.End - alarm.Uptime)).ToList();
            if (waits.Count == 0) { alarm.Stop(); return; }
            var wait = waits.Min();
            // a timer can ring a few milliseconds early: never spin on that
            if (wait < TimeSpan.FromMilliseconds(15)) wait = TimeSpan.FromMilliseconds(15);
            alarm.Set(wait > LongestWait ? LongestWait : wait, OnRing);
        }

        object Snapshot()
        {
            lock (gate)
                return new Dictionary<string, object>
                {
                    { "reminders", list.Select(r => new Dictionary<string, object> { { "id", r.Id }, { "text", r.Text }, { "due", JsonFile.Time(r.Due) }, { "done", r.Done }, { "rang", r.Rang }, { "shown", r.Shown } }).ToList() },
                    { "timers", timers.Select(c => new Dictionary<string, object> { { "id", c.Id }, { "text", c.Text }, { "length", (long)c.Length.TotalMilliseconds }, { "paused", c.Paused },
                        { "left", (long)c.Rest.TotalMilliseconds }, { "ends", c.Paused ? "" : JsonFile.Time(alarm.UtcNow + (c.End - alarm.Uptime)) } }).ToList() },
                    { "rung", rungTimers.Values.Select(c => new Dictionary<string, object> { { "id", c.Id }, { "text", c.Text }, { "length", (long)c.Length.TotalMilliseconds },
                        { "due", JsonFile.Time(c.Rang) }, { "shown", c.Shown }, { "seen", JsonFile.Time(c.Shown ? c.Seen : c.Rang) } }).ToList() }
                };
        }

        bool Read(Dictionary<string, object> data, bool merge)
        {
            lock (gate)
            {
            bool whole = data.ContainsKey("reminders") && data.ContainsKey("timers");
            foreach (var o in Json.List(data, "reminders"))
            {
                DateTime due;
                string id = Json.Str(o, "id"), text = Json.Str(o, "text");
                if (id == null || text == null || !JsonFile.Time(o, "due", out due)) { whole = false; continue; }
                if (!merge || list.Any(x => x.Id == id)) continue;
                var r = new Reminder { Id = id, Text = text, Due = Utc(due), Done = Json.Flag(o, false, "done"), Rang = Json.Flag(o, false, "rang") };
                r.Shown = Json.Flag(o, r.Rang, "shown");      // an older file: what rang then was shown then
                list.Add(r);
                if (!r.Done && r.Rang && !r.Shown) unshown.Add(id);
                if (r.Due <= alarm.UtcNow) missed.Add(id);
            }
            foreach (var o in Json.List(data, "timers"))
            {
                DateTime ends = default(DateTime);
                long length, left = 0;
                string id = Json.Str(o, "id"), text = Json.Str(o, "text");
                bool paused = Json.Flag(o, false, "paused");
                const long Year = 366L * 86400000;
                if (id == null || text == null || !long.TryParse(Json.Str(o, "length"), out length) || length <= 0 || length > Year
                    || (paused ? !long.TryParse(Json.Str(o, "left"), out left) || left < 0 || left > Year : !JsonFile.Time(o, "ends", out ends))) { whole = false; continue; }
                if (!merge || timers.Any(x => x.Id == id) || rungTimers.ContainsKey(id)) continue;
                var c = new Countdown { Id = id, Text = text, Length = TimeSpan.FromMilliseconds(length), Paused = paused, Rest = TimeSpan.FromMilliseconds(left) };
                if (!paused)
                {
                    var rest = Utc(ends) - alarm.UtcNow;
                    if (rest > c.Length) rest = c.Length;      // the clock was set back while the app was off
                    c.End = alarm.Uptime + rest;
                }
                timers.Add(c);
                if (!paused && c.End <= alarm.Uptime) missed.Add(id);
            }
            foreach (var o in Json.List(data, "rung"))         // not in older files
            {
                DateTime due;
                long length;
                string id = Json.Str(o, "id"), text = Json.Str(o, "text");
                if (id == null || text == null || !long.TryParse(Json.Str(o, "length"), out length) || length <= 0 || length > 366L * 86400000 || !JsonFile.Time(o, "due", out due)) { whole = false; continue; }
                if (!merge || timers.Any(x => x.Id == id) || rungTimers.ContainsKey(id)) continue;
                var c = new Countdown { Id = id, Text = text, Length = TimeSpan.FromMilliseconds(length), Rang = Utc(due), Shown = Json.Flag(o, false, "shown") };
                DateTime seen;
                c.Seen = JsonFile.Time(o, "seen", out seen) ? Utc(seen) : c.Rang;
                if (Ignored(c)) continue;
                rungTimers[id] = c;
                if (!c.Shown) unshown.Add(id);
            }
            return whole;
            }
        }

        /// <summary>Writes what is pending. The alarm stays the caller's to dispose.</summary>
        public void Dispose()
        {
            lock (gate)
            {
                if (disposed) return;
                disposed = true;
                alarm.Jumped -= OnJump;
                alarm.Stop();
            }
            file.Dispose();
        }
    }
}
