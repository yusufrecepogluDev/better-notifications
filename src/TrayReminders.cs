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
            reminders.Due += rings =>
            {
                // "Only in fullscreen" keeps the card off the desktop; the closed island can still say it, silently
                if (Settings.OnlyInGame && !paused && !Settings.IsQuiet(DateTime.Now))
                    island.Flash(new FlashInfo { Kind = "reminder", Glyph = Glyph.Bell, On = true, Ms = 5000, Text = rings[0].Text.Length > 0 ? rings[0].Text : Lang.T("rem.timeup") });
                DeliverReminders();
            };
            badgeTimer.Tick += delegate { DeliverReminders(); };      // held back ones; this timer runs anyway
            ApplyReminders();
        }

        void ApplyReminders() { reminders.Switch(Settings.PageOn(IslandPanels.Find("reminders"))); }

        void DeliverReminders()
        {
            if (!reminders.Waiting) return;
            var gate = ReminderService.Gate(paused, Settings.IsQuiet(DateTime.Now), Settings.OnlyInGame,
                Settings.OnlyInGame && Native.IsFullscreenForeground(), Native.IsExclusiveFullscreen(), overlay.Ringing);
            reminders.Deliver(gate,
                rings => Alert(ReminderService.Card(rings, reminders.Now, TimeZoneInfo.Local), null),
                () => Chime.Play(Settings, Settings.Sound, true));
        }
    }
}
