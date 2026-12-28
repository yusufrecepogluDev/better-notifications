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
        /// that was in front most recently. For a web app (_crx_), the window whose own AppUserModelID equals <paramref name="aumid"/>
        /// wins, else a title match, else none; for a normal session, web-app windows are skipped. Windows come front to back. Pure.
        /// </summary>
        public static IntPtr Choose(IList<TopWindow> windows, string[] programs, string title, string aumid)
        {
            bool web = IsWebApp(aumid);
            IntPtr first = IntPtr.Zero, byId = IntPtr.Zero, byTitle = IntPtr.Zero;
            foreach (var w in windows)
            {
                if (Array.IndexOf(programs, w.Program) < 0) continue;
                bool titleHit = !string.IsNullOrEmpty(title) && !string.IsNullOrEmpty(w.Title) && w.Title.IndexOf(title, StringComparison.CurrentCultureIgnoreCase) >= 0;
                if (web)
                {
                    if (string.Equals(w.AppId, aumid, StringComparison.OrdinalIgnoreCase))
                    {
                        if (titleHit) return w.Handle;
                        if (byId == IntPtr.Zero) byId = w.Handle;
                    }
                    else if (titleHit && byTitle == IntPtr.Zero) byTitle = w.Handle;
                    continue;
                }
                if (IsWebApp(w.AppId)) continue;
                if (titleHit) return w.Handle;
                if (first == IntPtr.Zero) first = w.Handle;
            }
            return web ? (byId != IntPtr.Zero ? byId : byTitle) : first;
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
                    IntPtr h = Choose(WindowList.Every(), programs, title, aumid);
                    if (h != IntPtr.Zero) { Raise(h); return; }
                }
                Opener.StartApp(aumid, null);       // no window to find (in the tray, or closed): Windows starts it or wakes it up
            }
            catch (Exception ex) { Log.Write("App could not be brought forward: " + ex.GetType().Name); }
        }

        static readonly string[] DiscordIds = { "com.squirrel.Discord.Discord", "com.squirrel.DiscordPTB.DiscordPTB", "com.squirrel.DiscordCanary.DiscordCanary", "com.squirrel.DiscordDevelopment.DiscordDevelopment" };

        /// <summary>Discord: its window, or its installed app, also when it only sits in the tray or does not run.</summary>
        public static void BringDiscord()
        {
            try
            {
                IntPtr h = Choose(WindowList.Every(), new[] { "discord", "discordptb", "discordcanary", "discorddevelopment" }, null, null);
                if (h != IntPtr.Zero) { Raise(h); return; }
                Opener.StartApp(DiscordAppId(), null);
            }
            catch (Exception ex) { Log.Write("Discord could not be opened: " + ex.GetType().Name); }
        }

        /// <summary>Windows knows the installed Discord from its notifications; the usual id is preferred and is the fallback.</summary>
        static string DiscordAppId()
        {
            var known = AppCatalog.KnownSenders();
            foreach (var want in DiscordIds)
                foreach (var id in known)
                    if (id.Equals(want, StringComparison.OrdinalIgnoreCase) && AppCatalog.NameOf(id) != null) return id;
            return DiscordIds[0];
        }

        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr h, int cmd);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] static extern void SwitchToThisWindow(IntPtr h, bool alt);

        [DllImport("user32.dll")] static extern IntPtr GetLastActivePopup(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint what);

        /// <summary>The app window in front; for a dialog of an app, the window it belongs to.</summary>
        internal static IntPtr Front { get { IntPtr h = Native.GetForegroundWindow(); return h == IntPtr.Zero ? h : GetAncestor(h, 3); } }

        internal static void Minimize(IntPtr h) { ShowWindowAsync(h, 6); }

        /// <summary>As the taskbar does it: a window that waits for its dialog cannot be used, so the dialog comes forward with it.</summary>
        internal static void RaiseWithDialog(IntPtr h)
        {
            IntPtr top = GetLastActivePopup(h);
            Raise(!IsIconic(h) && top != IntPtr.Zero && IsWindowVisible(top) ? top : h);
        }

        internal static void Raise(IntPtr h)
        {
            Native.AllowSetForegroundWindow(-1);
            if (IsIconic(h)) ShowWindowAsync(h, 9);        // restore without waiting on the other window, and do not touch a maximized window
            if (!SetForegroundWindow(h)) SwitchToThisWindow(h, true);
        }
    }
}