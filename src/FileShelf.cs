using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace BetterNotifications
{
    sealed class ShelfItem
    {
        public readonly string Path;
        public bool Missing { get; internal set; }
        public bool IsFolder { get; internal set; }      // known once it was looked at
        internal int Stamp;                              // counts up when a newer answer than a running look's is in
        internal bool Opening;                           // a click is being answered; a silent disk takes long
        public string Name { get { return ClipItem.NameOf(Path); } }
        internal ShelfItem(string path) { Path = path; }
    }

    /// <summary>
    /// Files and folders the person dropped on the shelf. Only their paths are kept: the shelf never opens, moves or copies them.
    /// Used from one thread. With a folder it is kept there as plain JSON, else in memory only.
    /// </summary>
    sealed class FileShelf : IDisposable
    {
        public const int Limit = 50;
        public const string FileName = "shelf.json", MarkerName = "shelf.keep";      // the marker: the list as it should be, one path a line

        readonly List<ShelfItem> items = new List<ShelfItem>();
        readonly Saver file;
        readonly string path;
        readonly Action<string> log;
        readonly Action<int, Action> later;
        bool loaded, closed, noted, cleared;
        int wait = 500, unreadable;

        /// <summary>True once the file has failed to be read or written for some time, false again when it works.</summary>
        public bool Broken { get; private set; }
        /// <summary>What is stored has not been read yet: the list may still grow.</summary>
        public bool Loading { get { return file != null && !loaded && !closed; } }
        /// <summary>Broken changed. May come on a background thread.</summary>
        public event Action BrokenChanged;
        internal int Patience { set { if (file != null) file.Limit = value; } }

        void Judge()
        {
            bool broken = file.Stuck || !loaded && unreadable >= file.Limit;
            if (broken == Broken) return;
            Broken = broken;
            var h = BrokenChanged; if (h != null) h();
        }
        public event Action Changed;

        public FileShelf(string folder = null, int delay = 1000, Action<string> log = null, Action<int, Action> later = null)
        {
            if (folder == null) return;
            this.log = log ?? Log.Write;
            this.later = later ?? ClipWatcher.Later;
            path = System.IO.Path.Combine(folder, FileName);
            file = new Saver(FileName, delay, this.log);
            file.Tried = Judge;
            Load(false);
        }

        string In(string name) { return System.IO.Path.Combine(System.IO.Path.GetDirectoryName(path), name); }

        /// <summary>A file that cannot be read now is tried again later, and nothing is written over it until then.</summary>
        void Load(bool last)
        {
            if (loaded || closed || file == null) return;
            var found = new List<string>();
            string marker = In(MarkerName);
            bool unfinished = false;
            try
            {
                if (File.Exists(marker)) { found.AddRange(File.ReadAllLines(marker)); unfinished = true; }      // the file is out of date
                else if (File.Exists(path))
                {
                    var text = File.ReadAllText(path, Encoding.UTF8);
                    var root = Json.Parse(text) as Dictionary<string, object>;
                    object paths = null;
                    if (root != null && root.TryGetValue("paths", out paths) && paths is object[]) found.AddRange(((object[])paths).OfType<string>());
                    else
                    {
                        log("The file shelf could not be understood and was set aside");
                        File.Delete(path + ".bad");
                        File.Move(path, path + ".bad");
                    }
                }
            }
            catch (Exception ex)
            {
                if (!noted) log("The file shelf could not be read: " + ex.GetType().Name);
                noted = true;
                if (!last) later(wait, () => Load(false));
                wait = Math.Min(wait * 2, Saver.MaxWait);
                unreadable++;
                Judge();
                return;
            }
            loaded = true;
            Judge();
            // The stored ones come first; if it gets too full, what was just dropped is the last to go
            var added = items.ToList();
            items.Clear();
            foreach (var p in found) if (items.Count + added.Count < Limit) Insert(p);
            foreach (var i in added) if (IndexOf(i.Path) < 0) items.Add(i);
            if (added.Count > 0 || unfinished) Save(unfinished);
            else if (found.Count > 0 && Changed != null) Changed();
        }

        public IList<ShelfItem> Items { get { return items.AsReadOnly(); } }

        /// <summary>The path in one spelling, or null if it is not a full path.</summary>
        static string Clean(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !System.IO.Path.IsPathRooted(path)) return null;
                if (!(path.StartsWith(@"\\") || path.Length > 2 && path[1] == ':' && (path[2] == '\\' || path[2] == '/'))) return null;      // "\x" and "C:x" depend on where we are
                // "~" is hidden from GetFullPath, which would ask the disk for the long name, on this thread
                if (path.IndexOf('\uE000') >= 0) return null;
                string full = System.IO.Path.GetFullPath(path.Replace('~', '\uE000')).Replace('\uE000', '~');
                return full.Length > System.IO.Path.GetPathRoot(full).Length ? full.TrimEnd('\\') : full;
            }
            catch (Exception) { return null; }
        }

        int IndexOf(string path) { return items.FindIndex(i => string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase)); }

        bool Insert(string path)
        {
            string p = Clean(path);
            if (p == null || items.Count >= Limit || IndexOf(p) >= 0) return false;
            items.Add(new ShelfItem(p));
            return true;
        }

        /// <summary>Adds what is not there yet, until the shelf is full.</summary>
        /// <param name="front">before the others, in the order given; else at the end</param>
        /// <param name="look">whether to ask the disk now which of them are there</param>
        /// <returns>how many were added</returns>
        public int Add(IEnumerable<string> paths, bool front = false, bool look = true)
        {
            int before = items.Count;
            foreach (var p in paths)
                if (Insert(p) && look) items[items.Count - 1].Missing = !Exists(items[items.Count - 1].Path);
            if (front)
            {
                var added = items.GetRange(before, items.Count - before);
                items.RemoveRange(before, added.Count);
                items.InsertRange(0, added);
            }
            if (items.Count > before) Save(false);
            return items.Count - before;
        }

        static bool Exists(string path) { return File.Exists(path) || Directory.Exists(path); }

        /// <summary>Marks what is no longer there. Not done on loading: a network path that is away can take seconds to answer.</summary>
        public void Refresh()
        {
            bool changed = false;
            foreach (var i in items)
            {
                bool missing = !Exists(i.Path);
                changed |= missing != i.Missing;
                i.Missing = missing;
            }
            if (changed && Changed != null) Changed();
        }

        /// <summary>What a look at the disk, made elsewhere, found. Entries that are gone from the shelf meanwhile do not matter.</summary>
        internal void Mark(ShelfItem[] seen, bool[] missing, bool[] folder)
        {
            bool changed = false;
            for (int i = 0; i < seen.Length; i++)
            {
                changed |= seen[i].Missing != missing[i] || seen[i].IsFolder != folder[i];
                seen[i].Missing = missing[i];
                seen[i].IsFolder = folder[i];
            }
            if (changed && Changed != null) Changed();
        }

        /// <summary>Takes off everything that is missing.</summary>
        public int Sweep()
        {
            Refresh();
            int n = items.RemoveAll(i => i.Missing);
            if (n > 0) Save(true);
            return n;
        }

        public void Move(int from, int to)
        {
            if (from < 0 || from >= items.Count) return;
            to = Math.Max(0, Math.Min(items.Count - 1, to));
            if (to == from) return;
            var item = items[from];
            items.RemoveAt(from);
            items.Insert(to, item);
            Save(false);
        }

        public void Remove(ShelfItem item) { if (items.Remove(item)) Save(true); }

        public void Clear()
        {
            items.Clear();
            loaded = true;      // whatever the file holds is to go
            cleared = true;     // and a set aside one with it
            Save(true);
        }

        void Save(bool now)
        {
            if (file != null && loaded)
            {
                var paths = items.Select(i => i.Path).ToArray();
                string to = path, marker = In(MarkerName);
                bool dropBad = cleared;
                file.Put(() =>
                {
                    if (paths.Length == 0 && !Directory.Exists(System.IO.Path.GetDirectoryName(to))) return;
                    var steps = new Saver.Steps();
                    bool written = steps.Try(() =>
                    {
                        if (paths.Length > 0) Saver.WriteWhole(to, Encoding.UTF8.GetBytes(Json.Write(new Dictionary<string, object> { { "paths", paths } })));
                        else { File.Delete(to + ".tmp"); File.Delete(to); }
                    });
                    if (written) steps.Try(() => File.Delete(marker));
                    else steps.Try(() => File.WriteAllLines(marker, paths));
                    if (dropBad) steps.Try(() => File.Delete(to + ".bad"));
                    steps.Done();
                }, now);
            }
            if (Changed != null) Changed();
        }

        /// <returns>false if something is not on disk yet</returns>
        public bool Flush() { return file == null || file.Flush(); }

        public void Dispose()
        {
            if (file == null || closed) return;
            Load(true);
            closed = true;
            file.Dispose();
        }
    }
}
