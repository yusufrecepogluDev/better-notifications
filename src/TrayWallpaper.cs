namespace BetterNotifications
{
    /// <summary>The wallpaper page's engine as the app holds it. Only while another picture is wanted every hour or day does anything run by itself.</summary>
    partial class TrayApp
    {
        WallpaperService walls;

        /// <summary>Before the island is set up, whose page shows it. Not there at all until the page is first switched on.</summary>
        void ApplyWallpaper()
        {
            bool on = Settings.PageOn(IslandPanels.Find("wallpaper"));
            if (walls == null)
            {
                if (!on) return;
                walls = WallpaperService.Current = new WallpaperService(Settings.Dir, OnUi);
            }
            walls.Apply(on, !Settings.Unread);
        }
    }
}
