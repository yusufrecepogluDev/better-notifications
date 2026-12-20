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

        // To support another app, add part of its AppUserModelID here.
        static readonly string[] Chat = { "whatsapp", "discord", "telegram", "signal", "slack", "teams", "messenger", "viber", "instagram", "element.desktop", "teamspeak", "guilded" };
        static readonly string[] Browsers = { "chrome", "opera", "msedge", "microsoftedge", "firefox", "308046b0af4a39cb", "brave", "vivaldi", "chromium", "zen", "librewolf", "yandexbrowser" };

        static readonly Dictionary<string, string> ChatSites = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "web.whatsapp.com", "WhatsApp Web" }, { "discord.com", "Discord" }, { "web.telegram.org", "Telegram" },
            { "app.slack.com", "Slack" }, { "teams.microsoft.com", "Teams" }, { "teams.live.com", "Teams" },
            { "messenger.com", "Messenger" }, { "instagram.com", "Instagram" }, { "messages.google.com", "Google Messages" },
        };

        public static AppKind KindOf(string id)
        {
            string s = (id ?? "").ToLowerInvariant();
            foreach (var c in Chat) if (s.Contains(c)) return AppKind.Chat;
            foreach (var b in Browsers) if (s.Contains(b) && !s.Contains("gameassist") && !s.Contains("devtools")) return AppKind.Browser;
            return AppKind.Other;
        }

        public static bool IsWhatsApp(string id) { return (id ?? "").IndexOf("whatsapp", StringComparison.OrdinalIgnoreCase) >= 0; }
        public static bool IsDiscord(string id) { return (id ?? "").IndexOf("discord", StringComparison.OrdinalIgnoreCase) >= 0; }
        public static bool IsChatSite(string host) { return ChatSites.ContainsKey(host ?? ""); }

        /// <summary>Friendly name for a known site, otherwise null.</summary>
        public static string SiteName(string host)
        {
            string n;
            return ChatSites.TryGetValue(host ?? "", out n) ? n : null;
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
            catch (Exception ex) { Log.Write("App list could not be read: " + ex.Message); }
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

        static object Item(string id)
        {
            var iid = new Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe");
            object o;
            return SHCreateItemFromParsingName("shell:AppsFolder\\" + id, IntPtr.Zero, ref iid, out o) == 0 ? o : null;
        }

        /// <summary>The app's Start menu name, or null if Windows does not know the app.</summary>
        public static string NameOf(string id)
        {
            try
            {
                var it = Item(id) as IShellItem;
                IntPtr p;
                if (it == null || it.GetDisplayName(0, out p) != 0) return null;
                string s = Marshal.PtrToStringUni(p);
                Marshal.FreeCoTaskMem(p);
                return string.IsNullOrEmpty(s) ? null : s;
            }
            catch { return null; }
        }

        static readonly Dictionary<string, Bitmap> icons = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);

        /// <summary>App icon (shared instance, do not dispose) or null. UI thread only.</summary>
        public static Bitmap IconOf(string id)
        {
            Bitmap b;
            if (icons.TryGetValue(id, out b)) return b;
            try
            {
                var f = Item(id) as IShellItemImageFactory;
                IntPtr h;
                if (f != null && f.GetImage(new Native.SIZE(64, 64), 4 /* icon only */, out h) == 0)
                {
                    try { b = FromHBitmap(h); } finally { Native.DeleteObject(h); }
                }
            }
            catch { b = null; }
            icons[id] = b;
            return b;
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
                finally { Native.ReleaseDC(IntPtr.Zero, dc); dst.UnlockBits(d); }
                return dst;
            }
        }
    }
}
