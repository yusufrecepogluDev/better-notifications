using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace BetterNotifications
{
    enum QuickAct { Lock, Screenshot, Tasks, Sleep, Restart, ShutDown }

    /// <summary>A kind of radio as Windows has it now.</summary>
    struct RadioNow { public bool Present, On, Disabled, Denied; }
    struct ThemeNow { public bool Present, AppsDark, WindowsDark; }
    struct ScreenNow { public int Level; }         // percent

    // What the quick page needs of the computer. All of it is replaced by fakes in tests.
    // Read, Set and Watch come one after another on a lane of their own, never on the UI thread.
    interface IQuickRadios
    {
        void Read(out RadioNow wifi, out RadioNow bluetooth);
        bool Set(bool wifi, bool on);
        IDisposable Watch(Action changed);
    }

    interface IQuickTheme
    {
        ThemeNow Read();
        bool Set(bool dark);
        IDisposable Watch(Action changed);
    }

    interface IQuickScreens
    {
        ScreenNow[] Read();
        bool Set(int index, int percent);
        /// <returns>null when changes made elsewhere cannot be heard</returns>
        IDisposable Watch(Action<int> heard);
    }

    interface IQuickSystem
    {
        bool CanSleep { get; }
        /// <summary>On the UI thread: Windows ties it to the thread that asks.</summary>
        bool Awake(bool on);
        bool Run(QuickAct act);
        bool Open(string uri);
    }

    /// <summary>This app's own pause. UI thread.</summary>
    interface IQuickApp
    {
        bool Muted { get; }
        DateTime MutedUntil { get; }          // MaxValue: until it is switched off
        void Mute(bool on);
        event Action Changed;
    }

    /// <summary>One slider: the level as read back, and what the mouse still wants of it.</summary>
    sealed class QuickLevel
    {
        public bool Known, Present, Fresh, Muted;
        public float Read, Last;             // Last: asked for last, shown until it has been answered
        public float? Want;
        public bool Sending, Dragging;
        public float Shown { get { return Dragging || Sending || Want != null ? Last : Read; } }
    }

    /// <summary>
    /// The switches and sliders of the quick page. It reads while the page is open and follows Windows' events then;
    /// closed, nothing runs, except the end of "keep awake". Every state is read back after a change. UI thread only.
    /// </summary>
    sealed class QuickService : IDisposable
    {
        /// <summary>The one the island's page shows.</summary>
        public static QuickService Current;

        public const int Volume = -1, MicLevel = -2;       // targets of the sliders; 0 and up are screens,
        public const int Outer = 100;                      // those on a cable from here, so one never takes another's number
        public const int FailMs = 3000;

        readonly Action<Action> post;
        readonly IQuickRadios radios;
        readonly IQuickTheme theme;
        readonly Func<ISound> makeSound;
        readonly IQuickScreens[] screens;                  // built in, and outer: a slow one of these holds nothing else up
        readonly IQuickSystem system;
        readonly IQuickApp app;
        readonly Func<TimeSpan> uptime;
        readonly Func<int, Action, IDisposable> after;
        readonly Action<Action> radioLane, themeLane, soundLane, systemLane;
        readonly Action<Action>[] screenLane = new Action<Action>[2];
        volatile int gen;                                  // counts up with every Close, so late answers are dropped
        public bool IsOpen { get; private set; }

        // What is known. "Known" stays from one opening to the next, so the page is arranged right at once; "Fresh" is this opening's.
        internal RadioNow Wifi, Bluetooth;
        internal bool RadiosKnown, RadiosFresh, WifiBusy, BluetoothBusy;
        internal ThemeNow Theme;
        internal bool ThemeFresh, ThemeBusy, MicBusy;
        internal readonly QuickLevel Out = new QuickLevel(), Mic = new QuickLevel();
        internal readonly List<QuickLevel>[] Lights = { new List<QuickLevel>(), new List<QuickLevel>() };
        internal readonly bool[] LightsKnown = new bool[2];
        readonly Dictionary<string, TimeSpan> failed = new Dictionary<string, TimeSpan>();

        // Used on their own lanes only
        IDisposable radioWatch, themeWatch;
        readonly IDisposable[] screenWatch = new IDisposable[2];
        ISound sound;
        readonly SoundDevice[] device = new SoundDevice[2];

        int awake;                                         // minutes chosen; -1: until switched off
        TimeSpan awakeEnd;
        IDisposable awakeTimer;
        bool allowed = true;

        public event Action Changed;

        /// <summary>For the pictures: nothing behind it; the page fills in the fields.</summary>
        internal QuickService() { uptime = () => TimeSpan.Zero; }

        public QuickService(Action<Action> post, IQuickApp app)
            : this(post, new WindowsRadios(), new WindowsTheme(), StatusWatch.MakeSound, new BuiltInScreens(), new OuterScreens(), new WindowsSystem(), app,
                SerialLane, Uptime64, Later) { }

        public QuickService(Action<Action> post, IQuickRadios radios, IQuickTheme theme, Func<ISound> sound, IQuickScreens builtIn, IQuickScreens outer,
            IQuickSystem system, IQuickApp app, Func<Action<Action>> lane, Func<TimeSpan> uptime, Func<int, Action, IDisposable> after)
        {
            this.post = post; this.radios = radios; this.theme = theme; makeSound = sound; screens = new[] { builtIn, outer };
            this.system = system; this.app = app; this.uptime = uptime; this.after = after;
            radioLane = lane(); themeLane = lane(); soundLane = lane(); screenLane[0] = lane(); screenLane[1] = lane(); systemLane = lane();
        }

        // ------------------------------------------------------------------ how work is run

        [DllImport("kernel32.dll")] static extern ulong GetTickCount64();
        /// <summary>Also counts while the computer sleeps, and does not jump with the clock.</summary>
        static TimeSpan Uptime64() { return TimeSpan.FromMilliseconds(GetTickCount64()); }

        static IDisposable Later(int ms, Action what)
        {
            var t = new System.Windows.Forms.Timer { Interval = Math.Max(1, ms) };
            t.Tick += delegate { t.Dispose(); what(); };
            t.Start();
            return t;
        }

        /// <summary>One thing after another, on a thread of the pool that is only held while there is work.</summary>
        static Action<Action> SerialLane()
        {
            var queue = new Queue<Action>();
            bool running = false;
            return a =>
            {
                lock (queue) { queue.Enqueue(a); if (running) return; running = true; }
                ThreadPool.QueueUserWorkItem(delegate
                {
                    while (true)
                    {
                        Action next;
                        lock (queue) { if (queue.Count == 0) { running = false; return; } next = queue.Dequeue(); }
                        try { next(); } catch (Exception ex) { Log.Write("Quick settings: " + ex.GetType().Name); }
                    }
                });
            };
        }

        static T Try<T>(Func<T> job, T otherwise, string what)
        {
            try { return job(); }
            catch (Exception ex) { Log.Write("Quick settings, " + what + ": " + ex.GetType().Name); return otherwise; }
        }

        /// <summary>From any thread: on the UI thread, unless the page has been closed since.</summary>
        void Back(int mine, Action what) { post(delegate { if (mine == gen) { what(); Raise(); } }); }

        void Raise() { var h = Changed; if (h != null) h(); }

        public TimeSpan Uptime { get { return uptime(); } }

        // ------------------------------------------------------------------ failures, said shortly

        void Fail(string what) { failed[what] = uptime(); }
        public bool Failed(string what) { return FailLeft(what) > TimeSpan.Zero; }
        internal void FakeFail(string what) { failed[what] = TimeSpan.Zero; }
        TimeSpan FailLeft(string what)
        {
            TimeSpan at;
            if (!failed.TryGetValue(what, out at)) return TimeSpan.Zero;
            var left = at + TimeSpan.FromMilliseconds(FailMs) - uptime();
            return left > TimeSpan.Zero ? left : TimeSpan.Zero;
        }

        /// <returns>ms until the next failure message goes away, or 0</returns>
        public int FailWait()
        {
            int wait = 0;
            foreach (var key in failed.Keys)
            {
                int ms = (int)Math.Ceiling(FailLeft(key).TotalMilliseconds);
                if (ms > 0 && (wait == 0 || ms < wait)) wait = ms;
            }
            return wait;
        }

        // ------------------------------------------------------------------ open and closed

        public void Open()
        {
            if (IsOpen || post == null) return;
            IsOpen = true;
            int mine = gen;
            failed.Remove("wifi"); failed.Remove("bluetooth");
            RadiosFresh = ThemeFresh = WifiBusy = BluetoothBusy = ThemeBusy = MicBusy = false;
            foreach (var l in AllLevels()) { l.Fresh = l.Sending = l.Dragging = false; l.Want = null; }
            if (app != null) app.Changed += Raise;

            radioLane(() =>
            {
                try { radioWatch = radios.Watch(() => post(delegate { if (mine == gen) radioLane(() => ReadRadios(mine)); })); }
                catch (Exception ex) { Log.Write("Radio changes cannot be watched: " + ex.GetType().Name); }
                ReadRadios(mine);
            });
            themeLane(() =>
            {
                try { themeWatch = theme.Watch(() => post(delegate { if (mine == gen) themeLane(() => ReadTheme(mine)); })); }
                catch (Exception ex) { Log.Write("Theme changes cannot be watched: " + ex.GetType().Name); }
                ReadTheme(mine);
            });
            soundLane(() =>
            {
                try
                {
                    sound = makeSound();
                    sound.Watch(flow => { if (mine == gen) soundLane(() => { for (int f = 0; f < 2; f++) if (flow < 0 || flow == f) OpenSound(mine, f); }); });
                }
                catch (Exception ex) { Log.Write("Sound cannot be read: " + ex.GetType().Name); }
                OpenSound(mine, 0); OpenSound(mine, 1);
            });
            for (int i = 0; i < 2; i++)
            {
                int which = i;
                screenLane[i](() =>
                {
                    ReadScreens(mine, which);
                    try { screenWatch[which] = screens[which].Watch(p => Back(mine, delegate { Heard(which, p); })); }
                    catch (Exception ex) { Log.Write("Brightness changes cannot be watched: " + ex.GetType().Name); }
                });
            }
            Check();
        }

        /// <summary>The page was left. What the mouse still wanted is written; everything else stops.</summary>
        public void Close()
        {
            if (!IsOpen) return;
            IsOpen = false;
            foreach (var t in Targets())
            {
                var l = Level(t);
                if (l.Want != null) Write(t, l.Want.Value, -1);
                l.Want = null; l.Sending = l.Dragging = false;
            }
            gen++;
            if (app != null) app.Changed -= Raise;
            radioLane(() => { if (radioWatch != null) radioWatch.Dispose(); radioWatch = null; });
            themeLane(() => { if (themeWatch != null) themeWatch.Dispose(); themeWatch = null; });
            soundLane(() =>
            {
                for (int f = 0; f < 2; f++) { if (device[f] != null) device[f].Dispose(); device[f] = null; }
                if (sound != null) sound.Dispose();
                sound = null;
            });
            for (int i = 0; i < 2; i++)
            {
                int which = i;
                screenLane[i](() => { if (screenWatch[which] != null) screenWatch[which].Dispose(); screenWatch[which] = null; });
            }
        }

        /// <summary>The app ends.</summary>
        public void Dispose() { Close(); StopAwake(); }

        /// <summary>Whether the page can be reached at all. Without it, nothing may be left running: there would be no way to stop it.</summary>
        public void Allow(bool on) { allowed = on; if (!on) StopAwake(); }

        // ------------------------------------------------------------------ reading

        void ReadRadios(int mine)
        {
            RadioNow w = new RadioNow(), b = new RadioNow();
            try { radios.Read(out w, out b); }
            catch (Exception ex) { Log.Write("Radios cannot be read: " + ex.GetType().Name); }
            Back(mine, delegate
            {
                RadiosKnown = RadiosFresh = true;
                if (!WifiBusy) Wifi = w;
                if (!BluetoothBusy) Bluetooth = b;
            });
        }

        void ReadTheme(int mine)
        {
            var now = Try(() => theme.Read(), new ThemeNow(), "theme");
            Back(mine, delegate { if (!ThemeBusy) { Theme = now; ThemeFresh = true; } });
        }

        void OpenSound(int mine, int flow)
        {
            if (device[flow] != null) try { device[flow].Dispose(); } catch (Exception) { }
            device[flow] = null;
            if (sound == null) { TellSound(mine, flow, false, 0, false); return; }
            SoundDevice d = null;
            try
            {
                d = sound.Open(flow, (level, muted, ours) => Back(mine, delegate { Heard(flow == 0 ? Out : Mic, level, muted); }));
            }
            catch (Exception ex) { Log.Write((flow == 0 ? "Sound output" : "Microphone") + " cannot be read: " + ex.GetType().Name); }
            device[flow] = d;
            if (d == null) TellSound(mine, flow, false, 0, false);
            else TellSound(mine, flow, true, d.Level, d.Muted);
        }

        void TellSound(int mine, int flow, bool there, float level, bool muted)
        {
            Back(mine, delegate
            {
                var l = flow == 0 ? Out : Mic;
                l.Known = l.Fresh = true;
                l.Present = there; l.Read = level; l.Muted = muted;
            });
        }

        static void Heard(QuickLevel l, float level, bool muted) { l.Read = level; l.Muted = muted; }

        void ReadScreens(int mine, int which)
        {
            var now = Try(() => screens[which].Read(), null, "brightness") ?? new ScreenNow[0];
            Back(mine, delegate
            {
                var list = Lights[which];
                while (list.Count > now.Length) list.RemoveAt(list.Count - 1);
                while (list.Count < now.Length) list.Add(new QuickLevel());
                for (int i = 0; i < now.Length; i++) { list[i].Present = list[i].Fresh = true; list[i].Read = now[i].Level / 100f; }
                LightsKnown[which] = true;
            });
        }

        void Heard(int which, int percent) { if (Lights[which].Count > 0) Lights[which][0].Read = percent / 100f; }

        // ------------------------------------------------------------------ sliders

        /// <summary>The screens that are known, the built-in ones first.</summary>
        public IEnumerable<int> Screens()
        {
            for (int i = 0; i < Lights[0].Count; i++) yield return i;
            for (int i = 0; i < Lights[1].Count; i++) yield return Outer + i;
        }

        IEnumerable<int> Targets() { yield return Volume; yield return MicLevel; foreach (var t in Screens()) yield return t; }
        IEnumerable<QuickLevel> AllLevels() { foreach (var t in Targets()) yield return Level(t); }

        /// <returns>null for a screen that is not known</returns>
        internal QuickLevel Level(int target)
        {
            if (target == Volume) return Out;
            if (target == MicLevel) return Mic;
            int which = target / Outer, index = target % Outer;
            return target >= 0 && which < 2 && index < Lights[which].Count ? Lights[which][index] : null;
        }

        static string Name(int target) { return target == Volume ? "volume" : target == MicLevel ? "miclevel" : "screen" + target; }
        public bool Failed(int target) { return Failed(Name(target)); }

        /// <summary>Writes follow each other: while one is on its way only the latest wish is kept.</summary>
        public void SetLevel(int target, float v, bool dragging)
        {
            var l = Level(target);
            if (l == null || !l.Present || !l.Fresh || post == null) return;
            v = Math.Max(0, Math.Min(1, v));
            bool same = (l.Sending || l.Want != null || l.Dragging) && Math.Abs(v - l.Last) < .001f;
            l.Dragging = dragging;
            if (same) return;
            l.Last = v; l.Want = v;
            if (!l.Sending) Send(target);
            Raise();
        }

        public void EndDrag(int target) { var l = Level(target); if (l != null) l.Dragging = false; Raise(); }

        void Send(int target)
        {
            var l = Level(target);
            float v = l.Want.Value;
            l.Want = null;
            l.Sending = true;
            Write(target, v, gen);
        }

        void Write(int target, float v, int mine)
        {
            if (target < 0)
            {
                int flow = target == Volume ? 0 : 1;
                soundLane(() =>
                {
                    float level = 0; bool muted = false, read = false;
                    try { if (device[flow] != null) { device[flow].SetLevel(v); read = device[flow].ReadNow(out level, out muted); } }
                    catch (Exception ex) { Log.Write("A level could not be set: " + ex.GetType().Name); }
                    Back(mine, delegate { Written(target, v, read ? level : (float?)null, true); });
                });
                return;
            }
            int which = target / Outer, index = target % Outer;
            screenLane[which](() =>
            {
                bool ok = Try(() => screens[which].Set(index, (int)Math.Round(v * 100)), false, "brightness");
                var now = Try(() => screens[which].Read(), null, "brightness");
                Back(mine, delegate { Written(target, v, now != null && index < now.Length ? now[index].Level / 100f : (float?)null, ok); });
            });
        }

        void Written(int target, float asked, float? read, bool ok)
        {
            var l = Level(target);
            if (l == null) return;
            l.Sending = false;
            if (read != null) l.Read = read.Value;
            if (l.Want != null) { Send(target); return; }
            // screens round to their own steps
            if (!ok || read == null || Math.Abs(read.Value - asked) > .025f) Fail(Name(target));
        }

        // ------------------------------------------------------------------ switches

        public void ToggleRadio(bool wifi)
        {
            var now = wifi ? Wifi : Bluetooth;
            if (!RadiosFresh || !now.Present || (wifi ? WifiBusy : BluetoothBusy)) return;
            if (now.Denied) { OpenUri("ms-settings:privacy-radios"); return; }
            bool to = !now.On;
            int mine = gen;
            string name = wifi ? "wifi" : "bluetooth";
            failed.Remove(name);
            if (wifi) WifiBusy = true; else BluetoothBusy = true;
            radioLane(() =>
            {
                bool ok = Try(() => radios.Set(wifi, to), false, "radio");
                RadioNow w = new RadioNow(), b = new RadioNow();
                try { radios.Read(out w, out b); }
                catch (Exception ex) { Log.Write("Radios cannot be read: " + ex.GetType().Name); ok = false; }
                Back(mine, delegate
                {
                    var read = wifi ? w : b;
                    if (wifi) { WifiBusy = false; Wifi = read; } else { BluetoothBusy = false; Bluetooth = read; }
                    if (!ok || read.On != to) Fail(name);
                });
            });
            Raise();
        }

        public bool Dark { get { return Theme.AppsDark && Theme.WindowsDark; } }

        public void ToggleDark()
        {
            if (!ThemeFresh || !Theme.Present || ThemeBusy) return;
            bool to = !Dark;
            int mine = gen;
            failed.Remove("dark");
            ThemeBusy = true;
            themeLane(() =>
            {
                bool ok = Try(() => theme.Set(to), false, "theme");
                var now = Try(() => theme.Read(), new ThemeNow(), "theme");
                Back(mine, delegate
                {
                    ThemeBusy = false; Theme = now;
                    if (!ok || now.AppsDark != to || now.WindowsDark != to) Fail("dark");
                });
            });
            Raise();
        }

        public void ToggleMic()
        {
            if (!Mic.Fresh || !Mic.Present || MicBusy) return;
            bool to = !Mic.Muted;
            int mine = gen;
            failed.Remove("mic");
            MicBusy = true;
            soundLane(() =>
            {
                float level = 0; bool muted = false, read = false;
                try { if (device[1] != null) { device[1].SetMuted(to); read = device[1].ReadNow(out level, out muted); } }
                catch (Exception ex) { Log.Write("The microphone could not be muted: " + ex.GetType().Name); }
                Back(mine, delegate
                {
                    MicBusy = false;
                    if (read) Heard(Mic, level, muted);
                    if (!read || muted != to) Fail("mic");
                });
            });
            Raise();
        }

        internal bool FakeAlerts;
        public bool AlertsMuted { get { return app == null ? FakeAlerts : app.Muted; } }
        public DateTime AlertsUntil { get { return app == null ? new DateTime(2030, 3, 14, 22, 47, 0) : app.MutedUntil; } }
        public void ToggleAlerts() { if (app != null) app.Mute(!app.Muted); Raise(); }

        // ------------------------------------------------------------------ keep awake

        public int AwakeMinutes { get { return awake; } }
        public TimeSpan AwakeLeft { get { return awake > 0 && awakeEnd > uptime() ? awakeEnd - uptime() : TimeSpan.Zero; } }
        internal void FakeAwake(int minutes, TimeSpan left) { awake = minutes; awakeEnd = uptime() + left; }

        /// <param name="minutes">0: off; -1: until switched off</param>
        public void SetAwake(int minutes)
        {
            if (system == null || !allowed && minutes != 0) return;
            failed.Remove("awake");
            if (!Try(() => system.Awake(minutes != 0), false, "keep awake")) { Fail("awake"); Raise(); return; }
            awake = minutes;
            awakeEnd = uptime() + TimeSpan.FromMinutes(Math.Max(0, minutes));
            Check();
            Raise();
        }

        public void StopAwake() { if (awake != 0) SetAwake(0); }

        /// <summary>Ends it when its time is over. A timer of at most a minute, so that a computer that slept is not late by long.</summary>
        public void Check()
        {
            if (awakeTimer != null) awakeTimer.Dispose();
            awakeTimer = null;
            if (awake <= 0) return;
            var left = awakeEnd - uptime();
            if (left <= TimeSpan.Zero) { SetAwake(0); return; }
            awakeTimer = after((int)Math.Min(60000, Math.Ceiling(left.TotalMilliseconds)), delegate { awakeTimer = null; Check(); Raise(); });
        }

        // ------------------------------------------------------------------ buttons and links

        public bool CanSleep { get { return system != null && system.CanSleep; } }
        internal bool FakeSleep = true;
        public bool ShowSleep { get { return system == null ? FakeSleep : system.CanSleep; } }

        public void Run(QuickAct act)
        {
            if (system == null) return;
            failed.Remove("act" + act);
            // Said on this opening only; a failure of what closes the island has nobody to tell
            int mine = gen;
            Action go = () => systemLane(() =>
            {
                if (!Try(() => system.Run(act), false, act.ToString())) Back(mine, delegate { Fail("act" + act); });
            });
            // The island is still fading out: it must not be in the picture
            if (act == QuickAct.Screenshot) after(300, go); else go();
        }

        public bool Failed(QuickAct act) { return Failed("act" + act); }

        public void OpenUri(string uri)
        {
            if (system != null) systemLane(() => system.Open(uri));
        }
    }
}
