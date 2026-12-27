using System;
using System.Threading;

namespace BetterNotifications
{
    /// <summary>
    /// The clipboard history as the app holds it: watched while the page and the island are on, stored while the person asked
    /// for that too. Switching the page off forgets everything, in memory and on disk. UI thread only.
    /// </summary>
    sealed class ClipService : IDisposable
    {
        public static ClipService Current;

        readonly string folder;
        readonly Action<Action> post;
        readonly IClipboard clip;
        readonly Action<int, Action> later;
        /// <summary>Runs a job away from the UI thread.</summary>
        public readonly Action<Action> Work;
        bool leftover = true;      // there may be files of ours that are not wanted
        bool watching;             // it should be watching
        bool stuck;                // a stored file could not be removed

        /// <summary>Null while the page is off.</summary>
        public ClipHistory History { get; private set; }
        public ClipWatcher Watcher { get; private set; }
        public ClipStore Store { get; private set; }
        /// <summary>The list, or what there is to say about it, changed.</summary>
        public event Action Changed;

        /// <param name="post">runs an action on the UI thread</param>
        /// <param name="later">for the watcher, see ClipWatcher</param>
        public ClipService(string folder, Action<Action> post, IClipboard clip = null, Action<Action> work = null, Action<int, Action> later = null)
        {
            this.folder = folder; this.post = post; this.clip = clip; this.later = later;
            Work = work ?? (a => ThreadPool.QueueUserWorkItem(delegate { a(); }));
        }

        /// <summary>Should be watched and is not: Windows refused.</summary>
        public bool Blind { get { return watching && Watcher != null && !Watcher.On; } }
        public bool Broken { get { return Store != null && Store.Broken; } }
        public bool Loading { get { return Store != null && Store.Loading; } }

        /// <param name="page">the page is switched on</param>
        /// <param name="keep">and its list is to be stored</param>
        /// <param name="island">there is an island to show it on</param>
        /// <param name="sure">the settings were really read: without that, only what the person switched off here is erased</param>
        public void Apply(bool page, bool keep, bool island, bool sure = true)
        {
            bool changed = page != (History != null);
            if (!page)
            {
                watching = false;
                if (Watcher != null) Watcher.Dispose();
                Watcher = null;
                if (History != null) sure = true;       // it was on: this is the person switching it off
                Unstore(sure);
                if (History != null) TextRun.Forget();
                History = null;
            }
            else
            {
                if (History == null)
                {
                    History = new ClipHistory();
                    History.Changed += removed => Raise();
                    Watcher = new ClipWatcher(History, clip, later);
                }
                if (!keep) Unstore(sure);
                else if (Store == null)
                {
                    leftover = true;
                    stuck = false;
                    Store = new ClipStore(History, folder);
                    Store.BrokenChanged += () => post(Raise);
                    changed = true;
                }
                watching = island;
                Watcher.On = island;
            }
            bool earlier = page && !keep && !sure && leftover && !ClipStore.Gone(folder);
            if (earlier != Earlier) { Earlier = earlier; changed = true; }
            if (changed) Raise();
        }

        /// <summary>Nothing of ours stays on disk. Also at a start with storing off: an earlier removal may not have got through.</summary>
        void Unstore(bool sure)
        {
            if (Store != null) stuck = !Store.Forget();      // if a file is held, the engine goes on trying
            else if (leftover && sure) stuck = !ClipStore.Delete(folder);
            else return;
            Store = null;
            leftover = false;
        }

        /// <summary>The saved history is to go and is still there.</summary>
        public bool NotDeleted { get { return stuck && Store == null; } }
        public void LookAgain() { if (stuck && ClipStore.Gone(folder)) stuck = false; }

        /// <summary>Puts an entry back on the clipboard; then it is the newest one.</summary>
        /// <param name="result">once, on this thread; not at all if another copy or switching off came first</param>
        public void Copy(ClipItem item, Action<bool> result)
        {
            var history = History;
            if (Watcher == null) { result(false); return; }
            Watcher.Put(item, ok =>
            {
                if (ok && history.Items.Contains(item)) history.Add(item.Data);
                result(ok);
            });
        }

        /// <summary>For the settings window: what to say about something stored that the switches do not ask for, or null.</summary>
        public static string Line(Settings s, string folder)
        {
            if (s.Unread || s.PageOn(IslandPanels.Find("clipboard")) && s.ClipboardKeep) return null;
            try { if (ClipStore.Gone(folder)) return null; }
            catch (Exception) { return null; }
            return s.KeepStored ? "island.clipboard.earlier" : "island.clipboard.notdeleted";
        }

        /// <summary>A list from before the settings file was damaged is still stored, and the page is on without keeping.</summary>
        public bool Earlier { get; private set; }

        /// <summary>Once the old list has been read it is an ordinary one again.</summary>
        /// <returns>the settings changed</returns>
        public bool Settle(Settings s)
        {
            if (!s.KeepStored || Store == null || Store.Loading) return false;
            s.KeepStored = false;
            return true;
        }

        public void Flush() { if (Store != null) Store.Flush(); }

        public void Dispose()
        {
            watching = false;
            if (Watcher != null) Watcher.Dispose();
            if (Store != null) Store.Dispose();
        }

        void Raise() { if (Changed != null) Changed(); }
    }
}
