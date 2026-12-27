using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace BetterNotifications
{
    /// <summary>
    /// Which programs can be playing the sound of a media session. A wrong guess would turn down some other app, so
    /// anything that is not clearly one program gives an empty answer, and the slider for it stays off.
    /// </summary>
    static class AppSound
    {
        // First part of an AppUserModelID (split at . _ ! and -) and the program that plays for it
        static readonly string[,] Known =
        {
            { "chrome", "chrome" }, { "msedge", "msedge" }, { "microsoftedge", "msedge" }, { "firefox", "firefox" }, { "308046b0af4a39cb", "firefox" },
            { "brave", "brave" }, { "bravesoftware", "brave" }, { "vivaldi", "vivaldi" }, { "chromium", "chromium" }, { "librewolf", "librewolf" },
            { "operasoftware", "opera" }, { "yandexbrowser", "browser" },
        };

        /// <summary>Program names (without .exe) for an AppUserModelID; empty when they cannot be told.</summary>
        public static string[] Programs(string aumid)
        {
            if (string.IsNullOrEmpty(aumid)) return new string[0];
            string s = aumid.Trim();
            if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return One(System.IO.Path.GetFileNameWithoutExtension(s));
            string first = s.Split('.', '_', '!', '-', ' ')[0].ToLowerInvariant();
            for (int i = 0; i < Known.GetLength(0); i++) if (Known[i, 0] == first) return One(Known[i, 1]);
            // Squirrel apps (com.squirrel.Name.Name) are started as Name.exe
            string[] p = s.Split('.');
            if (p.Length == 4 && p[0].Equals("com", StringComparison.OrdinalIgnoreCase) && p[1].Equals("squirrel", StringComparison.OrdinalIgnoreCase)) return One(p[3]);
            return new string[0];
        }

        /// <summary>The package family of a Store app ("Name_hash!App"), or null.</summary>
        public static string Family(string aumid)
        {
            int bang = (aumid ?? "").IndexOf('!');
            return bang > 0 && aumid.IndexOf('_') > 0 && aumid.IndexOf('_') < bang ? aumid.Substring(0, bang) : null;
        }

        static string[] One(string name) { return string.IsNullOrEmpty(name) ? new string[0] : new[] { name.ToLowerInvariant() }; }
    }

    /// <summary>The sound of the whole computer and of single apps, through Windows' Core Audio. UI thread only.</summary>
    sealed class Volume : IDisposable
    {
        #region Core Audio
        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IMMDeviceEnumerator
        {
            void EnumAudioEndpoints(int flow, int mask, out IntPtr devices);
            void GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IMMDevice
        {
            void Activate([In] ref Guid iid, int context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object result);
            void OpenPropertyStore(int access, out IntPtr store);
            void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        }

        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IAudioEndpointVolume
        {
            void RegisterControlChangeNotify(IntPtr notify);
            void UnregisterControlChangeNotify(IntPtr notify);
            void GetChannelCount(out int count);
            void SetMasterVolumeLevel(float db, [In] ref Guid context);
            void SetMasterVolumeLevelScalar(float level, [In] ref Guid context);
            void GetMasterVolumeLevel(out float db);
            void GetMasterVolumeLevelScalar(out float level);
            void SetChannelVolumeLevel(uint channel, float db, [In] ref Guid context);
            void SetChannelVolumeLevelScalar(uint channel, float level, [In] ref Guid context);
            void GetChannelVolumeLevel(uint channel, out float db);
            void GetChannelVolumeLevelScalar(uint channel, out float level);
            void SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, [In] ref Guid context);
            void GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
        }

        [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IAudioSessionManager2
        {
            void GetAudioSessionControl(IntPtr group, uint flags, out IntPtr control);
            void GetSimpleAudioVolume(IntPtr group, uint flags, out IntPtr volume);
            void GetSessionEnumerator(out IAudioSessionEnumerator sessions);
        }

        [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IAudioSessionEnumerator
        {
            void GetCount(out int count);
            void GetSession(int index, out IAudioSessionControl2 session);
        }

        [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IAudioSessionControl2
        {
            // Those of IAudioSessionControl come first: COM does not inherit them for us
            void GetState(out int state);
            void GetDisplayName(out IntPtr name);
            void SetDisplayName(IntPtr name, [In] ref Guid context);
            void GetIconPath(out IntPtr path);
            void SetIconPath(IntPtr path, [In] ref Guid context);
            void GetGroupingParam(out Guid group);
            void SetGroupingParam([In] ref Guid group, [In] ref Guid context);
            void RegisterAudioSessionNotification(IntPtr events);
            void UnregisterAudioSessionNotification(IntPtr events);
            void GetSessionIdentifier(out IntPtr id);
            void GetSessionInstanceIdentifier(out IntPtr id);
            void GetProcessId(out uint pid);
            [PreserveSig] int IsSystemSoundsSession();
        }

        [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface ISimpleAudioVolume
        {
            void SetMasterVolume(float level, [In] ref Guid context);
            void GetMasterVolume(out float level);
            void SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, [In] ref Guid context);
            void GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
        }

        static readonly Guid MMDeviceEnumeratorClass = new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E");
        static readonly Guid EndpointVolumeId = new Guid("5CDF2C82-841E-4546-9722-0CF74078229A");
        static readonly Guid SessionManagerId = new Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");
        #endregion

        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern int GetPackageFamilyName(IntPtr process, ref int length, StringBuilder name);

        const uint QueryLimited = 0x1000;
        string deviceId = "";
        bool failing;                   // the last call failed: said once, not at every second
        IAudioEndpointVolume master;
        IAudioSessionManager2 sessions;

        /// <summary>The loudness of one app (all the sessions it has), as the user would see it in the volume mixer.</summary>
        public sealed class App
        {
            internal List<ISimpleAudioVolume> Sessions = new List<ISimpleAudioVolume>();
            public int Count { get { return Sessions.Count; } }
            Guid none = Guid.Empty;

            // A session that ended while we hold it throws; that is not worth more than a zero or a skipped call
            public float Level
            {
                get
                {
                    float best = 0;
                    foreach (var s in Sessions) { try { float v; s.GetMasterVolume(out v); best = Math.Max(best, v); } catch (Exception) { } }
                    return best;
                }
                set { foreach (var s in Sessions) { try { s.SetMasterVolume(Math.Max(0, Math.Min(1, value)), ref none); } catch (Exception) { } } }
            }

            public bool Muted
            {
                get
                {
                    bool any = false;
                    foreach (var s in Sessions) { try { bool m; s.GetMute(out m); if (!m) return false; any = true; } catch (Exception) { } }
                    return any;
                }
                set { foreach (var s in Sessions) { try { s.SetMute(value, ref none); } catch (Exception) { } } }
            }

            internal void Release() { foreach (var s in Sessions) { try { Marshal.ReleaseComObject(s); } catch (Exception) { } } Sessions.Clear(); }
        }

        void Connect()
        {
            var e = (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(MMDeviceEnumeratorClass));
            IMMDevice dev = null;
            try
            {
                e.GetDefaultAudioEndpoint(0, 1, out dev);       // playback, multimedia
                string name;
                dev.GetId(out name);
                if (master != null && name == deviceId) return;
                if (master != null) Drop();                      // the default device has changed: follow it
                deviceId = name ?? "";
                object o;
                var id = EndpointVolumeId;
                dev.Activate(ref id, 23, IntPtr.Zero, out o);
                master = (IAudioEndpointVolume)o;
                id = SessionManagerId;
                dev.Activate(ref id, 23, IntPtr.Zero, out o);
                sessions = (IAudioSessionManager2)o;
            }
            finally { if (dev != null) Marshal.ReleaseComObject(dev); Marshal.ReleaseComObject(e); }
        }

        /// <summary>One line in the log for a run of failures, not one per second.</summary>
        void Fail(string what) { if (!failing) Log.Write(what); failing = true; }

        /// <summary>Starts over with the sound device that is the default now.</summary>
        void Drop()
        {
            try { if (master != null) Marshal.ReleaseComObject(master); if (sessions != null) Marshal.ReleaseComObject(sessions); } catch (Exception) { }
            master = null; sessions = null;
        }

        // ------------------------------------------------------------------ the whole computer

        /// <returns>false when there is no sound device</returns>
        public bool Read(out float level, out bool muted)
        {
            level = 0; muted = false;
            try { Connect(); master.GetMasterVolumeLevelScalar(out level); master.GetMute(out muted); failing = false; return true; }
            catch (Exception ex) { Drop(); Fail("Computer volume could not be read: " + ex.GetType().Name); return false; }
        }

        public void SetLevel(float level)
        {
            try { Connect(); SetOwn(master, level); }
            catch (Exception ex) { Drop(); Fail("Computer volume could not be changed: " + ex.GetType().Name); }
        }

        public void SetMuted(bool muted)
        {
            try { Connect(); SetOwn(master, muted); }
            catch (Exception ex) { Drop(); Fail("Computer sound could not be muted: " + ex.GetType().Name); }
        }

        // Our changes carry our context, so StatusWatch can tell them apart
        internal static void SetOwn(IAudioEndpointVolume to, float level) { var ours = StatusWatch.OwnContext; to.SetMasterVolumeLevelScalar(Math.Max(0, Math.Min(1, level)), ref ours); }
        internal static void SetOwn(IAudioEndpointVolume to, bool muted) { var ours = StatusWatch.OwnContext; to.SetMute(muted, ref ours); }

        // ------------------------------------------------------------------ one app

        /// <returns>the sessions of the app with this AppUserModelID, or null when they cannot be told for sure</returns>
        public App ForApp(string aumid)
        {
            var names = AppSound.Programs(aumid);
            string family = AppSound.Family(aumid);
            if (names.Length == 0 && family == null) return null;
            var app = new App();
            try
            {
                Connect();
                IAudioSessionEnumerator list;
                sessions.GetSessionEnumerator(out list);
                int n;
                list.GetCount(out n);
                for (int i = 0; i < n; i++)
                {
                    IAudioSessionControl2 c;
                    list.GetSession(i, out c);
                    uint pid;
                    c.GetProcessId(out pid);
                    bool mine = pid != 0 && c.IsSystemSoundsSession() != 0 && Belongs(pid, names, family);
                    if (mine) app.Sessions.Add((ISimpleAudioVolume)c);
                    else Marshal.ReleaseComObject(c);
                }
                Marshal.ReleaseComObject(list);
            }
            catch (Exception ex) { Drop(); Fail("App sessions could not be listed: " + ex.GetType().Name); app.Release(); return null; }
            return app;
        }

        static bool Belongs(uint pid, string[] names, string family)
        {
            IntPtr h = OpenProcess(QueryLimited, false, pid);
            if (h == IntPtr.Zero) return false;
            try
            {
                if (family != null)
                {
                    int len = 256;
                    var f = new StringBuilder(len);
                    if (GetPackageFamilyName(h, ref len, f) == 0 && f.ToString().Equals(family, StringComparison.OrdinalIgnoreCase)) return true;
                }
                if (names.Length == 0) return false;
                int size = 1024;
                var sb = new StringBuilder(size);
                if (!QueryFullProcessImageName(h, 0, sb, ref size)) return false;
                return Array.IndexOf(names, System.IO.Path.GetFileNameWithoutExtension(sb.ToString()).ToLowerInvariant()) >= 0;
            }
            finally { CloseHandle(h); }
        }

        public void Dispose() { Drop(); }
    }
}
