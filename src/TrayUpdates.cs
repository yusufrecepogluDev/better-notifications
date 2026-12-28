using System;
using System.Linq;
using System.Windows.Forms;

namespace BetterNotifications
{
    /// <summary>New versions of the app: when a notice or a restart is all right, the notice itself and the lines in the menu.</summary>
    partial class TrayApp
    {
        Updates updates;
        string updateNews = "";      // what the settings window was told last

        void StartUpdates()
        {
            updates = new Updates(new UpdateFiles(UpdateFiles.Self, Settings.Dir), Settings.Dir, typeof(TrayApp).Assembly.GetName().Version, OnUi) { Mode = Settings.Updates };
            UpdateFiles.Report = Log.Write;
            updates.MayTell = () => !paused && !Settings.IsQuiet(DateTime.Now) && !overlay.Up && !SessionLock.Now() && !Native.IsFullscreenForeground();
            updates.MayRestart = MayRestart;
            updates.Tell += TellUpdate;
            updates.Changed += TellUpdates;
            updates.Trouble += () => { if (!Native.IsFullscreenForeground()) OpenSettings("updates"); };
            updates.Leave += ExitThread;
            badgeTimer.Tick += delegate { updates.Tick(); };      // this timer runs anyway
            updates.Begin(Array.IndexOf(Environment.GetCommandLineArgs(), UpdateFiles.BackArgument) > 0);
        }

        bool MayRestart(bool byHand)
        {
            if (Native.IsFullscreenForeground() || overlay.Ringing) return false;
            if (byHand) return true;
            return !overlay.Up && !island.Expanded && (ui == null || ui.HasExited) && Native.IdleFor() >= UpdateIdle && !Loses(paused, Settings, reminders, quick, clips);
        }

        static readonly TimeSpan UpdateIdle = TimeSpan.FromMinutes(5);

        /// <summary>
        /// Whether the user would miss something after a restart they did not ask for: their pause, "keep awake", a running timer,
        /// a reminder that is about to ring, or a clipboard list that is not kept. (The list of recent notifications is lost
        /// too, but it is hardly ever empty: that is said in the settings.)
        /// </summary>
        internal static bool Loses(bool paused, Settings s, ReminderService reminders, QuickService quick, ClipService clips)
        {
            return paused || quick != null && quick.AwakeMinutes != 0 || RingsSoon(reminders)
                || clips != null && clips.History != null && clips.History.Items.Count > 0 && s.PageOn(IslandPanels.Find("clipboard")) && !s.ClipboardKeep;
        }

        /// <summary>A reminder within ten minutes, one that waits to be shown, or any running timer.</summary>
        internal static bool RingsSoon(ReminderService s)
        {
            if (s.Waiting) return true;
            var e = s.Engine;
            if (e == null) return false;
            var soon = TimeSpan.FromMinutes(10);
            return e.All.Any(r => !r.Done && r.Due > s.Now && r.Due - s.Now <= soon) || e.Timers.Any(t => !t.Paused);
        }

        /// <summary>A card like any other, without the effect at the edge. A click on it opens the settings where the buttons are.</summary>
        void TellUpdate(bool isNew, string version)
        {
            string line = Lang.T(isNew ? "upd.found" : "upd.failed", version);
            Alert(new Toast { AppName = "Better Notifications", Title = "Better Notifications", Own = line, OwnAlone = line, Alert = AlertLevel.CardOnly, Page = "updates" }, null);
        }

        void TellUpdates()
        {
            string s = updates.View.Text();
            if (s == updateNews && uiLink != IntPtr.Zero) return;
            updateNews = s;
            Tell(Note.Updates, s);
        }

        /// <summary>From the settings window or the menu.</summary>
        void DoUpdate(string what)
        {
            switch (what)
            {
                case "look": updates.Look(true); break;
                case "install": updates.Install(true); break;
                case "skip": updates.Skip(); break;
                case "page": var r = updates.Offer; if (r != null) Open(r.Page); break;
            }
        }

        void AddUpdateMenu(ToolStripItemCollection m)
        {
            var v = updates == null ? null : updates.View;
            if (v == null || !v.Offer) return;
            var p = new ToolStripMenuItem(Lang.T("upd.found", updates.Offer.Version));
            var list = (ToolStripDropDownMenu)p.DropDown;
            list.Renderer = tray.ContextMenuStrip.Renderer;
            list.ShowImageMargin = false;
            if (v.CanInstall) p.DropDownItems.Add(new ToolStripMenuItem(Lang.T("upd.install"), null, delegate { DoUpdate("install"); }) { Enabled = !v.Working });
            p.DropDownItems.Add(Lang.T("upd.page"), null, delegate { DoUpdate("page"); });
            p.DropDownItems.Add(new ToolStripMenuItem(Lang.T("upd.skip"), null, delegate { DoUpdate("skip"); }) { Enabled = !v.Working });
            foreach (ToolStripItem i in p.DropDownItems) i.ForeColor = tray.ContextMenuStrip.ForeColor;
            m.Add(p);
        }
    }
}
