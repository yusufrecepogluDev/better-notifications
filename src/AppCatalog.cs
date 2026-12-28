using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace BetterNotifications
{
    enum AppKind { Chat, Browser, Other }

    /// <summary>Knows which apps are chat apps or browsers, and looks up app names and icons in Windows.</summary>
    static class AppCatalog
    {
        public const string WhatsAppId = "5319275A.WhatsAppDesktop_cv1g1gvanyjgm!App";

        // To support another app, add the start of one part of its AppUserModelID (parts are split at . _ - ! and spaces).
        // "=x" means the whole part has to be x; use it for ordinary words that could be in the name of a game.
        static readonly string[] Chat = { "whatsapp", "discord", "telegram", "whispersystems", "=slack", "=teams", "msteams", "microsoftteams", "=messenger", "=viber", "=instagram", "teamspeak", "guilded" };
        static readonly string[] Browsers = { "=chrome", "operasoftware", "msedge", "microsoftedge", "firefox", "308046b0af4a39cb", "=brave", "bravesoftware", "=vivaldi", "=chromium", "librewolf", "yandexbrowser" };

        static readonly Dictionary<string, string> ChatSites = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "web.whatsapp.com", "WhatsApp Web" }, { "discord.com", "Discord" }, { "web.telegram.org", "Telegram" },
            { "app.slack.com", "Slack" }, { "teams.microsoft.com", "Teams" }, { "teams.live.com", "Teams" },
            { "messenger.com", "Messenger" }, { "instagram.com", "Instagram" }, { "messages.google.com", "Google Messages" },
        };

        public static AppKind KindOf(string id)
        {
            string s = (id ?? "").ToLowerInvariant();
            var parts = s.Split('.', '_', '-', '!', ' ');
            if (Matches(parts, Chat)) return AppKind.Chat;
            if (Matches(parts, Browsers) && !s.Contains("gameassist") && !s.Contains("devtools")) return AppKind.Browser;
            return AppKind.Other;
        }

        static bool Matches(string[] parts, string[] known)
        {
            foreach (var k in known)
                foreach (var p in parts)
                    if (k[0] == '=' ? p == k.Substring(1) : p.StartsWith(k, StringComparison.Ordinal)) return true;
            return false;
        }

        public static bool IsWhatsApp(string id) { return (id ?? "").IndexOf("whatsapp", StringComparison.OrdinalIgnoreCase) >= 0; }
        public static bool IsDiscord(string id) { return (id ?? "").IndexOf("discord", StringComparison.OrdinalIgnoreCase) >= 0; }
        public static bool IsChatSite(string host) { return SiteName(host) != null; }

        /// <summary>Friendly name for a known site, otherwise null.</summary>
        public static string SiteName(string host)
        {
            string n, h = host ?? "";
            // canary.discord.com counts as discord.com
            for (; h.IndexOf('.') > 0; h = h.Substring(h.IndexOf('.') + 1))
                if (ChatSites.TryGetValue(h, out n)) return n;
            return null;
        }

        /// <summary>Ids of apps that have sent notifications on this computer.</summary>
        public static List<string> KnownSenders()
        {
            var list = new List<string>();
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings"))
                    if (k != null)
                        foreach (var id in k.GetSubKeyNames())
                            if (!IsNoise(id)) list.Add(id);
            }
            catch (Exception ex) { Log.Write("App list could not be read: " + ex.GetType().Name); }
            return list;
        }

        static bool IsNoise(string id)
        {
            return id.StartsWith("NotifyIconGeneratedAumid", StringComparison.OrdinalIgnoreCase)
                || id.StartsWith("Windows.", StringComparison.OrdinalIgnoreCase)
                || id.StartsWith("MicrosoftWindows.", StringComparison.OrdinalIgnoreCase)
                || id.StartsWith("Microsoft.Windows.", StringComparison.OrdinalIgnoreCase)
                || id.StartsWith("windows.immersivecontrolpanel", StringComparison.OrdinalIgnoreCase)
                || id.StartsWith("{", StringComparison.Ordinal);
        }

        // ------------------------------------------------------------------ name and icon from the shell

        [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem
        {
            void BindToHandler(); void GetParent();
            [PreserveSig] int GetDisplayName(int sigdn, out IntPtr name);
        }

        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItemImageFactory { [PreserveSig] int GetImage(Native.SIZE size, int flags, out IntPtr hbm); }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        static extern int SHCreateItemFromParsingName(string path, IntPtr ctx, [In] ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out object item);

        static object Item(string id) { return Named("shell:AppsFolder\\" + id); }

        static object Named(string name)
        {
            var iid = new Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe");
            object o;
            return SHCreateItemFromParsingName(name, IntPtr.Zero, ref iid, out o) == 0 ? o : null;
        }

        /// <summary>The picture of a program file or of an installed app, for the caller to dispose, or null. Any STA thread; may be slow.</summary>
        public static Bitmap Picture(string file, string id, int size)
        {
            object o = null;
            try
            {
                var f = (o = id != null ? Item(id) : Named(file)) as IShellItemImageFactory;
                IntPtr h;
                if (f == null || f.GetImage(new Native.SIZE(size, size), 4 /* icon only */, out h) != 0) return null;
                try { return FromHBitmap(h); } finally { Native.DeleteObject(h); }
            }
            catch (Exception) { return null; }
            finally { if (o != null) Marshal.ReleaseComObject(o); }
        }

        /// <summary>The app's Start menu name, or null if Windows does not know the app.</summary>
        public static string NameOf(string id)
        {
            object o = null;
            try
            {
                var it = (o = Item(id)) as IShellItem;
                IntPtr p;
                if (it == null || it.GetDisplayName(0, out p) != 0) return null;
                string s = Marshal.PtrToStringUni(p);
                Marshal.FreeCoTaskMem(p);
                return string.IsNullOrEmpty(s) ? null : s;
            }
            catch { return null; }
            finally { if (o != null) Marshal.ReleaseComObject(o); }
        }

        static readonly Dictionary<string, Bitmap> icons = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);

        /// <summary>App icon (shared instance, do not dispose) or null. UI thread only.</summary>
        public static Bitmap IconOf(string id)
        {
            Bitmap b;
            if (icons.TryGetValue(id, out b)) return b;
            object o = null;
            try
            {
                var f = (o = Item(id)) as IShellItemImageFactory;
                IntPtr h;
                if (f != null && f.GetImage(new Native.SIZE(64, 64), 4 /* icon only */, out h) == 0)
                {
                    try { b = FromHBitmap(h); } finally { Native.DeleteObject(h); }
                }
            }
            catch { b = null; }
            finally { if (o != null) Marshal.ReleaseComObject(o); }
            icons[id] = b = b ?? RegisteredIcon(id);
            return b;
        }

        /// <summary>Parts of Windows itself, such as Windows Security, are not in the Start menu list but register a picture.</summary>
        static Bitmap RegisteredIcon(string id)
        {
            foreach (var root in new[] { Microsoft.Win32.Registry.CurrentUser, Microsoft.Win32.Registry.LocalMachine })
                try
                {
                    using (var k = root.OpenSubKey("SOFTWARE\\Classes\\AppUserModelId\\" + id))
                    {
                        string path = k == null ? null : k.GetValue("IconUri") as string;
                        if (path == null || path.Length < 3 || path[1] != ':' || !System.IO.File.Exists(path)) continue;    // local files only
                        using (var img = Image.FromFile(path)) return new Bitmap(img, 64, 64);
                    }
                }
                catch { }
            return null;
        }

        /// <summary>
        /// For some icons, mostly those of program files, Windows gives the colours without the transparency worked in, which would
        /// leave coloured dots along the edges: a colour stronger than its alpha tells.
        /// </summary>
        internal static unsafe void Premultiply(BitmapData d)
        {
            bool plain = false, seen = false;
            for (int y = 0; y < d.Height && !plain; y++)
            {
                byte* p = (byte*)d.Scan0 + y * d.Stride;
                for (int x = 0; x < d.Width; x++, p += 4) { if (p[3] != 0) seen = true; if (p[3] != 0 && (p[0] > p[3] || p[1] > p[3] || p[2] > p[3])) { plain = true; break; } }
            }
            if (!plain && seen) return;
            for (int y = 0; y < d.Height; y++)
            {
                byte* p = (byte*)d.Scan0 + y * d.Stride;
                for (int x = 0; x < d.Width; x++, p += 4)
                    if (!plain) p[3] = (byte)((p[0] | p[1] | p[2]) != 0 ? 255 : 0);       // a very old icon has no alpha at all
                    else for (int i = 0; i < 3; i++) p[i] = (byte)((p[i] * p[3] + 127) / 255);
            }
        }

        /// <summary>Image.FromHbitmap drops transparency; copy the 32-bit pixels as they are.</summary>
        static Bitmap FromHBitmap(IntPtr h)
        {
            using (var raw = Image.FromHbitmap(h))
            {
                var r = new Rectangle(0, 0, raw.Width, raw.Height);
                var dst = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppPArgb);
                var bmi = new Native.BITMAPINFOHEADER { biSize = 40, biWidth = r.Width, biHeight = -r.Height, biPlanes = 1, biBitCount = 32 };
                var d = dst.LockBits(r, ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                IntPtr dc = Native.GetDC(IntPtr.Zero);
                try { Native.GetDIBits(dc, h, 0, (uint)r.Height, d.Scan0, ref bmi, 0); }
                finally { Native.ReleaseDC(IntPtr.Zero, dc); Premultiply(d); dst.UnlockBits(d); }
                return dst;
            }
        }
    }
}
