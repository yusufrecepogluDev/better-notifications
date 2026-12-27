using System;
using System.Collections.Generic;

namespace BetterNotifications
{
    /// <summary>Reminders that fall due: the card and the sound, by the same rules as a notification.</summary>
    partial class TrayApp
    {
        ReminderService reminders;

        /// <summary>Before the island is set up, whose page shows them.</summary>
        void StartReminders()
        {
            reminders = ReminderService.Current = new ReminderService(Settings.Dir, () => new SystemAlarm(), OnUi);
            reminders.Due += rings => DeliverReminders();
            badgeTimer.Tick += delegate { DeliverReminders(); };      // held back ones; this timer runs anyway
            Microsoft.Win32.SystemEvents.SessionSwitch += OnLock;
            ApplyReminders();
        }

        void OnLock(object sender, Microsoft.Win32.SessionSwitchEventArgs e) { OnUi(() => reminders.Session(e.Reason)); }

        void StopReminders()
        {
            Microsoft.Win32.SystemEvents.SessionSwitch -= OnLock;
            reminders.Dispose();
        }

        void ApplyReminders() { reminders.Switch(Settings.PageOn(IslandPanels.Find("reminders"))); }

        void DeliverReminders()
        {
            if (!reminders.Waiting) return;
            var gate = ReminderService.Gate(paused, Settings.IsQuiet(DateTime.Now), reminders.Locked, Native.IsExclusiveFullscreen(), overlay.Ringing);
            reminders.Deliver(gate, rings =>
            {
                var t = ReminderService.Card(rings, reminders.Now, TimeZoneInfo.Local);
                Alert(t, null);
                return overlay.Up && overlay.Current == t;       // a card that could not be drawn is not "shown"
            },
            () => Chime.Play(Settings, Settings.Sound, true));
        }
    }
}
