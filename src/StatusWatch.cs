using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace BetterNotifications
{
    enum StatusKind { Volume, Output, Microphone, CapsLock, NumLock, Charger, BatteryLow, Brightness }

    /// <summary>One thing worth a short popup.</summary>
    sealed class StatusChange
    {
        public StatusKind Kind;
        public float Level;         // 0..1: volume, battery or brightness
        public bool On;             // sound or microphone not muted, lock on, charger in
        public string Name = "";    // the new output device
        public bool Ours;           // made by this app (volume and mute only)
    }

    /// <summary>
    /// Turns raw readings into changes; no Windows in here. The first reading is silent, so are repeats, and changes
    /// that follow each other quickly are joined: the first goes out at once, then only the latest, a moment later.
    /// </summary>
    sealed class StatusDecider
    {
        public const int Merge = 80;            // ms

        sealed class Slot { public StatusChange Sent, Held; public long At = long.MinValue / 2; }
        readonly Dictionary<StatusKind, Slot> slots = new Dictionary<StatusKind, Slot>();
        readonly List<StatusChange> ready = new List<StatusChange>();

        bool outputSeen, micMuted, low20, low10, plugged, powerSeen;
        string outputId = "", micId = "";
        int volume, brightness = -1;
        bool muted;
        bool? caps, num;

        static int Percent(float level) { return (int)Math.Round(Math.Max(0, Math.Min(1, level)) * 100); }

        /// <summary>The default output as it is now; an empty id when there is none.</summary>
        public void Output(string id, string name, float level, bool mute, bool ours, long now)
        {
            id = id ?? "";
            bool first = !outputSeen, other = id != outputId;
            int v = Percent(level);
            bool same = !other && v == volume && mute == muted;
            outputSeen = true; outputId = id; volume = v; muted = mute;
            if (first || same) return;
            Slot waiting;
            slots.TryGetValue(StatusKind.Output, out waiting);
            if (other)
            {
                // What was still waiting belonged to the old device
                slots.Remove(StatusKind.Volume);
                if (waiting != null) waiting.Held = null;
                if (id.Length > 0) Offer(new StatusChange { Kind = StatusKind.Output, Level = v / 100f, On = !mute, Name = name ?? "" }, now);
                return;
            }
            // A new device still waiting to be named takes the newer values with it
            if (waiting != null && waiting.Held != null) { waiting.Held.Level = v / 100f; waiting.Held.On = !mute; }
            Offer(new StatusChange { Kind = StatusKind.Volume, Level = v / 100f, On = !mute, Ours = ours }, now);
        }

        /// <summary>The default microphone; another device taking over is not a mute.</summary>
        public void Microphone(string id, bool mute, bool ours, long now)
        {
            id = id ?? "";
            bool say = id.Length > 0 && id == micId && mute != micMuted;
            if (id != micId) slots.Remove(StatusKind.Microphone);       // the old one's news is no longer true
            micId = id; micMuted = mute;
            if (say) Offer(new StatusChange { Kind = StatusKind.Microphone, On = !mute, Ours = ours }, now);
        }

        /// <summary>The keys were not watched for a while: what they are now is not news.</summary>
        public void ForgetLocks() { caps = num = null; }

        public void Lock(StatusKind kind, bool on, long now)
        {
            bool? before = kind == StatusKind.CapsLock ? caps : num;
            if (kind == StatusKind.CapsLock) caps = on; else num = on;
            if (before.HasValue && before.Value != on) Offer(new StatusChange { Kind = kind, On = on }, now);
        }

        /// <param name="percent">outside 0..100 when Windows does not know it</param>
        public void Power(bool battery, bool online, int percent, long now)
        {
            if (!battery) return;
            bool known = percent >= 0 && percent <= 100;
            float level = known ? percent / 100f : 0;
            bool first = !powerSeen, changed = online != plugged;
            powerSeen = true; plugged = online;
            // A warning comes back only after the battery has been clearly above its line again
            if (known && percent > 23) low20 = false;
            if (known && percent > 13) low10 = false;
            if (first)
            {
                if (known && !online) { low20 = percent <= 20; low10 = percent <= 10; }
                return;
            }
            if (changed) Offer(new StatusChange { Kind = StatusKind.Charger, On = online, Level = level }, now);
            if (online || !known) return;
            bool warn = (percent <= 10 && !low10) || (percent <= 20 && !low20);
            if (percent <= 20) low20 = true;
            if (percent <= 10) low10 = true;
            if (warn) Offer(new StatusChange { Kind = StatusKind.BatteryLow, Level = level }, now);
        }

        public void Brightness(int percent, long now)
        {
            int before = brightness;
            brightness = Math.Max(0, Math.Min(100, percent));
            if (before >= 0 && before != brightness) Offer(new StatusChange { Kind = StatusKind.Brightness, On = true, Level = brightness / 100f }, now);
        }

        void Offer(StatusChange c, long now)
        {
            Slot s;
            if (!slots.TryGetValue(c.Kind, out s)) slots[c.Kind] = s = new Slot();
            if (s.Held == null && now - s.At >= Merge) { s.Sent = c; s.At = now; ready.Add(c); return; }
            // Back where it was last said (muted and unmuted again): nothing left to say
            var p = s.Sent;
            s.Held = p != null && p.On == c.On && p.Level == c.Level && p.Name == c.Name ? null : c;
        }

        /// <summary>The changes that are due now.</summary>
        public StatusChange[] Take(long now)
        {
            foreach (var s in slots.Values)
                if (s.Held != null && now - s.At >= Merge) { s.Sent = s.Held; s.Held = null; s.At = now; ready.Add(s.Sent); }
            var due = ready.ToArray();
            ready.Clear();
            return due;
        }

        /// <returns>ms until Take has something more, or -1 when nothing waits</returns>
        public int Wait(long now)
        {
            long wait = -1;
            foreach (var s in slots.Values)
                if (s.Held != null)
                {
                    long w = Math.Max(1, s.At + Merge - now);
                    if (wait < 0 || w < wait) wait = w;
                }
            return (int)wait;
        }
    }

    /// <summary>
    /// Follows Caps Lock and Num Lock from the key presses themselves. Windows documents that GetKeyState only changes
    /// as a thread reads key messages, which a thread in the background does not, so there is nothing to ask.
    /// </summary>
    sealed class LockTracker
    {
        public bool Caps { get; private set; }
        public bool Num { get; private set; }
        readonly bool shiftOff;             // the Windows setting "press SHIFT to turn off Caps Lock"
        bool capsDown, numDown;

        public LockTracker(bool shiftOff, bool caps, bool num) { this.shiftOff = shiftOff; Set(caps, num); }

        /// <summary>A reading that can be trusted.</summary>
        public void Set(bool caps, bool num) { Caps = caps; Num = num; }

        /// <param name="extended">E0 keys: the keyboard sends a made-up Shift with that mark around the arrow keys</param>
        public void Key(int key, bool up, bool extended)
        {
            if (key == 0x14)
            {
                if (!up && !capsDown) Caps = shiftOff || !Caps;         // held down, it repeats: that is one press
                capsDown = !up;
            }
            else if (key == 0x90)
            {
                if (!up && !numDown) Num = !Num;
                numDown = !up;
            }
            else if (key == 0x10 && shiftOff && !extended && !up) Caps = false;
        }
    }

    /// <summary>How long to wait before trying a device again: longer every time, then not at all.</summary>
    sealed class Backoff
    {
        int tries;
        public int Next() { return tries < 5 ? 500 << tries++ : -1; }
        public void Reset() { tries = 0; }
    }

    /// <summary>One default sound device as it was when it was opened.</summary>
    class SoundDevice : IDisposable
    {
        public string Id = "", Name = "";
        public float Level;
        public bool Muted;
        public virtual void Dispose() { }
    }

    /// <summary>The sound system as StatusWatch needs it; replaced by a fake in tests. Flow 0 is the output, 1 the microphone.</summary>
    interface ISound : IDisposable
    {
        /// <summary>changed(flow) when that default changes, changed(-1) when a device changes state. On any thread.</summary>
        void Watch(Action<int> changed);
        /// <returns>null when there is no such device; throws when it cannot be opened</returns>
        SoundDevice Open(int flow, Action<float, bool, bool> heard);
    }

    /// <summary>
    /// Watches sound, lock keys, power and screen brightness through Windows' own notifications: nothing is polled.
    /// Start, Stop and the event are on the UI thread.
    /// </summary>
    sealed class StatusWatch : IDisposable
    {
        /// <summary>Passed with our own volume and mute changes, so they can be told apart.</summary>
        public static readonly Guid OwnContext = new Guid("6f0c3d0a-52b1-4f7e-9a4d-8c1e2b7a9f31");

        #region Windows
        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDeviceEnumerator
        {
            void EnumAudioEndpoints(int flow, int mask, out IntPtr devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out Volume.IMMDevice device);
            void GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IntPtr device);
            void RegisterEndpointNotificationCallback(IDeviceEvents client);
            void UnregisterEndpointNotificationCallback(IDeviceEvents client);
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct PropertyKey { public Guid Id; public int Pid; }

        [ComImport, Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IDeviceEvents
        {
            [PreserveSig] int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string id, int state);
            [PreserveSig] int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string id);
            [PreserveSig] int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string id);
            [PreserveSig] int OnDefaultDeviceChanged(int flow, int role, [MarshalAs(UnmanagedType.LPWStr)] string id);
            [PreserveSig] int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string id, PropertyKey key);
        }

        [ComImport, Guid("657804FA-D6AD-4496-8A60-352752AF4F89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IVolumeEvents
        {
            [PreserveSig] int OnNotify(IntPtr data);
        }

        // Called on Windows' audio threads: they only hand the values over and return
        sealed class DeviceEvents : IDeviceEvents
        {
            public Action<int> Changed;
            public int OnDeviceStateChanged(string id, int state) { Say(-1); return 0; }
            public int OnDeviceAdded(string id) { return 0; }
            public int OnDeviceRemoved(string id) { return 0; }
            public int OnDefaultDeviceChanged(int flow, int role, string id)
            {
                // Playback for multimedia, recording for communications
                if ((flow == 0 && role == 1) || (flow == 1 && role == 2)) Say(flow);
                return 0;
            }
            public int OnPropertyValueChanged(string id, PropertyKey key) { return 0; }
            void Say(int flow) { try { Changed(flow); } catch (Exception) { } }
        }

        internal sealed class VolumeEvents : IVolumeEvents
        {
            public Action<float, bool, bool> Heard;      // level, muted, ours
            public int OnNotify(IntPtr data)
            {
                try
                {
                    // AUDIO_VOLUME_NOTIFICATION_DATA: context, muted, level
                    var context = (Guid)Marshal.PtrToStructure(data, typeof(Guid));
                    var level = new float[1];
                    Marshal.Copy(IntPtr.Add(data, 20), level, 0, 1);
                    Heard(level[0], Marshal.ReadInt32(data, 16) != 0, context == OwnContext);
                }
                catch (Exception) { }
                return 0;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct RAWINPUTDEVICE { public ushort UsagePage, Usage; public uint Flags; public IntPtr Target; }

        [DllImport("user32.dll")] static extern bool RegisterRawInputDevices([In] RAWINPUTDEVICE[] devices, uint count, uint size);
        [DllImport("user32.dll")] static extern uint GetRawInputData(IntPtr input, uint command, IntPtr data, ref uint size, uint headerSize);
        [DllImport("user32.dll")] static extern short GetKeyState(int key);
        [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr window, out int process);
        [DllImport("kernel32.dll")] static extern int GetCurrentThreadId();
        [DllImport("user32.dll")] static extern IntPtr RegisterPowerSettingNotification(IntPtr recipient, ref Guid setting, int flags);
        [DllImport("user32.dll")] static extern bool UnregisterPowerSettingNotification(IntPtr handle);

        const int VkShift = 0x10, VkCapital = 0x14, VkNumLock = 0x90;

        sealed class Sink : NativeWindow
        {
            public Action<IntPtr> Input;
            public Action Power;
            public Sink() { CreateHandle(new CreateParams { Parent = new IntPtr(-3) }); }        // message-only window
            protected override void WndProc(ref Message m)
            {
                if (m.Msg == 0xFF && Input != null) Input(m.LParam);                            // WM_INPUT
                else if (m.Msg == 0x218 && m.WParam == (IntPtr)0x8013 && Power != null) Power();  // power setting changed
                base.WndProc(ref m);                                                            // also frees the raw input
            }
        }
        /// <summary>The volume of one default device, with our callback on it.</summary>
        sealed class Endpoint : SoundDevice
        {
            public Volume.IAudioEndpointVolume Control;
            VolumeEvents events;                // held here so it lives as long as Windows may call it
            IntPtr callback;

            public void Listen(VolumeEvents e)
            {
                events = e;
                callback = Marshal.GetComInterfaceForObject(e, typeof(IVolumeEvents));
                Control.RegisterControlChangeNotify(callback);
            }

            public override void Dispose()
            {
                // An unplugged device may refuse; there is nothing left to undo then
                if (callback != IntPtr.Zero)
                {
                    try { Control.UnregisterControlChangeNotify(callback); } catch (Exception) { }
                    Marshal.Release(callback);
                    callback = IntPtr.Zero;
                }
                try { Marshal.ReleaseComObject(Control); } catch (Exception) { }
                events = null;
            }
        }

        sealed class CoreSound : ISound
        {
            IDeviceEnumerator devices = (IDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")));
            DeviceEvents events;                // held here so it lives as long as Windows may call it

            public void Watch(Action<int> changed)
            {
                var e = new DeviceEvents { Changed = changed };
                devices.RegisterEndpointNotificationCallback(e);
                events = e;
            }

            public SoundDevice Open(int flow, Action<float, bool, bool> heard)
            {
                Volume.IMMDevice dev;
                // Playback for multimedia, recording for communications
                if (devices.GetDefaultAudioEndpoint(flow, flow == 0 ? 1 : 2, out dev) != 0 || dev == null) return null;
                Endpoint e = null;
                try
                {
                    string id;
                    dev.GetId(out id);
                    object o;
                    var iid = typeof(Volume.IAudioEndpointVolume).GUID;
                    dev.Activate(ref iid, 23, IntPtr.Zero, out o);
                    e = new Endpoint { Id = id, Control = (Volume.IAudioEndpointVolume)o };
                    e.Listen(new VolumeEvents { Heard = heard });
                    e.Control.GetMasterVolumeLevelScalar(out e.Level);
                    e.Control.GetMute(out e.Muted);
                    if (flow == 0) foreach (var d in new CoreAudioOutput().List()) if (d.Id == id) e.Name = d.Name;
                    return e;
                }
                catch (Exception) { if (e != null) e.Dispose(); throw; }
                finally { Marshal.ReleaseComObject(dev); }
            }

            public void Dispose()
            {
                if (devices == null) return;
                try { if (events != null) devices.UnregisterEndpointNotificationCallback(events); } catch (Exception) { }
                try { Marshal.ReleaseComObject(devices); } catch (Exception) { }
                devices = null;
                events = null;
            }
        }
        #endregion

        static readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();

        readonly Action<Action> post;
        StatusDecider decider;
        readonly Func<ISound> makeSound;
        ISound sound;
        bool watchingDevices;
        // Output and microphone
        readonly SoundDevice[] device = new SoundDevice[2];
        readonly int[] opened = new int[2];             // counts up, so an old device's callback is not believed
        readonly Backoff[] backoff = { new Backoff(), new Backoff() };
        readonly IDisposable[] retry = new IDisposable[2];
        LockTracker locks;
        Sink sink;
        IntPtr powerSource, powerPercent, raw;
        System.Windows.Forms.Timer later, keyRead;
        IDisposable brightness;
        bool running, keys, listening;
        volatile int epoch;                 // counts up with every Stop, so what was on its way is dropped

        public event Action<StatusChange> Changed;

        /// <summary>Runs something once after some ms on the UI thread; tests run it by hand.</summary>
        internal Func<int, Action, IDisposable> After = delegate(int ms, Action what)
        {
            var t = new System.Windows.Forms.Timer { Interval = ms };
            t.Tick += delegate { t.Stop(); what(); };
            t.Start();
            return t;
        };

        public StatusWatch(Action<Action> post) : this(post, () => new CoreSound()) { }

        internal StatusWatch(Action<Action> post, Func<ISound> sound) { this.post = post; makeSound = sound; }

        /// <summary>
        /// Caps Lock and Num Lock, off unless asked for: without a hook, Windows can only tell us about them by
        /// sending every key press (Raw Input). Only those two keys are looked at, and nothing is kept.
        /// </summary>
        public bool Keys
        {
            get { return keys; }
            set { keys = value; if (running) ListenKeys(value); }
        }

        // For tests: did Windows take our callbacks?
        internal bool HearsOutput { get { return device[0] != null; } }
        internal bool HearsDevices { get { return watchingDevices; } }
        internal bool HearsKeys { get { return listening; } }

        public void Start()
        {
            if (running) return;
            running = true;
            decider = new StatusDecider();
            StartSound();
            try
            {
                sink = new Sink { Input = OnInput, Power = ReadPower };
                if (keys) ListenKeys(true);
                if (HasBattery())
                {
                    ReadPower();
                    var source = new Guid("5d3e9a59-e9d5-4b00-a6bd-ff34ff516548");
                    var percent = new Guid("a7ad8041-b45a-4cae-87a3-eecbb468a9e1");
                    powerSource = RegisterPowerSettingNotification(sink.Handle, ref source, 0);
                    powerPercent = RegisterPowerSettingNotification(sink.Handle, ref percent, 0);
                    StartBrightness();      // laptops only: desktops never load WMI
                }
            }
            catch (Exception ex) { Log.Write("Keys and power cannot be watched: " + ex.GetType().Name); }
        }

        public void Stop()
        {
            if (!running) return;
            running = false;
            epoch++;
            for (int flow = 0; flow < 2; flow++) { CancelRetry(flow); Close(flow); }
            if (sound != null) { sound.Dispose(); sound = null; watchingDevices = false; }
            ListenKeys(false);
            if (powerSource != IntPtr.Zero) UnregisterPowerSettingNotification(powerSource);
            if (powerPercent != IntPtr.Zero) UnregisterPowerSettingNotification(powerPercent);
            powerSource = powerPercent = IntPtr.Zero;
            if (sink != null) { sink.DestroyHandle(); sink = null; }
            if (later != null) { later.Dispose(); later = null; }
            if (brightness != null) { brightness.Dispose(); brightness = null; }
        }

        public void Dispose() { Stop(); }

        /// <summary>Runs on the UI thread, unless Stop came in between.</summary>
        void Post(int mine, Action what)
        {
            post(delegate { if (mine == epoch) { what(); Send(); } });
        }

        void Send()
        {
            if (!running) return;
            long now = clock.ElapsedMilliseconds;
            foreach (var c in decider.Take(now)) { var h = Changed; if (h != null) h(c); }
            if (!running) return;           // a handler may have stopped us
            int wait = decider.Wait(now);
            if (wait < 0) { if (later != null) later.Stop(); return; }
            if (later == null) { later = new System.Windows.Forms.Timer(); later.Tick += delegate { later.Stop(); Send(); }; }
            later.Stop(); later.Interval = wait; later.Start();
        }

        // ------------------------------------------------------------------ sound

        void StartSound()
        {
            int mine = epoch;
            try { sound = makeSound(); }
            catch (Exception ex) { Log.Write("Sound changes cannot be watched: " + ex.GetType().Name); return; }
            try { sound.Watch(flow => Post(mine, delegate { Changes(flow); })); watchingDevices = true; }
            catch (Exception ex) { Log.Write("Sound device changes cannot be watched: " + ex.GetType().Name); }
            Changes(-1);
        }

        /// <summary>Opens again even when the id is the same: a replugged or recreated device leaves the old one dead.</summary>
        void Changes(int flow)
        {
            for (int f = 0; f < 2; f++)
                if (flow == -1 || flow == f) { backoff[f].Reset(); Follow(f); }
        }

        void Close(int flow)
        {
            opened[flow]++;
            if (device[flow] != null) try { device[flow].Dispose(); } catch (Exception) { }
            device[flow] = null;
        }

        void CancelRetry(int flow) { if (retry[flow] != null) retry[flow].Dispose(); retry[flow] = null; }

        void Follow(int flow)
        {
            CancelRetry(flow);
            Close(flow);
            int mine = epoch, number = opened[flow];
            SoundDevice d;
            try
            {
                d = sound.Open(flow, (level, mute, ours) => Post(mine, delegate
                {
                    if (number != opened[flow] || device[flow] == null) return;
                    Reading(flow, device[flow].Id, "", level, mute, ours);
                }));
            }
            catch (Exception ex)
            {
                int ms = backoff[flow].Next();
                if (ms < 0) Log.Write((flow == 0 ? "Sound output" : "Microphone") + " cannot be watched: " + ex.GetType().Name);
                else retry[flow] = After(ms, delegate { if (mine == epoch) { Follow(flow); Send(); } });
                return;
            }
            device[flow] = d;
            if (d == null) Reading(flow, "", "", 0, false, false);
            else Reading(flow, d.Id, d.Name, d.Level, d.Muted, false);
        }

        void Reading(int flow, string id, string name, float level, bool mute, bool ours)
        {
            if (flow == 0) decider.Output(id, name, level, mute, ours, clock.ElapsedMilliseconds);
            else decider.Microphone(id, mute, ours, clock.ElapsedMilliseconds);
        }

        // ------------------------------------------------------------------ lock keys

        void ListenKeys(bool on)
        {
            if (on == listening || (on && sink == null)) return;
            // Generic desktop, keyboard; RIDEV_INPUTSINK (also while another window is in use) or RIDEV_REMOVE
            var d = new[] { new RAWINPUTDEVICE { UsagePage = 1, Usage = 6, Flags = on ? 0x100u : 0x1u, Target = on ? sink.Handle : IntPtr.Zero } };
            if (!RegisterRawInputDevices(d, 1, (uint)Marshal.SizeOf(typeof(RAWINPUTDEVICE)))) { Log.Write("Lock keys cannot be watched"); return; }
            listening = on;
            if (on)
            {
                raw = Marshal.AllocHGlobal(64);
                keyRead = new System.Windows.Forms.Timer { Interval = 40 };
                keyRead.Tick += delegate
                {
                    keyRead.Stop();
                    if (!Trusted()) return;
                    locks.Set(Toggled(VkCapital), Toggled(VkNumLock));
                    TellLocks();
                    Send();
                };
                // The state at the start is the best there is until a key is pressed or our own window has the keyboard
                locks = new LockTracker(ShiftTurnsCapsOff(), Toggled(VkCapital), Toggled(VkNumLock));
                decider.ForgetLocks();
                TellLocks();
            }
            else
            {
                keyRead.Dispose(); keyRead = null;
                Marshal.FreeHGlobal(raw); raw = IntPtr.Zero;
            }
        }

        void OnInput(IntPtr input)
        {
            if (!listening) return;
            uint size = 64, header = (uint)(8 + 2 * IntPtr.Size);
            uint got = GetRawInputData(input, 0x10000003, raw, ref size, header);
            if (got == uint.MaxValue || got < header + 8 || Marshal.ReadInt32(raw) != 1) return;     // not a keyboard
            int key = (ushort)Marshal.ReadInt16(raw, (int)header + 6);
            int flags = Marshal.ReadInt16(raw, (int)header + 2);
            bool up = (flags & 1) != 0;
            if (key != VkCapital && key != VkNumLock && key != VkShift) return;
            locks.Key(key, up, (flags & 2) != 0);
            TellLocks();
            Send();
            // With our own window in use, what Windows says a moment later puts right anything that was missed
            if (up) { keyRead.Stop(); keyRead.Start(); }
        }

        void TellLocks()
        {
            decider.Lock(StatusKind.CapsLock, locks.Caps, clock.ElapsedMilliseconds);
            decider.Lock(StatusKind.NumLock, locks.Num, clock.ElapsedMilliseconds);
        }

        static bool Toggled(int key) { return (GetKeyState(key) & 1) != 0; }

        /// <summary>GetKeyState is only current for the thread whose window has the keyboard.</summary>
        static bool Trusted()
        {
            int process;
            return GetWindowThreadProcessId(Native.GetForegroundWindow(), out process) == GetCurrentThreadId();
        }

        static bool ShiftTurnsCapsOff()
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey("Keyboard Layout"))
                    return k != null && (Convert.ToInt32(k.GetValue("Attributes", 0)) & 0x10000) != 0;      // KLF_SHIFTLOCK
            }
            catch (Exception) { return false; }
        }

        // ------------------------------------------------------------------ power and brightness

        static bool HasBattery()
        {
            var s = SystemInformation.PowerStatus.BatteryChargeStatus;
            return s != BatteryChargeStatus.Unknown && (s & BatteryChargeStatus.NoSystemBattery) == 0;
        }

        void ReadPower()
        {
            var p = SystemInformation.PowerStatus;
            if (p.PowerLineStatus == PowerLineStatus.Unknown) return;
            decider.Power(HasBattery(), p.PowerLineStatus == PowerLineStatus.Online, (int)Math.Round(p.BatteryLifePercent * 100), clock.ElapsedMilliseconds);
            Send();
        }

        /// <summary>WMI takes its time, so it is set up on a worker thread.</summary>
        void StartBrightness()
        {
            int mine = epoch;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    var b = BrightnessEvents.Open(level => Post(mine, delegate { decider.Brightness(level, clock.ElapsedMilliseconds); }));
                    if (b == null) return;
                    post(delegate
                    {
                        if (mine == epoch) brightness = b; else b.Dispose();
                    });
                }
                catch (Exception ex) { Log.Write("Screen brightness cannot be watched: " + ex.GetType().Name); }
            });
        }

        /// <summary>In a class of its own, so System.Management is only loaded when this is used.</summary>
        sealed class BrightnessEvents : IDisposable
        {
            System.Management.ManagementEventWatcher watcher;

            /// <returns>null when this PC has no screen whose brightness Windows sets</returns>
            public static IDisposable Open(Action<int> heard)
            {
                int now = -1;
                using (var q = new System.Management.ManagementObjectSearcher("root\\wmi", "SELECT CurrentBrightness FROM WmiMonitorBrightness WHERE Active=TRUE"))
                    try
                    {
                        using (var all = q.Get())
                            foreach (System.Management.ManagementObject o in all) using (o) now = Convert.ToInt32(o["CurrentBrightness"]);
                    }
                    catch (System.Management.ManagementException) { }       // "not supported": no such screen
                if (now < 0) return null;
                var w = new System.Management.ManagementEventWatcher("root\\wmi", "SELECT * FROM WmiMonitorBrightnessEvent");
                w.EventArrived += (s, e) =>
                {
                    try { heard(Convert.ToInt32(e.NewEvent["Brightness"])); } catch (Exception) { }
                };
                w.Start();
                heard(now);
                return new BrightnessEvents { watcher = w };
            }

            public void Dispose()
            {
                var w = watcher;
                watcher = null;
                // Stopping waits for WMI: not on the UI thread
                if (w != null) ThreadPool.QueueUserWorkItem(delegate { try { w.Stop(); w.Dispose(); } catch (Exception) { } });
            }
        }
    }
}
