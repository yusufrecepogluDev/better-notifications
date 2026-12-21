using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;
using Microsoft.Win32;

namespace BetterNotifications
{
    /// <summary>
    /// Does what Windows does when you click a notification: hands the app the notification's own launch data, so it
    /// opens the right chat. Apps that offer no way to do that are brought to the front instead.
    /// </summary>
    static class Opener
    {
        /// <param name="done">called on a worker thread with true if something was opened</param>
        public static void Open(Toast t, Action<bool> done)
        {
            // Only the process that got the click may pass the right to come to the front on to the app
            AllowSetForegroundWindow(-1);
            var th = new Thread(() =>
            {
                string how = null;
                try { how = Run(t); }
                catch (Exception ex) { Log.Write("Could not open " + t.AppId + ": " + ex.GetType().Name); }
                Log.Write("Card clicked, " + t.AppId + ": " + (how ?? "nothing to open"));
                done(how != null);
            }) { IsBackground = true, Name = "Opener" };
            th.SetApartmentState(ApartmentState.STA);
            th.Start();
        }

        static string Run(Toast t)
        {
            if (t.Protocol)
            {
                if (!SafeLink(t.Launch)) return null;
                return Start(t.Launch) ? "link" : App(t.AppId);
            }
            // A test card has no notification behind it, so it only opens the app
            if (t.Id != 0)
            {
                string link = ClaudeLink(t);
                if (link != null && Start(link)) return "chat";
                Guid activator;
                IntPtr before = Native.GetForegroundWindow();
                var took = System.Diagnostics.Stopwatch.StartNew();
                if (FindActivator(t.AppId, out activator) && Activate(activator, t))
                {
                    // Some apps switch to the chat but leave their window behind the game. Starting a browser again would
                    // open a second window, so browsers are left alone. A slow answer means the app is only just starting.
                    if (AppCatalog.KindOf(t.AppId) == AppKind.Browser || CameToFront(before, took.ElapsedMilliseconds > 700 ? 6000 : 900)) return "notification";
                    return App(t.AppId) != null ? "notification, then app" : "notification";
                }
            }
            return App(t.AppId);
        }

        static bool CameToFront(IntPtr before, int ms)
        {
            for (int i = 0; i < ms / 50; i++)
            {
                IntPtr now = Native.GetForegroundWindow();
                if (now != before && now != IntPtr.Zero) return true;
                Thread.Sleep(50);
            }
            return false;
        }

        // ------------------------------------------------------------------ links

        /// <summary>Links go to Windows like on a real click, but never a path to a file or folder.</summary>
        public static bool SafeLink(string s)
        {
            Uri u;
            return Uri.TryCreate(s, UriKind.Absolute, out u) && !u.IsFile && !u.IsUnc && s.IndexOf(':') > 1
                && !u.Scheme.Equals("shell", StringComparison.OrdinalIgnoreCase) && !u.Scheme.Equals("javascript", StringComparison.OrdinalIgnoreCase);
        }

        static readonly Regex ClaudeSession = new Regex("local_[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}(?![0-9a-f-])");

        /// <summary>The Claude app registers no activator, but names the session in the notification's tag or group.</summary>
        public static string ClaudeLink(Toast t)
        {
            if (!t.AppId.StartsWith("Claude_", StringComparison.OrdinalIgnoreCase)) return null;
            foreach (var s in new[] { t.Tag, t.Launch, t.Group })
            {
                var m = ClaudeSession.Match(s ?? "");
                if (m.Success) return "claude://claude.ai/epitaxy/" + m.Value;
            }
            return null;
        }

        static bool Start(string target)
        {
            try { using (System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true })) { } return true; }
            catch (Exception ex) { Log.Write("Link not opened: " + ex.GetType().Name); return false; }
        }

        // ------------------------------------------------------------------ the notification's own activator

        [ComImport, Guid("53E31837-6600-4A81-9395-75CFFE746F94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface INotificationActivationCallback
        {
            [PreserveSig] int Activate([MarshalAs(UnmanagedType.LPWStr)] string appId, [MarshalAs(UnmanagedType.LPWStr)] string args, IntPtr data, uint count);
        }

        static bool Activate(Guid clsid, Toast t)
        {
            const uint LocalServer = 4;     // never load the app's code into our own process
            var iid = typeof(INotificationActivationCallback).GUID;
            object o;
            int hr = CoCreateInstance(ref clsid, IntPtr.Zero, LocalServer, ref iid, out o);
            if (hr == 0)
                try
                {
                    CoAllowSetForegroundWindow(o, IntPtr.Zero);
                    hr = ((INotificationActivationCallback)o).Activate(t.AppId, t.Launch, IntPtr.Zero, 0);
                }
                finally { Marshal.ReleaseComObject(o); }
            if (hr < 0) Log.Write("Activator answered 0x" + hr.ToString("X8"));
            return hr >= 0;
        }

        static readonly Dictionary<string, Guid> activators = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);

        public static bool FindActivator(string appId, out Guid clsid)
        {
            lock (activators)
            {
                if (!activators.TryGetValue(appId, out clsid))
                {
                    if (!FromPackage(appId, out clsid) && !FromRegistry(appId, out clsid) && !FromStartMenu(appId, out clsid)) clsid = Guid.Empty;
                    activators[appId] = clsid;      // also remembers that there is none
                }
                return clsid != Guid.Empty;
            }
        }

        /// <summary>Store apps name it in their manifest.</summary>
        static bool FromPackage(string appId, out Guid clsid)
        {
            clsid = Guid.Empty;
            int bang = appId.IndexOf('!');
            if (bang <= 0) return false;
            string dir = PackageDir(appId.Substring(0, bang));
            if (dir == null) return false;
            try
            {
                var doc = new XmlDocument { XmlResolver = null };
                doc.Load(Path.Combine(dir, "AppxManifest.xml"));
                foreach (XmlElement app in doc.GetElementsByTagName("Application"))
                {
                    if (app.GetAttribute("Id") != appId.Substring(bang + 1)) continue;
                    foreach (XmlNode n in app.SelectNodes(".//@ToastActivatorCLSID")) if (Guid.TryParse(n.Value, out clsid)) return true;
                }
            }
            catch (Exception ex) { Log.Write("Manifest not readable: " + ex.GetType().Name); }
            return false;
        }

        static string PackageDir(string family)
        {
            uint count = 0, len = 0;
            GetPackagesByPackageFamily(family, ref count, null, ref len, null);
            if (count == 0 || len == 0) return null;
            var names = new IntPtr[count];
            var buffer = new char[len];
            var pin = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            try
            {
                if (GetPackagesByPackageFamily(family, ref count, names, ref len, buffer) != 0) return null;
                uint n = 1024;
                var path = new StringBuilder((int)n);
                return GetPackagePathByFullName(Marshal.PtrToStringUni(names[0]), ref n, path) == 0 ? path.ToString() : null;
            }
            finally { pin.Free(); }
        }

        static bool FromRegistry(string appId, out Guid clsid)
        {
            clsid = Guid.Empty;
            foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
                using (var k = root.OpenSubKey("SOFTWARE\\Classes\\AppUserModelId\\" + appId))
                    if (k != null && Guid.TryParse(k.GetValue("CustomActivator") as string, out clsid)) return true;
            return false;
        }

        /// <summary>Desktop apps such as Discord and the browsers name it in their Start menu shortcut.</summary>
        static bool FromStartMenu(string appId, out Guid clsid)
        {
            clsid = Guid.Empty;
            foreach (var root in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms })
            {
                string[] files;
                try { files = Directory.GetFiles(Environment.GetFolderPath(root), "*.lnk", SearchOption.AllDirectories); }
                catch (Exception) { continue; }
                foreach (var f in files) if (ReadShortcut(f, appId, out clsid)) return true;
            }
            return false;
        }

        static bool ReadShortcut(string file, string appId, out Guid clsid)
        {
            clsid = Guid.Empty;
            object o;
            var iid = typeof(IPropertyStore).GUID;
            if (SHGetPropertyStoreFromParsingName(file, IntPtr.Zero, 0, ref iid, out o) != 0) return false;
            var store = (IPropertyStore)o;
            var v = new PropVariant();
            try
            {
                var key = new PropertyKey { Format = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), Id = 5 };       // AppUserModel.ID
                if (store.GetValue(ref key, out v) != 0 || v.Type != 31 || !appId.Equals(Marshal.PtrToStringUni(v.Pointer), StringComparison.OrdinalIgnoreCase)) return false;
                PropVariantClear(ref v);
                key.Id = 26;                                                                                          // AppUserModel.ToastActivatorCLSID
                if (store.GetValue(ref key, out v) != 0 || v.Type != 72) return false;
                clsid = (Guid)Marshal.PtrToStructure(v.Pointer, typeof(Guid));
                return true;
            }
            finally { PropVariantClear(ref v); Marshal.ReleaseComObject(store); }
        }

        // ------------------------------------------------------------------ just the app

        [ComImport, Guid("2e941141-7f97-4756-ba1d-9decde894a3f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IApplicationActivationManager
        {
            [PreserveSig] int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string appId, [MarshalAs(UnmanagedType.LPWStr)] string args, int options, out uint pid);
        }

        /// <summary>Starts an app by its AppUserModelID, or brings it forward if it runs. Only for apps Windows knows. <paramref name="done"/> is called on a worker thread.</summary>
        public static void StartApp(string appId, Action<bool> done)
        {
            AllowSetForegroundWindow(-1);       // the click was ours, so we may pass the right on
            var th = new Thread(() =>
            {
                bool ok = false;
                try { ok = App(appId) != null; } catch (Exception ex) { Log.Write("App could not be started: " + ex.GetType().Name); }
                if (done != null) done(ok);
            }) { IsBackground = true, Name = "Opener" };
            th.SetApartmentState(ApartmentState.STA);
            th.Start();
        }

        static string App(string appId)
        {
            if (appId.IndexOf('!') > 0)
            {
                var clsid = new Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C");
                var iid = typeof(IApplicationActivationManager).GUID;
                object o;
                uint pid;
                if (CoCreateInstance(ref clsid, IntPtr.Zero, 5, ref iid, out o) == 0)
                    try
                    {
                        CoAllowSetForegroundWindow(o, IntPtr.Zero);
                        if (((IApplicationActivationManager)o).ActivateApplication(appId, null, 0, out pid) >= 0) return "app";
                    }
                    finally { Marshal.ReleaseComObject(o); }
            }
            // Asking for an app that Windows does not know would open a folder window instead
            return AppCatalog.NameOf(appId) != null && Start("shell:AppsFolder\\" + appId) ? "app" : null;
        }

        // ------------------------------------------------------------------ Windows

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        struct PropertyKey { public Guid Format; public int Id; }

        [StructLayout(LayoutKind.Sequential)]
        struct PropVariant { public ushort Type; ushort a, b, c; public IntPtr Pointer; IntPtr d; }

        [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPropertyStore { void GetCount(); void GetAt(); [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant v); }

        [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int pid);
        [DllImport("ole32.dll")] static extern int CoAllowSetForegroundWindow([MarshalAs(UnmanagedType.IUnknown)] object o, IntPtr reserved);
        [DllImport("ole32.dll")] static extern int CoCreateInstance(ref Guid clsid, IntPtr outer, uint context, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out object o);
        [DllImport("ole32.dll")] static extern int PropVariantClear(ref PropVariant v);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHGetPropertyStoreFromParsingName(string path, IntPtr context, int flags, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out object store);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern int GetPackagesByPackageFamily(string family, ref uint count, [Out] IntPtr[] names, ref uint length, [Out] char[] buffer);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern int GetPackagePathByFullName(string name, ref uint length, StringBuilder path);
    }
}
