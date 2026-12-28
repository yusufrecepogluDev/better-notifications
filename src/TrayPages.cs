namespace BetterNotifications
{
    /// <summary>What the island's clipboard and shelf pages keep, which lives on while the island is closed.</summary>
    partial class TrayApp
    {
        ClipService clips;
        ShelfService shelf;

        /// <summary>Before the island is set up, whose pages show them.</summary>
        void StartPages()
        {
            clips = ClipService.Current = new ClipService(Settings.Dir, OnUi);
            clips.Changed += SettleClips;      // a held file is read later
            ApplyPages();
        }

        void SettleClips()
        {
            if (!clips.Settle(Settings)) return;
            Settings.Save();
            Tell(Note.Settings, Settings.ForWindow());
        }

        void ApplyPages()
        {
            clips.Apply(Settings.PageOn(IslandPanels.Find("clipboard")), Settings.ClipboardKeep, Settings.Island != IslandMode.Off, !Settings.Unread && !Settings.KeepStored);
            SettleClips();
            ApplyWallpaper();
            // Read only once the page is wanted; switched off again it stays, as what is on it does
            if (shelf == null && Settings.PageOn(IslandPanels.Find("shelf"))) shelf = ShelfService.Current = new ShelfService(new FileShelf(Settings.Dir), OnUi);
        }

        void FlushPages() { clips.Flush(); if (shelf != null) shelf.Flush(); if (walls != null) walls.Flush(); }

        void StopPages() { clips.Dispose(); if (shelf != null) shelf.Dispose(); if (walls != null) walls.Dispose(); }
    }
}
