using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace BetterNotifications
{
    /// <summary>One active playback device Windows knows about.</summary>
    sealed class AudioDevice
    {
        public string Id = "", Name = "";
        public bool Default;
    }

    /// <summary>Reads the active playback devices and switches the default. Replaced by a fake in tests.</summary>
    interface IAudioOutputSource
    {
        AudioDevice[] List();
        string DefaultId();
        bool SetDefault(string id);
    }

    /// <summary>Lists active playback devices and switches the default for all three roles through Core Audio.</summary>
    sealed class CoreAudioOutput : IAudioOutputSource
    {
        const int Render = 0, StateActive = 1, StgmRead = 0;
        const int RoleConsole = 0, RoleMultimedia = 1, RoleCommunications = 2;
        const ushort VtLpwstr = 31;

        static readonly Guid MMDeviceEnumeratorClass = new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E");
        static readonly Guid PolicyConfigClass = new Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9");
        static readonly PropertyKey FriendlyNameKey = new PropertyKey { FmtId = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Pid = 14 };

        [StructLayout(LayoutKind.Sequential)]
        struct PropertyKey
        {
            public Guid FmtId;
            public uint Pid;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct PropVariant
        {
            public ushort Vt, R1, R2, R3;
            public IntPtr Ptr, Ptr2;
        }

        [DllImport("ole32.dll")]
        static extern int PropVariantClear(ref PropVariant value);

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int flow, int stateMask, out IMMDeviceCollection devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
        }

        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceCollection
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int Item(uint index, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice
        {
            [PreserveSig] int Activate([In] ref Guid iid, int context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object result);
            [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
            [PreserveSig] int GetId(out IntPtr id);
        }

        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPropertyStore
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int GetAt(uint index, out PropertyKey key);
            [PreserveSig] int GetValue([In] ref PropertyKey key, out PropVariant value);
        }

        [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPolicyConfig
        {
            // SetDefaultEndpoint is the 11th method after IUnknown's three
            [PreserveSig] int GetMixFormat();
            [PreserveSig] int GetDeviceFormat();
            [PreserveSig] int ResetDeviceFormat();
            [PreserveSig] int SetDeviceFormat();
            [PreserveSig] int GetProcessingPeriod();
            [PreserveSig] int SetProcessingPeriod();
            [PreserveSig] int GetShareMode();
            [PreserveSig] int SetShareMode();
            [PreserveSig] int GetPropertyValue();
            [PreserveSig] int SetPropertyValue();
            [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int role);
        }

        static void Release(object com)
        {
            if (com != null) try { Marshal.ReleaseComObject(com); } catch (Exception) { }
        }

        static IMMDeviceEnumerator CreateEnumerator()
        {
            var type = Type.GetTypeFromCLSID(MMDeviceEnumeratorClass);
            if (type == null) return null;
            object raw = Activator.CreateInstance(type);
            var enumerator = raw as IMMDeviceEnumerator;
            if (enumerator == null) Release(raw);
            return enumerator;
        }

        static string ReadId(IMMDevice dev)
        {
            IntPtr ptr;
            int hr = dev.GetId(out ptr);
            if (hr < 0 || ptr == IntPtr.Zero) return "";
            try { return Marshal.PtrToStringUni(ptr) ?? ""; }
            finally { Marshal.FreeCoTaskMem(ptr); }
        }

        static string ReadName(IMMDevice dev)
        {
            IPropertyStore store = null;
            try
            {
                int hr = dev.OpenPropertyStore(StgmRead, out store);
                if (hr < 0 || store == null) return "";
                var key = FriendlyNameKey;
                PropVariant pv;
                hr = store.GetValue(ref key, out pv);
                if (hr < 0) return "";
                try { return pv.Vt == VtLpwstr && pv.Ptr != IntPtr.Zero ? (Marshal.PtrToStringUni(pv.Ptr) ?? "").Trim() : ""; }
                finally { PropVariantClear(ref pv); }
            }
            finally { Release(store); }
        }

        static string DefaultIdOf(IMMDeviceEnumerator enumerator)
        {
            IMMDevice def = null;
            try
            {
                int hr = enumerator.GetDefaultAudioEndpoint(Render, RoleMultimedia, out def);
                if (hr < 0 || def == null) return "";
                return ReadId(def);
            }
            finally { Release(def); }
        }

        public string DefaultId()
        {
            IMMDeviceEnumerator e = null;
            try
            {
                e = CreateEnumerator();
                return e == null ? "" : DefaultIdOf(e);
            }
            catch (Exception ex) { Log.Write("Default sound output could not be read: " + ex.GetType().Name); return ""; }
            finally { Release(e); }
        }

        public AudioDevice[] List()
        {
            IMMDeviceEnumerator e = null;
            IMMDeviceCollection col = null;
            try
            {
                e = CreateEnumerator();
                if (e == null) return new AudioDevice[0];
                string defId = DefaultIdOf(e);
                int hr = e.EnumAudioEndpoints(Render, StateActive, out col);
                if (hr < 0 || col == null) { Log.Write("Sound outputs could not be listed: 0x" + hr.ToString("X8")); return new AudioDevice[0]; }
                uint count;
                hr = col.GetCount(out count);
                if (hr < 0) { Log.Write("Sound output count could not be read: 0x" + hr.ToString("X8")); return new AudioDevice[0]; }
                var list = new List<AudioDevice>((int)Math.Min(count, 64u));
                for (uint i = 0; i < count; i++)
                {
                    IMMDevice dev = null;
                    try
                    {
                        hr = col.Item(i, out dev);
                        if (hr < 0 || dev == null) continue;
                        string id = ReadId(dev);
                        if (id.Length == 0) continue;
                        list.Add(new AudioDevice
                        {
                            Id = id,
                            Name = ReadName(dev),
                            Default = defId.Length > 0 && string.Equals(id, defId, StringComparison.OrdinalIgnoreCase),
                        });
                    }
                    finally { Release(dev); }
                }
                return list.ToArray();
            }
            catch (Exception ex) { Log.Write("Sound outputs could not be listed: " + ex.GetType().Name); return new AudioDevice[0]; }
            finally { Release(col); Release(e); }
        }

        public bool SetDefault(string id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            object raw = null;
            IPolicyConfig policy = null;
            try
            {
                var type = Type.GetTypeFromCLSID(PolicyConfigClass);
                if (type == null) return false;
                raw = Activator.CreateInstance(type);
                policy = raw as IPolicyConfig;
                if (policy == null) { Log.Write("Sound output policy interface is not available"); return false; }
                foreach (int role in new[] { RoleConsole, RoleMultimedia, RoleCommunications })
                {
                    int hr = policy.SetDefaultEndpoint(id, role);
                    if (hr < 0) { Log.Write("Sound output could not be changed: 0x" + hr.ToString("X8")); return false; }
                }
                return true;
            }
            catch (Exception ex) { Log.Write("Sound output could not be changed: " + ex.GetType().Name); return false; }
            finally { Release(policy ?? raw); }
        }
    }

    /// <summary>
    /// Reads and switches sound outputs on a worker thread, posting results to the UI thread.
    /// Never polls and never switches without a Pick call.
    /// </summary>
    sealed class AudioOutputs
    {
        readonly Action<Action> post;
        readonly IAudioOutputSource source;
        readonly object gate = new object();
        int seq;

        public AudioDevice[] Devices { get; private set; }
        public bool Failed { get; private set; }
        public event Action Changed;

        public AudioOutputs(Action<Action> post) : this(post, new CoreAudioOutput()) { }

        public AudioOutputs(Action<Action> post, IAudioOutputSource source)
        {
            this.post = post;
            this.source = source;
            Devices = new AudioDevice[0];
        }

        /// <summary>What to show for a device in the list: its friendly name, or a fallback when Windows has none.</summary>
        public static string DisplayName(string name)
        {
            string s = (name ?? "").Trim();
            return s.Length > 0 ? s : Lang.T("island.output.unnamed");
        }

        /// <summary>Sets the default playback device and reads the default back to be sure it really changed. Never throws.</summary>
        public static bool Switch(IAudioOutputSource source, string id)
        {
            if (source == null || string.IsNullOrEmpty(id)) return false;
            try
            {
                string before = source.DefaultId() ?? "";
                if (string.Equals(before, id, StringComparison.OrdinalIgnoreCase)) return true;
                if (!source.SetDefault(id)) return false;
                string after = source.DefaultId() ?? "";
                return string.Equals(after, id, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) { Log.Write("Sound output could not be changed: " + ex.GetType().Name); return false; }
        }

        AudioDevice[] SafeList()
        {
            try { return source.List() ?? new AudioDevice[0]; }
            catch (Exception ex) { Log.Write("Sound outputs could not be listed: " + ex.GetType().Name); return new AudioDevice[0]; }
        }

        public void ClearError() { Failed = false; }

        /// <summary>Developer tool and tests: sets made-up devices without touching Core Audio.</summary>
        public void SetFake(AudioDevice[] list, bool failed)
        {
            Interlocked.Increment(ref seq);
            Devices = list ?? new AudioDevice[0];
            Failed = failed;
        }

        /// <summary>Reads the active playback devices on a worker thread and notifies on the UI thread.</summary>
        public void Refresh()
        {
            int mine = Interlocked.Increment(ref seq);
            ThreadPool.QueueUserWorkItem(delegate
            {
                AudioDevice[] list;
                lock (gate) list = SafeList();
                post(delegate
                {
                    if (mine != Interlocked.CompareExchange(ref seq, 0, 0)) return;
                    Devices = list;
                    Raise();
                });
            });
        }

        /// <summary>Switches to <paramref name="id"/> on a worker thread and posts the result to the UI thread.</summary>
        public void Pick(string id, Action<bool> done)
        {
            if (string.IsNullOrEmpty(id))
            {
                Failed = true;
                if (done != null) done(false);
                Raise();
                return;
            }
            int mine = Interlocked.Increment(ref seq);
            Failed = false;
            ThreadPool.QueueUserWorkItem(delegate
            {
                bool ok;
                AudioDevice[] list;
                lock (gate)
                {
                    ok = Switch(source, id);
                    list = SafeList();
                }
                post(delegate
                {
                    if (mine != Interlocked.CompareExchange(ref seq, 0, 0)) return;
                    Devices = list;
                    Failed = !ok;
                    if (done != null) done(ok);
                    Raise();
                });
            });
        }

        void Raise() { var h = Changed; if (h != null) h(); }
    }
}
