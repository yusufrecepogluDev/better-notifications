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
            if (other)
            {
                // What was still waiting belonged to the old device
                slots.Remove(StatusKind.Volume);
                if (id.Length > 0) Offer(new StatusChange { Kind = StatusKind.Output, Level = v / 100f, On = !mute, Name = name ?? "" }, now);
                return;
            }
            Offer(new StatusChange { Kind = StatusKind.Volume, Level = v / 100f, On = !mute, Ours = ours }, now);
        }

        /// <summary>The default microphone; another device taking over is not a mute.</summary>
        public void Microphone(string id, bool mute, bool ours, long now)
        {
            id = id ?? "";
            bool say = id.Length > 0 && id == micId && mute != micMuted;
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
            public Action Default;
            public int OnDeviceStateChanged(string id, int state) { return 0; }
            public int OnDeviceAdded(string id) { return 0; }
            public int OnDeviceRemoved(string id) { return 0; }
            public int OnDefaultDeviceChanged(int flow, int role, string id) { try { Default(); } catch (Exception) { } return 0; }
            public int OnPropertyValueChanged(string id, PropertyKey key) { return 0; }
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

        /// <summary>The volume of one default device, with our callback on it.</summary>
        sealed class Endpoint
        {
            public string Id;
            public Volume.IAudioEndpointVolume Control;
            VolumeEvents events;                // held here so it lives as long as Windows may call it
            IntPtr callback;

            public void Listen(VolumeEvents e)
            {
                events = e;
                callback = Marshal.GetComInterfaceForObject(e, typeof(IVolumeEvents));
                Control.RegisterControlChangeNotify(callback);
            }

            public void Close()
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

        [StructLayout(LayoutKind.Sequential)]
        struct RAWINPUTDEVICE { public ushort UsagePage, Usage; public uint Flags; public IntPtr Target; }

        [DllImport("user32.dll")] static extern bool RegisterRawInputDevices([In] RAWINPUTDEVICE[] devices, uint count, uint size);
        [DllImport("user32.dll")] static extern uint GetRawInputData(IntPtr input, uint command, IntPtr data, ref uint size, uint headerSize);
        [DllImport("user32.dll")] static extern short GetKeyState(int key);
        [DllImport("user32.dll")] static extern IntPtr RegisterPowerSettingNotification(IntPtr recipient, ref Guid setting, int flags);
        [DllImport("user32.dll")] static extern bool UnregisterPowerSettingNotification(IntPtr handle);

        const int VkCapital = 0x14, VkNumLock = 0x90;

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
        #endregion

        static readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();

        readonly Action<Action> post;
        StatusDecider decider;
        IDeviceEnumerator devices;
        DeviceEvents deviceEvents;
        Endpoint output, mic;
        Sink sink;
        IntPtr powerSource, powerPercent, raw;
        System.Windows.Forms.Timer later, keyRead;
        IDisposable brightness;
        bool running, keys, listening;
        volatile int epoch;                 // counts up with every Stop, so what was on its way is dropped

        public event Action<StatusChange> Changed;

        public StatusWatch(Action<Action> post) { this.post = post; }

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
        internal bool HearsOutput { get { return output != null; } }
        internal bool HearsDevices { get { return deviceEvents != null; } }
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
            if (devices != null)
            {
                try { if (deviceEvents != null) devices.UnregisterEndpointNotificationCallback(deviceEvents); } catch (Exception) { }
                try { Marshal.ReleaseComObject(devices); } catch (Exception) { }
                devices = null;
                deviceEvents = null;
            }
            Close(ref output);
            Close(ref mic);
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
            try
            {
                devices = (IDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")));
                deviceEvents = new DeviceEvents { Default = delegate { Post(mine, delegate { FollowOutput(); FollowMic(); }); } };
                devices.RegisterEndpointNotificationCallback(deviceEvents);
            }
            catch (Exception ex) { Log.Write("Sound changes cannot be watched: " + ex.GetType().Name); deviceEvents = null; }
            FollowOutput();
            FollowMic();
        }

        static void Close(ref Endpoint e) { if (e != null) e.Close(); e = null; }

        /// <summary>The default device of a flow, or null when there is none.</summary>
        Volume.IMMDevice DefaultDevice(int flow, int role, out string id)
        {
            id = "";
            Volume.IMMDevice dev;
            if (devices == null || devices.GetDefaultAudioEndpoint(flow, role, out dev) != 0 || dev == null) return null;
            dev.GetId(out id);
            return dev;
        }

        /// <summary>Puts our callback on a device; heard is only called while this endpoint is still the one followed.</summary>
        Endpoint Open(Volume.IMMDevice dev, string id, Action<Endpoint, float, bool, bool> heard)
        {
            object o;
            var iid = typeof(Volume.IAudioEndpointVolume).GUID;
            dev.Activate(ref iid, 23, IntPtr.Zero, out o);
            var e = new Endpoint { Id = id, Control = (Volume.IAudioEndpointVolume)o };
            int mine = epoch;
            try { e.Listen(new VolumeEvents { Heard = (level, mute, ours) => Post(mine, delegate { heard(e, level, mute, ours); }) }); }
            catch (Exception) { e.Close(); throw; }
            return e;
        }

        void FollowOutput()
        {
            Volume.IMMDevice dev = null;
            try
            {
                string id;
                dev = DefaultDevice(0, 1, out id);          // playback, multimedia
                if (output != null && output.Id == id) return;
                Close(ref output);
                if (dev == null) { decider.Output("", "", 0, false, false, clock.ElapsedMilliseconds); return; }
                output = Open(dev, id, delegate(Endpoint from, float level, bool mute, bool ours)
                {
                    if (from == output) decider.Output(from.Id, "", level, mute, ours, clock.ElapsedMilliseconds);
                });
                float v; bool m;
                output.Control.GetMasterVolumeLevelScalar(out v);
                output.Control.GetMute(out m);
                string name = "";
                foreach (var d in new CoreAudioOutput().List()) if (d.Id == id) name = d.Name;
                decider.Output(id, name, v, m, false, clock.ElapsedMilliseconds);
            }
            catch (Exception ex) { Close(ref output); Log.Write("Sound output cannot be watched: " + ex.GetType().Name); }
            finally { if (dev != null) Marshal.ReleaseComObject(dev); }
        }

        void FollowMic()
        {
            Volume.IMMDevice dev = null;
            try
            {
                string id;
                dev = DefaultDevice(1, 2, out id);          // recording, communications
                if (mic != null && mic.Id == id) return;
                Close(ref mic);
                if (dev == null) { decider.Microphone("", false, false, clock.ElapsedMilliseconds); return; }
                mic = Open(dev, id, delegate(Endpoint from, float level, bool mute, bool ours)
                {
                    if (from == mic) decider.Microphone(from.Id, mute, ours, clock.ElapsedMilliseconds);
                });
                bool m;
                mic.Control.GetMute(out m);
                decider.Microphone(id, m, false, clock.ElapsedMilliseconds);
            }
            catch (Exception ex) { Close(ref mic); Log.Write("Microphone cannot be watched: " + ex.GetType().Name); }
            finally { if (dev != null) Marshal.ReleaseComObject(dev); }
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
                keyRead.Tick += delegate { keyRead.Stop(); ReadLocks(); Send(); };
                decider.ForgetLocks();
                ReadLocks();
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
            bool up = (Marshal.ReadInt16(raw, (int)header + 2) & 1) != 0;
            // Read a moment after the key is let go, when Windows has switched the lock
            if (up && (key == VkCapital || key == VkNumLock)) { keyRead.Stop(); keyRead.Start(); }
        }

        void ReadLocks()
        {
            decider.Lock(StatusKind.CapsLock, (GetKeyState(VkCapital) & 1) != 0, clock.ElapsedMilliseconds);
            decider.Lock(StatusKind.NumLock, (GetKeyState(VkNumLock) & 1) != 0, clock.ElapsedMilliseconds);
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
