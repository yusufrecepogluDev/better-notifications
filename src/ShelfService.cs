using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace BetterNotifications
{
    /// <summary>
    /// The shelf as the app holds it. The disk is asked, and files are opened, away from the UI thread: a network folder that
    /// is away can take seconds to answer. Nothing is ever opened but by a click. UI thread only.
    /// </summary>
    sealed class ShelfService : IDisposable
    {
        public static ShelfService Current;

        public readonly FileShelf Shelf;
        readonly Action<Action> post, work;
        readonly Action<string, bool> open;
        public event Action Changed;
        bool looking, again;

        /// <param name="post">runs an action on the UI thread</param>
        /// <param name="work">runs a job away from it</param>
        /// <param name="open">opens a file, or shows it in its folder</param>
        public ShelfService(FileShelf shelf, Action<Action> post, Action<Action> work = null, Action<string, bool> open = null)
        {
            Shelf = shelf; this.post = post;
            // Threads of its own: a network drive that is away must not use up the pool's, which the savers need
            this.work = work ?? (a => new Thread(() => a()) { IsBackground = true }.Start());
            this.open = open ?? OpenPath;
            shelf.Changed += Raise;
            shelf.BrokenChanged += () => post(Raise);
        }

        /// <summary>Remembers the places of what was dropped, the new ones first.</summary>
        /// <returns>how many were new and found room</returns>
        public int Drop(string[] paths)
        {
            int n = Shelf.Add(paths, true, false);
            Look();
            return n;
        }

        /// <summary>Asks the disk which entries are still there: one look at a time, and once more if asked meanwhile.</summary>
        public void Look()
        {
            if (looking) { again = true; return; }
            var items = new ShelfItem[Shelf.Items.Count];
            Shelf.Items.CopyTo(items, 0);
            if (items.Length == 0) return;
            var stamps = Array.ConvertAll(items, i => i.Stamp);
            looking = true;
            work(() =>
            {
                for (int i = 0; i < items.Length; i++)
                {
                    var item = items[i];
                    int stamp = stamps[i];
                    bool folder = Directory.Exists(item.Path), missing = !folder && !File.Exists(item.Path);
                    // Each as soon as it is known; dropped if something newer was learnt about the entry meanwhile
                    post(() => { if (item.Stamp == stamp) Mark(item, missing, folder); });
                }
                post(() =>
                {
                    looking = false;
                    if (!again) return;
                    again = false;
                    Look();
                });
            });
        }

        void Mark(ShelfItem item, bool missing, bool folder) { Shelf.Mark(new[] { item }, new[] { missing }, new[] { folder }); }

        /// <param name="inFolder">show it in its folder instead of opening it</param>
        /// <param name="result">on the UI thread; false: it is not there any more, and the entry says so</param>
        public void Open(ShelfItem item, bool inFolder, Action<bool> result)
        {
            if (item.Opening) return;       // one at a time: more clicks would mean more threads, and the file opened again and again
            item.Opening = true;
            work(() =>
            {
                bool there = Directory.Exists(item.Path) || File.Exists(item.Path);
                if (there) open(item.Path, inFolder);
                post(() =>
                {
                    item.Opening = false;
                    if (!there) { item.Stamp++; Mark(item, true, item.IsFolder); }
                    result(there);
                });
            });
        }

        /// <summary>Opens a file or folder as a double click in the Explorer would, or shows it in its folder.</summary>
        internal static void OpenPath(string path, bool inFolder)
        {
            Native.AllowSetForegroundWindow(-1);       // the click was ours, so the window that comes may take the focus
            var t = new Thread(() =>
            {
                try
                {
                    if (!File.Exists(path) && !Directory.Exists(path)) return;
                    var start = inFolder ? new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"")
                        : new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path) ?? path };
                    using (Process.Start(start)) { }
                }
                catch (Exception ex) { Log.Write("A file could not be opened: " + ex.GetType().Name); }      // the type only: a message names the file
            }) { IsBackground = true };
            t.SetApartmentState(ApartmentState.STA);       // the shell wants that
            t.Start();
        }

        public void Flush() { Shelf.Flush(); }
        public void Dispose() { Shelf.Dispose(); }
        void Raise() { if (Changed != null) Changed(); }
    }
}
