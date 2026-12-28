using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace BetterNotifications
{
    /// <summary>An app as the counting knows it. Id is kept in the file; Path is only for the picture and never stored.</summary>
    sealed class ScreenApp { public string Id = "", Name = "", Path = ""; }

    /// <summary>What the counting asks Windows. Replaced by a fake in tests.</summary>
    interface IScreenWorld
    {
        /// <summary>Milliseconds the PC has been awake. Setting the clock does not move it and sleep is not in it.</summary>
        long Now { get; }
        /// <summary>The same with sleep in it: tells a clock that was set from a night's sleep.</summary>
        long Up { get; }
        DateTime Local { get; }
        /// <summary>Milliseconds since the last key or mouse movement.</summary>
        long Quiet { get; }
        /// <summary>A game or a video fills the screen in front and keeps it from going dark.</summary>
        bool Playing { get; }
        /// <summary>The app in front now, or null for the desktop, the lock screen and this app itself. Not on the UI thread.</summary>
        ScreenApp Front();
        /// <param name="front">another window came to the front</param>
        /// <param name="locked">locked, or this session is not on the screen; and back</param>
        /// <param name="asleep">the PC goes to sleep; and back</param>
        void Listen(Action front, Action<bool> locked, Action<bool> asleep);
        void Unlisten();
        /// <summary>The one timer there is. Negative: none.</summary>
        void Later(long ms, Action what);
        /// <summary>Away from the UI thread, one after the other.</summary>
        void Run(Action what);
    }

    sealed class ScreenRow { public ScreenApp App; public long Ms; }

    /// <summary>What the page shows: seven days, the last is today.</summary>
    sealed class ScreenView
    {
        public DateTime Today;
        public long[] Days = new long[7];
        public List<ScreenRow> TodayApps = new List<ScreenRow>(), WeekApps = new List<ScreenRow>();
    }

    /// <summary>
    /// How long each app was in front. Windows tells when another window comes to the front; a timer that runs every few minutes
    /// only looks whether somebody is still there. Kept is, for each day, the id and name of an app and a number of milliseconds:
    /// no window titles, no addresses, no times of day. One file, encrypted for this Windows account, at most 30 days.
    /// </summary>
    sealed class ScreenTime : IDisposable
    {
        public static ScreenTime Current;
        public const string FileName = "screentime.dat";
        public const int KeepDays = 30;
        public const long IdleMs = 5 * 60000, SaveMs = 3 * 60000, AwayLook = 20000, PlayLook = 60000, RestLook = 24 * 3600000L;
        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("BetterNotifications ScreenTime 1");

        readonly string folder;
        readonly IScreenWorld world;
        readonly Action<Action> post;
        readonly Saver saver;
        readonly object gate = new object();
        readonly SortedDictionary<DateTime, Dictionary<string, long>> days = new SortedDictionary<DateTime, Dictionary<string, long>>();
        readonly Dictionary<string, ScreenApp> apps = new Dictionary<string, ScreenApp>(StringComparer.Ordinal);

        bool on, begun, loaded, dirty, wipe, locked, asleep, disposed, noted, aged;
        ScreenApp front;
        bool counting;             // the time since "from" belongs to the app in front
        long from, savedAt;
        DateTime fromLocal, dayLocal;
        long dayUp;                // when dayLocal was read
        // The last day the app ran on, by a clock that could be trusted; and one that did not fit to it. Without them old days
        // would stay for ever on a PC that is off every midnight, or a wrong clock would delete everything
        DateTime seen, doubted;

        /// <summary>For the page, on the UI thread: saving or deleting works again, or does not; the file has been read.</summary>
        public event Action Changed;

        public ScreenTime(string folder, IScreenWorld world, Action<Action> post, Action<string> log = null)
        {
            this.folder = folder; this.world = world; this.post = post;
            saver = new Saver("Screen time", 0, log ?? Log.Write);
            saver.Tried = Tell;
        }

        string In(string name) { return Path.Combine(folder, name); }
        void Tell() { post(() => { var c = Changed; if (c != null) c(); }); }

        /// <summary>What is stored has not been read yet.</summary>
        public bool Loading { get { lock (gate) return !loaded; } }
        /// <summary>The file cannot be written, and has not been for a while.</summary>
        public bool Broken { get { return saver.Stuck; } }
        /// <summary>The user has deleted everything and the file still resists.</summary>
        public bool NotDeleted { get { lock (gate) return wipe && saver.Failed; } }

        /// <summary>UI thread. Off: nothing is listened to or counted; what is stored stays until its 30 days are over, looked at once a day.</summary>
        public void Switch(bool to)
        {
            bool start = false, first;
            long now = world.Now;
            bool play = Plays();
            lock (gate)
            {
                if (disposed) return;
                first = !begun;
                begun = true;
                if (first) { dayLocal = world.Local; dayUp = world.Up; }
                if (to != on)
                {
                    if (!to) Settle(now, play);
                    on = to;
                    start = to;
                    front = null; counting = false; locked = asleep = false;
                    from = savedAt = now; fromLocal = world.Local;
                    dayLocal = fromLocal; dayUp = world.Up;
                }
            }
            if (first) world.Run(Load);          // also while it is off: old days have to go
            if (start)
            {
                world.Listen(() => { long at = world.Now; world.Run(() => LookAgain(at)); }, v => Away(v, true), v => Away(v, false));
                world.Run(() => LookAgain(world.Now));
            }
            else if (!to && !first) { world.Unlisten(); Save(true); world.Run(Rest); }
        }

        /// <summary>Who is in front now?</summary>
        void LookAgain(long at)
        {
            lock (gate) if (!on) return;
            if (Loading) Load();
            var app = world.Front();
            Step(at, true, app);
            Sweep();
            Save(false);
        }

        /// <summary>Switched off: one look a day while anything is stored, so that old days go.</summary>
        void Rest()
        {
            lock (gate) if (on || disposed) return;
            if (Loading) { Load(); return; }          // comes back here
            lock (gate) if (!on) Turn(world.Local);
            bool left = Sweep();
            Save(true);
            // Within the gate: switched on meanwhile, its own look must not be overwritten
            lock (gate) if (!on && !disposed) world.Later(left || days.Count > 0 ? RestLook : -1, () => world.Run(Rest));
        }

        /// <summary>Damaged files that were set aside go after thirty days too, but only once a day has turned honestly.</summary>
        /// <returns>true if any is left</returns>
        bool Sweep()
        {
            bool go;
            lock (gate) { if (on && !aged) return false; go = aged; aged = false; }
            bool left = false, gone = false;
            var now = world.Local;
            try
            {
                foreach (var f in Damaged())
                {
                    var at = File.GetLastWriteTime(f);
                    if (go && at < now.AddDays(-KeepDays)) { File.Delete(f); gone = true; continue; }
                    left = true;
                    if (go && at > now.AddDays(1)) File.SetLastWriteTime(f, now);       // set aside under a wrong clock: its days count from now
                }
            }
            catch (Exception ex) { Log.Write("Screen time could not be tidied up: " + ex.GetType().Name); left = true; }
            // The file may have been there for its date alone
            if (gone) lock (gate) dirty = true;
            return left;
        }

        void Away(bool away, bool byLock)
        {
            bool play = Plays();
            lock (gate)
            {
                if (!on || (byLock ? locked : asleep) == away) return;
                if (away) Settle(world.Now, play);
                if (byLock) locked = away; else asleep = away;
                counting = false;
                from = world.Now; fromLocal = world.Local;
            }
            if (away) { world.Later(-1, null); Save(true); }
            else world.Run(() => LookAgain(world.Now));
        }

        bool Plays() { return world.Quiet >= IdleMs && world.Playing; }

        void Step(long at, bool look, ScreenApp app)
        {
            bool play = Plays();
            long wait = -1;
            lock (gate)
            {
                if (!on) return;
                Settle(at, play);
                if (look) front = app;
                if (!locked && !asleep)
                {
                    long quiet = world.Quiet;
                    wait = !loaded ? 5000 : !counting ? AwayLook : quiet >= IdleMs ? PlayLook : Math.Min(SaveMs, IdleMs - quiet + 100);
                }
            }
            world.Later(wait, () => world.Run(() => LookAgain(world.Now)));
        }

        /// <summary>Books the time up to now and finds out whether it goes on. With the gate held.</summary>
        void Settle(long now, bool play)
        {
            if (!on) return;
            now = Math.Max(now, from);          // what was asked for before something newer was booked
            long quiet = world.Quiet;
            var local = world.Local;
            bool here = !locked && !asleep && (quiet < IdleMs || play);
            // Where the clock should be if it had only gone on. If it was set, or the PC slept, all of it belongs to the day it began on
            bool set = Math.Abs((local - fromLocal).TotalMilliseconds - (now - from)) > 2 * 60000;
            if (counting && front != null)
            {
                // Nobody there: it ends five minutes after the last sign of somebody
                long until = here ? now : Math.Max(from, now - Math.Max(0, quiet - IdleMs));
                if (set) Add(fromLocal.Date, front, until - from); else Book(front, until - from, local.AddMilliseconds(until - now));
            }
            // Somebody is back, since the last movement at the latest
            else if (!counting && here && !play && front != null) Book(front, Math.Min(now - from, quiet), local);
            counting = here;
            from = now; fromLocal = local;

            Turn(local);
        }

        /// <summary>Has a new day begun, without anybody setting the clock? Then the old ones may go. With the gate held.</summary>
        void Turn(DateTime local)
        {
            long up = world.Up;
            bool honest = Math.Abs((local - dayLocal).TotalMilliseconds - (up - dayUp)) < 90 * 60000;       // summer time is no trick
            if (honest && local.Date == dayLocal.Date) return;
            if (honest) { seen = local.Date; doubted = DateTime.MinValue; dirty = true; Prune(local.Date); aged = true; }
            dayLocal = local; dayUp = up;
        }

        /// <summary>
        /// May this day be believed, so that old ones can go? If it is up to 30 days after the last one that was; or, after a long
        /// time away, once a second day fits to the first. The same wrong day twice proves nothing. With the gate held.
        /// </summary>
        bool Believe(DateTime today)
        {
            var last = seen != DateTime.MinValue ? seen : days.Keys.LastOrDefault(d => d < today);       // older files have no date
            bool fits = last != DateTime.MinValue && today >= last && today <= last.AddDays(KeepDays)
                || doubted != DateTime.MinValue && today > doubted && today <= doubted.AddDays(KeepDays);
            DateTime s = fits ? today : seen, d2 = fits ? DateTime.MinValue : today;
            if (s != seen || d2 != doubted) { seen = s; doubted = d2; dirty = true; }
            return fits;
        }

        /// <summary>Time that ended at "end", over midnight if need be.</summary>
        void Book(ScreenApp app, long ms, DateTime end)
        {
            long today = Math.Min(ms, (long)end.TimeOfDay.TotalMilliseconds);
            Add(end.Date, app, today);
            Add(end.Date.AddDays(-1), app, ms - today);
        }

        void Add(DateTime day, ScreenApp app, long ms)
        {
            if (ms <= 0) return;
            Dictionary<string, long> d;
            if (!days.TryGetValue(day, out d)) days[day] = d = new Dictionary<string, long>(StringComparer.Ordinal);
            long had;
            d.TryGetValue(app.Id, out had);
            d[app.Id] = had + ms;
            Know(app);
            dirty = true;
        }

        void Know(ScreenApp app)
        {
            ScreenApp k;
            if (!apps.TryGetValue(app.Id, out k)) { apps[app.Id] = new ScreenApp { Id = app.Id, Name = app.Name, Path = app.Path }; return; }
            if (app.Name.Length > 0) k.Name = app.Name;
            if (app.Path.Length > 0) k.Path = app.Path;
        }

        /// <summary>Days that are over 30 days old go. Not after the clock has been set: a wrong year must not take everything.</summary>
        void Prune(DateTime today)
        {
            foreach (var d in days.Keys.Where(d => d <= today.AddDays(-KeepDays)).ToList()) { days.Remove(d); dirty = true; }
            while (days.Count > KeepDays + 1) { days.Remove(days.Keys.First()); dirty = true; }        // with days of a wrong clock among them
            var used = new HashSet<string>(days.Values.SelectMany(d => d.Keys), StringComparer.Ordinal);
            foreach (var id in apps.Keys.Where(id => !used.Contains(id)).ToList()) apps.Remove(id);
        }

        // ------------------------------------------------------------------ the page

        /// <summary>UI thread; up to this moment.</summary>
        public ScreenView Read()
        {
            Step(world.Now, false, null);
            lock (gate)
            {
                var v = new ScreenView { Today = world.Local.Date };
                var week = new Dictionary<string, long>(StringComparer.Ordinal);
                for (int i = 0; i < 7; i++)
                {
                    Dictionary<string, long> d;
                    if (!days.TryGetValue(v.Today.AddDays(i - 6), out d)) continue;
                    v.Days[i] = d.Values.Sum();
                    foreach (var kv in d) { long had; week.TryGetValue(kv.Key, out had); week[kv.Key] = had + kv.Value; }
                    if (i == 6) v.TodayApps = Rows(d);
                }
                v.WeekApps = Rows(week);
                return v;
            }
        }

        List<ScreenRow> Rows(Dictionary<string, long> d)
        {
            return d.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).Select(kv =>
            {
                var a = apps[kv.Key];
                return new ScreenRow { App = new ScreenApp { Id = a.Id, Name = a.Name, Path = a.Path }, Ms = kv.Value };
            }).ToList();
        }

        /// <summary>Deletes all of it, on the disk too, damaged files that were set aside included.</summary>
        public void Forget()
        {
            lock (gate)
            {
                days.Clear(); apps.Clear();
                from = world.Now; fromLocal = world.Local;
                loaded = true; wipe = true; dirty = false;
            }
            saver.Put(Sync, true);
            Tell();
        }

        /// <summary>Anything that belongs on another thread than the UI's, such as reading a picture.</summary>
        public void Run(Action a) { world.Run(a); }

        // ------------------------------------------------------------------ the file

        void Save(bool now)
        {
            lock (gate)
            {
                if (!loaded || !dirty || !now && world.Now - savedAt < SaveMs) return;       // never over what has not been read
                dirty = false;
                savedAt = world.Now;
            }
            saver.Put(Sync, true);
        }

        void Sync()
        {
            bool clean;
            byte[] bytes;
            // Without any days it is only there for the date, and that only while a damaged file waits for its end
            bool waits = Damaged().Length > 0;
            lock (gate) { clean = wipe; bytes = days.Count == 0 && (clean || !waits) ? null : Encode(); }
            if (clean)
            {
                var steps = new Saver.Steps();
                foreach (var f in Ours()) { var file = f; steps.Try(() => File.Delete(file)); }
                steps.Done();
                lock (gate) wipe = false;
            }
            if (bytes != null) Saver.WriteWhole(In(FileName), bytes);
            else if (File.Exists(In(FileName))) File.Delete(In(FileName));
        }

        /// <summary>The file, what is left of a write that was cut off, and damaged ones.</summary>
        string[] Ours() { return Directory.Exists(folder) ? Directory.GetFiles(folder, FileName + "*") : new string[0]; }

        string[] Damaged() { return Ours().Where(f => f.IndexOf(".broken-", StringComparison.Ordinal) > 0).ToArray(); }

        void Load()
        {
            lock (gate) if (loaded) return;
            byte[] raw = null;
            try
            {
                if (File.Exists(In(FileName))) raw = File.ReadAllBytes(In(FileName));
            }
            catch (Exception ex) { Later(ex); return; }

            SortedDictionary<DateTime, Dictionary<string, long>> old = null;
            var names = new List<ScreenApp>();
            DateTime s = DateTime.MinValue, d2 = DateTime.MinValue;
            if (raw != null)
            {
                old = Decode(raw, names, out s, out d2);
                if (old == null)
                {
                    // Not ours to destroy: moved out of the way as it is. If even that fails, all of this is tried again
                    try
                    {
                        string to = In(FileName) + ".broken-" + JsonFile.Stamp();
                        File.Move(In(FileName), to);
                        File.SetLastWriteTime(to, world.Local);       // its 30 days count from now
                    }
                    catch (Exception ex) { Later(ex); return; }
                    Log.Write("Screen time could not be understood and was set aside.");
                }
            }
            lock (gate)
            {
                if (loaded) return;       // deleted meanwhile
                loaded = true;
                bool had = dirty;
                foreach (var a in names) if (!apps.ContainsKey(a.Id)) apps[a.Id] = a;
                if (old != null)
                    foreach (var d in old)
                        foreach (var kv in d.Value) Add(d.Key, apps[kv.Key], kv.Value);
                dirty = had;
                seen = s; doubted = d2;
                if (Believe(world.Local.Date)) { Prune(world.Local.Date); aged = true; }
            }
            Save(true);
            Tell();
            Rest();
        }

        void Later(Exception ex)
        {
            if (!noted) Log.Write("Screen time could not be read: " + ex.GetType().Name);
            noted = true;
            bool off;
            lock (gate) off = !on && !disposed;
            if (off) world.Later(30000, () => world.Run(Load));       // else the next look tries again
        }

        const string DayFormat = "yyyy-MM-dd";

        static string Day(DateTime d) { return d == DateTime.MinValue ? "" : d.ToString(DayFormat, CultureInfo.InvariantCulture); }
        /// <returns>MinValue if there is none</returns>
        static DateTime Day(object data, string key)
        {
            DateTime d;
            return DateTime.TryParseExact(Json.At(data, key) as string, DayFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out d) ? d : DateTime.MinValue;
        }

        byte[] Encode()
        {
            var text = Json.Write(new Dictionary<string, object>
            {
                { "version", 1 },
                { "seen", Day(seen) },
                { "doubted", Day(doubted) },
                { "apps", apps.Values.ToDictionary(a => a.Id, a => (object)a.Name) },
                { "days", days.ToDictionary(d => d.Key.ToString(DayFormat, CultureInfo.InvariantCulture), d => (object)d.Value) }
            });
            return ProtectedData.Protect(Encoding.UTF8.GetBytes(text), Entropy, DataProtectionScope.CurrentUser);
        }

        /// <returns>null if it is not what Encode writes</returns>
        static SortedDictionary<DateTime, Dictionary<string, long>> Decode(byte[] raw, List<ScreenApp> names, out DateTime seen, out DateTime doubted)
        {
            seen = doubted = DateTime.MinValue;
            try
            {
                var data = Json.Parse(Encoding.UTF8.GetString(ProtectedData.Unprotect(raw, Entropy, DataProtectionScope.CurrentUser)));
                if (Json.Int(data, 0, "version") != 1) return null;
                foreach (var a in (Dictionary<string, object>)Json.At(data, "apps")) names.Add(new ScreenApp { Id = a.Key, Name = (string)a.Value });
                var known = new HashSet<string>(names.Select(a => a.Id));
                var list = new SortedDictionary<DateTime, Dictionary<string, long>>();
                foreach (var d in (Dictionary<string, object>)Json.At(data, "days"))
                {
                    var day = DateTime.ParseExact(d.Key, DayFormat, CultureInfo.InvariantCulture);
                    var times = ((Dictionary<string, object>)d.Value).ToDictionary(kv => kv.Key, kv => Convert.ToInt64(kv.Value, CultureInfo.InvariantCulture), StringComparer.Ordinal);
                    if (times.Any(t => t.Value < 0 || !known.Contains(t.Key))) return null;
                    list[day] = times;
                }
                seen = Day(data, "seen"); doubted = Day(data, "doubted");
                return list;
            }
            catch (Exception) { return null; }
        }

        /// <summary>For the end of the Windows session: books and writes now.</summary>
        public void Flush()
        {
            bool play = Plays();
            lock (gate) Settle(world.Now, play);
            if (Loading) Load();
            Save(true);
            saver.Flush();
        }

        public void Dispose()
        {
            lock (gate) if (disposed) return;
            if (begun) Flush();
            lock (gate) { disposed = true; on = false; }
            world.Unlisten();
            world.Later(-1, null);
            saver.Dispose();
        }
    }

    /// <summary>The real Windows.</summary>
    sealed class WindowsScreen : IScreenWorld
    {
        delegate void WinEventProc(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

        readonly WinEventProc proc;          // held here, or it would be collected while Windows still calls it
        readonly Timer timer;
        readonly object gate = new object();
        readonly Queue<Action> waiting = new Queue<Action>();
        readonly Dictionary<string, ScreenApp> known = new Dictionary<string, ScreenApp>(StringComparer.OrdinalIgnoreCase);      // only used one at a time, in Run
        bool running;
        IntPtr hook;
        Action front, due;
        Action<bool> locked, asleep;

        public WindowsScreen()
        {
            proc = (h, e, w, o, c, t, m) => { var f = front; if (f != null) f(); };
            timer = new Timer(_ => { Action d; lock (gate) { d = due; due = null; } if (d != null) d(); });
        }

        public long Now { get { ulong t; QueryUnbiasedInterruptTime(out t); return (long)(t / 10000); } }
        public long Up { get { return Recent.Ticks(); } }
        public DateTime Local { get { return DateTime.Now; } }

        public long Quiet
        {
            get
            {
                var i = new LASTINPUTINFO { Size = 8 };
                return GetLastInputInfo(ref i) ? unchecked((uint)Environment.TickCount - i.Time) : 0;
            }
        }

        public bool Playing
        {
            get
            {
                if (Native.IsExclusiveFullscreen()) return true;
                if (!Native.IsFullscreenForeground()) return false;
                IntPtr w = Native.GetForegroundWindow();
                if (IslandForm.IsPlainMaximized(IsZoomed(w), (int)(long)Native.GetWindowLongPtr(w, -16))) return false;
                // Players and games ask Windows to leave the screen on, and stop asking when paused
                uint state;
                return CallNtPowerInformation(16, IntPtr.Zero, 0, out state, 4) == 0 && (state & 2) != 0;
            }
        }

        public ScreenApp Front()
        {
            try
            {
                IntPtr w = Native.GetForegroundWindow();
                if (w == IntPtr.Zero) return null;
                IntPtr inside = WindowsTasks.InnerWindow(w);
                string path, id;
                WindowsTasks.ProgramOf(inside != IntPtr.Zero ? inside : w, out path, out id);
                if (path.Length == 0 && id.Length == 0 || Aside(path, ClassOf(w))) return null;
                if (id.Length == 0)
                {
                    string web = WindowList.AppIdOf(w);           // a site installed as an app is one, not the browser
                    if (AppFocus.IsWebApp(web)) id = web;
                }
                string key = id.Length > 0 ? id : path;
                ScreenApp a;
                if (known.TryGetValue(key, out a)) return a;
                return known[key] = Of(id, path);
            }
            catch (Exception ex) { Log.Write("The app in front could not be told: " + ex.GetType().Name); return null; }
        }

        static ScreenApp Of(string id, string path)
        {
            string name = id.Length > 0 ? AppCatalog.NameOf(id) : null;
            if (string.IsNullOrEmpty(name)) name = WindowsTasks.Described(path, "");
            name = FileNames.Clean(name);
            // Of the path only the file's name: folders can have the user's name in them
            return new ScreenApp { Id = id.Length > 0 ? id : Path.GetFileName(path).ToLowerInvariant() + "|" + name, Name = name, Path = path };
        }

        static readonly string own = UpdateFiles.Self;

        /// <summary>The desktop, the taskbar, the Start menu, the lock screen and this app are nobody's screen time.</summary>
        internal static bool Aside(string path, string windowClass)
        {
            if (Array.IndexOf(Shell, windowClass) >= 0) return true;
            if (path.IndexOf("\\Windows\\SystemApps\\", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return Path.GetFileName(path).Equals("LogonUI.exe", StringComparison.OrdinalIgnoreCase) || path.Equals(own, StringComparison.OrdinalIgnoreCase);
        }

        static readonly string[] Shell = { "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "XamlExplorerHostIslandWindow", "NotifyIconOverflowWindow", "TopLevelWindowForOverflowXamlIsland", "ForegroundStaging", "MultitaskingViewFrame" };

        static string ClassOf(IntPtr w) { var s = new StringBuilder(64); GetClassName(w, s, 64); return s.ToString(); }

        public void Listen(Action front, Action<bool> locked, Action<bool> asleep)
        {
            Unlisten();
            this.front = front; this.locked = locked; this.asleep = asleep;
            hook = SetWinEventHook(3, 3, IntPtr.Zero, proc, 0, 0, 0);
            SystemEvents.SessionSwitch += OnSession;
            SystemEvents.PowerModeChanged += OnPower;
            SystemEvents.TimeChanged += OnTime;
        }

        public void Unlisten()
        {
            if (front == null) return;
            front = null;
            if (hook != IntPtr.Zero) UnhookWinEvent(hook);
            hook = IntPtr.Zero;
            SystemEvents.SessionSwitch -= OnSession;
            SystemEvents.PowerModeChanged -= OnPower;
            SystemEvents.TimeChanged -= OnTime;
        }

        void OnSession(object sender, SessionSwitchEventArgs e)
        {
            var r = e.Reason;
            if (r == SessionSwitchReason.SessionLock || r == SessionSwitchReason.ConsoleDisconnect || r == SessionSwitchReason.RemoteDisconnect) locked(true);
            else if (r == SessionSwitchReason.SessionUnlock || r == SessionSwitchReason.ConsoleConnect || r == SessionSwitchReason.RemoteConnect) locked(false);
        }

        void OnPower(object sender, PowerModeChangedEventArgs e) { if (e.Mode != PowerModes.StatusChange) asleep(e.Mode == PowerModes.Suspend); }

        void OnTime(object sender, EventArgs e) { TimeZoneInfo.ClearCachedData(); }      // else the old time zone would go on

        public void Later(long ms, Action what)
        {
            lock (gate) { due = ms < 0 ? null : what; timer.Change(ms < 0 ? Timeout.Infinite : ms, Timeout.Infinite); }
        }

        public void Run(Action what)
        {
            lock (gate)
            {
                waiting.Enqueue(what);
                if (running) return;
                running = true;
            }
            ThreadPool.QueueUserWorkItem(_ =>
            {
                while (true)
                {
                    Action next;
                    lock (gate) { if (waiting.Count == 0) { running = false; return; } next = waiting.Dequeue(); }
                    try { next(); } catch (Exception ex) { Log.Write("Screen time: " + ex.GetType().Name); }
                }
            });
        }

        [StructLayout(LayoutKind.Sequential)]
        struct LASTINPUTINFO { public uint Size, Time; }

        [DllImport("kernel32.dll")] static extern bool QueryUnbiasedInterruptTime(out ulong time);
        [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO info);
        [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int max);
        [DllImport("powrprof.dll")] static extern int CallNtPowerInformation(int level, IntPtr input, int inputSize, out uint output, int outputSize);
        [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint pid, uint thread, uint flags);
        [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
    }
}
