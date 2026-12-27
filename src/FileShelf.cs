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
        public const string FileName = "shelf.json";

        readonly List<ShelfItem> items = new List<ShelfItem>();
        readonly Saver file;
        readonly string path;
        readonly Action<string> log;
        readonly Action<int, Action> later;
        bool loaded, closed, noted;
        int wait = 500;
        public event Action Changed;

        public FileShelf(string folder = null, int delay = 1000, Action<string> log = null, Action<int, Action> later = null)
        {
            if (folder == null) return;
            this.log = log ?? Log.Write;
            this.later = later ?? ClipWatcher.Later;
            path = System.IO.Path.Combine(folder, FileName);
            file = new Saver(FileName, delay, this.log);
            Load(false);
        }

        /// <summary>A file that cannot be read now is tried again later, and nothing is written over it until then.</summary>
        void Load(bool last)
        {
            if (loaded || closed || file == null) return;
            var found = new List<string>();
            try
            {
                if (File.Exists(path))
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
                return;
            }
            loaded = true;
            // The stored ones come first; if it gets too full, what was just dropped is the last to go
            var added = items.ToList();
            items.Clear();
            foreach (var p in found) if (items.Count + added.Count < Limit) Insert(p);
            foreach (var i in added) if (IndexOf(i.Path) < 0) items.Add(i);
            if (added.Count > 0) Save(false);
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
                string full = System.IO.Path.GetFullPath(path);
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

        /// <summary>Adds at the end what is not there yet, until the shelf is full.</summary>
        /// <returns>how many were added</returns>
        public int Add(IEnumerable<string> paths)
        {
            int before = items.Count;
            foreach (var p in paths)
                if (Insert(p)) items[items.Count - 1].Missing = !Exists(items[items.Count - 1].Path);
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
            Save(true);
        }

        void Save(bool now)
        {
            if (file != null && loaded)
            {
                var paths = items.Select(i => i.Path).ToArray();
                string to = path;
                file.Put(() =>
                {
                    if (paths.Length > 0) Saver.WriteWhole(to, Encoding.UTF8.GetBytes(Json.Write(new Dictionary<string, object> { { "paths", paths } })));
                    else if (File.Exists(to)) File.Delete(to);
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
