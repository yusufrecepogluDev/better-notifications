using System.Collections.Generic;

namespace BetterNotifications
{
    /// <summary>The dock as the app holds it. Switched off, there is no window, no hook and no icon of it.</summary>
    partial class TrayApp
    {
        DockService dock;
        DockForm dockForm;

        void ApplyDock()
        {
            if (!Settings.Dock) { StopDock(); return; }
            if (dock == null)
            {
                dock = new DockService(new DockWorld(OnUi), SavePins);
                dockForm = new DockForm(dock);
            }
            dock.Use(Settings.DockPins);
            dockForm.Use(Settings.DockMode, Settings.DockSize, Settings.HideFromCapture);
        }

        void StopDock()
        {
            if (dock == null) return;
            dockForm.Dispose(); dock.Dispose();
            dockForm = null; dock = null;
        }

        /// <summary>Pinned, removed or moved on the dock. The settings window is told, or its next change would undo it.</summary>
        void SavePins(List<DockPin> pins)
        {
            Settings.DockPins = pins;
            saveTimer.Stop(); saveTimer.Start();
            Tell(Note.Settings, Settings.ForWindow());
        }
    }
}
