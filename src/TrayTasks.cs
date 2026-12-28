namespace BetterNotifications
{
    /// <summary>The engines behind the island's pages "tasks" and "time".</summary>
    partial class TrayApp
    {
        ScreenTime screenTime;

        /// <summary>Before the island is set up, whose pages show them. The tasks are only looked at while their page is open.</summary>
        void StartTasks()
        {
            TaskService.Current = new TaskService(OnUi);
            screenTime = ScreenTime.Current = new ScreenTime(Settings.Dir, new WindowsScreen(), OnUi);
            ApplyTasks();
        }

        /// <summary>Counts only while the page is there to show it.</summary>
        void ApplyTasks() { screenTime.Switch(Settings.PageOn(IslandPanels.Find("time")) && Settings.Island != IslandMode.Off); }
    }
}
