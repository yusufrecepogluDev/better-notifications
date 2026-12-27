using System;

namespace BetterNotifications
{
    /// <summary>The quick page's engine as the app holds it. It lives on while the island is closed only to end "keep awake".</summary>
    partial class TrayApp
    {
        QuickService quick;
        QuickPause quickPause;

        /// <summary>The tray's own pause, as the page shows and switches it.</summary>
        sealed class QuickPause : IQuickApp
        {
            readonly TrayApp app;
            public QuickPause(TrayApp app) { this.app = app; }
            public bool Muted { get { return app.paused; } }
            public DateTime MutedUntil { get { return app.pauseEnd; } }
            public void Mute(bool on) { app.SetPause(on, on ? DateTime.Now.AddHours(1) : DateTime.MaxValue); }
            public event Action Changed;
            public void Tell() { if (Changed != null) Changed(); }
        }

        /// <summary>Before the island is set up, whose page shows it.</summary>
        void StartQuick()
        {
            quickPause = new QuickPause(this);
            quick = QuickService.Current = new QuickService(OnUi, quickPause);
            ApplyQuick();
        }

        void ApplyQuick() { quick.Allow(Settings.Island != IslandMode.Off && Settings.PageOn(IslandPanels.Find("quick"))); }
    }
}
