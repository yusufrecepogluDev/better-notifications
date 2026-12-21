using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace BetterNotifications
{
    /// <summary>Brings the app that plays (or Discord) to the front, from a click on the island.</summary>
    static class AppFocus
    {
        /// <summary>
        /// Which window to bring forward: one of the program's own, and if the title is known the one that shows it, else the one
        /// that was in front most recently. With <paramref name="needTitle"/> (a web app shares its program with a whole browser) no
        /// window is taken unless its title matches. Windows come front to back. Pure.
        /// </summary>
        public static IntPtr Choose(IList<TopWindow> windows, string[] programs, string title, bool needTitle)
        {
            IntPtr first = IntPtr.Zero;
            foreach (var w in windows)
            {
                if (Array.IndexOf(programs, w.Program) < 0) continue;
                if (!string.IsNullOrEmpty(title) && w.Title.IndexOf(title, StringComparison.CurrentCultureIgnoreCase) >= 0) return w.Handle;
                if (first == IntPtr.Zero) first = w.Handle;
            }
            return needTitle ? IntPtr.Zero : first;
        }

        /// <summary>Whether the app that plays can be told for sure, so that a click may open it.</summary>
        public static bool Known(string aumid) { return AppSound.Programs(aumid).Length > 0 || AppSound.Family(aumid) != null; }

        /// <summary>A web app of a browser has its own window, but it is the browser's program.</summary>
        public static bool IsWebApp(string aumid) { return (aumid ?? "").IndexOf("_crx_", StringComparison.OrdinalIgnoreCase) >= 0; }

        /// <summary>Call on the UI thread, right after the click.</summary>
        public static void Bring(string aumid, string title)
        {
            if (!Known(aumid)) return;
            try
            {
                var programs = AppSound.Programs(aumid);
                if (programs.Length > 0)
                {
                    IntPtr h = Choose(WindowList.Every(), programs, title, IsWebApp(aumid));
                    if (h != IntPtr.Zero) { Raise(h); return; }
                }
                Opener.StartApp(aumid, null);       // no window to find (in the tray, or closed): Windows starts it or wakes it up
            }
            catch (Exception ex) { Log.Write("App could not be brought forward: " + ex.GetType().Name); }
        }

        /// <summary>Discord: its window, or its installed app, also when it only sits in the tray or does not run.</summary>
        public static void BringDiscord()
        {
            try
            {
                IntPtr h = Choose(WindowList.Every(), new[] { "discord", "discordptb", "discordcanary" }, null, false);
                if (h != IntPtr.Zero) { Raise(h); return; }
                Opener.StartApp(DiscordAppId(), null);
            }
            catch (Exception ex) { Log.Write("Discord could not be opened: " + ex.GetType().Name); }
        }

        /// <summary>Windows knows the installed Discord from its notifications; the usual id is the fallback.</summary>
        static string DiscordAppId()
        {
            foreach (var id in AppCatalog.KnownSenders()) if (AppCatalog.IsDiscord(id) && AppCatalog.NameOf(id) != null) return id;
            return "com.squirrel.Discord.Discord";
        }

        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] static extern void SwitchToThisWindow(IntPtr h, bool alt);

        static void Raise(IntPtr h)
        {
            Native.AllowSetForegroundWindow(-1);
            if (IsIconic(h)) ShowWindow(h, 9);        // restore, but do not touch a maximized window
            if (!SetForegroundWindow(h)) SwitchToThisWindow(h, true);
        }
    }
}