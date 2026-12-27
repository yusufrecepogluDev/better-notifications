using System;

namespace BetterNotifications
{
    /// <summary>
    /// The notes as the app holds them: read when the page is first switched on, then kept until the app ends, so that
    /// switching never waits for the disk. UI thread only; the store's word from other threads is brought there by "post".
    /// </summary>
    sealed class NoteService : IDisposable
    {
        /// <summary>The one the island's pages show.</summary>
        public static NoteService Current;

        readonly string folder;
        readonly Action<Action> post;
        NoteStore store;
        bool on;

        public NoteService(string folder, Action<Action> post) { this.folder = folder; this.post = post; }

        public NoteStore Store { get { return on ? store : null; } }        // null while switched off
        public event Action Changed;

        public void Switch(bool to)
        {
            if (to == on) return;
            on = to;
            if (to && store == null)
            {
                store = new NoteStore(folder);
                store.Changed += () => post(Tell);
            }
            Tell();
        }

        void Tell() { if (Changed != null) Changed(); }

        /// <summary>For the end of the Windows session.</summary>
        public void Flush() { if (store != null) store.Flush(); }

        public void Dispose()
        {
            on = false;
            if (store != null) store.Dispose();
            store = null;
        }
    }

    partial class TrayApp
    {
        NoteService notes;

        /// <summary>Before the island is set up, whose pages show them.</summary>
        void StartNotes()
        {
            notes = NoteService.Current = new NoteService(Settings.Dir, OnUi);
            ApplyNotes();
        }

        void ApplyNotes() { notes.Switch(Settings.PageOn(IslandPanels.Find("notes"))); }
    }
}
