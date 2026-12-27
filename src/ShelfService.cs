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

        /// <param name="post">runs an action on the UI thread</param>
        /// <param name="work">runs a job away from it</param>
        /// <param name="open">opens a file, or shows it in its folder</param>
        public ShelfService(FileShelf shelf, Action<Action> post, Action<Action> work = null, Action<string, bool> open = null)
        {
            Shelf = shelf; this.post = post;
            this.work = work ?? (a => ThreadPool.QueueUserWorkItem(delegate { a(); }));
            this.open = open ?? Open_;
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

        /// <summary>Asks the disk which entries are still there.</summary>
        public void Look()
        {
            var items = new ShelfItem[Shelf.Items.Count];
            Shelf.Items.CopyTo(items, 0);
            if (items.Length == 0) return;
            work(() =>
            {
                var missing = new bool[items.Length];
                var folder = new bool[items.Length];
                for (int i = 0; i < items.Length; i++)
                {
                    folder[i] = Directory.Exists(items[i].Path);
                    missing[i] = !folder[i] && !File.Exists(items[i].Path);
                }
                post(() => Shelf.Mark(items, missing, folder));
            });
        }

        /// <param name="inFolder">show it in its folder instead of opening it</param>
        public void Open(string path, bool inFolder) { open(path, inFolder); }

        static void Open_(string path, bool inFolder)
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
                catch (Exception ex) { Log.Write("A file from the shelf could not be opened: " + ex.GetType().Name); }      // the type only: a message names the file
            }) { IsBackground = true };
            t.SetApartmentState(ApartmentState.STA);       // the shell wants that
            t.Start();
        }

        public void Flush() { Shelf.Flush(); }
        public void Dispose() { Shelf.Dispose(); }
        void Raise() { if (Changed != null) Changed(); }
    }
}
