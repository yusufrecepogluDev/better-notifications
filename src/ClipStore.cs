using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace BetterNotifications
{
    /// <summary>
    /// Runs a writing job off the caller's thread a moment after it is given. A job that fails is kept and tried again, at growing
    /// intervals, for as long as this lives, and once more on Dispose. A newer job takes the place of a waiting one.
    /// </summary>
    sealed class Saver : IDisposable
    {
        internal const int FirstWait = 250, MaxWait = 30000;

        readonly int delay;
        readonly Action<string> log;
        readonly string name;
        readonly object gate = new object(), writing = new object();
        readonly Timer timer;
        Action pending;
        int wait;                       // 0 unless the last try failed
        bool disposed;
        public bool Failed { get; private set; }

        /// <summary>This many failures in a row, some fifteen seconds of them, is no passing hiccup.</summary>
        internal const int Patience = 6;
        internal int Limit = Patience, Failures;
        public bool Stuck { get { return Failures >= Limit; } }
        /// <summary>After every job, on whichever thread ran it.</summary>
        public Action Tried;

        public Saver(string name, int delay, Action<string> log)
        {
            this.name = name; this.delay = delay; this.log = log ?? Log.Write;
            timer = new Timer(_ => Flush());
        }

        public void Put(Action job, bool now = false)
        {
            lock (gate)
            {
                if (disposed) return;
                pending = job;
                timer.Change(now ? 0 : delay, Timeout.Infinite);
            }
        }

        /// <summary>Does what is waiting, or returns once a job under way is done.</summary>
        /// <returns>false if the last job did not get through</returns>
        public bool Flush()
        {
            lock (writing)
            {
                Action job;
                lock (gate) { job = pending; pending = null; }
                if (job == null) return !Failed;
                try { job(); Failed = false; wait = 0; Failures = 0; }
                catch (Exception ex)
                {
                    Failed = true;
                    Failures++;
                    if (wait == 0) log(name + " could not be saved: " + ex.GetType().Name);      // once, not at every try
                    lock (gate)
                        if (!disposed)
                        {
                            wait = wait == 0 ? FirstWait : Math.Min(wait * 2, MaxWait);
                            if (pending == null) pending = job;
                            timer.Change(wait, Timeout.Infinite);
                        }
                }
                if (Tried != null) Tried();
                return !Failed;
            }
        }

        /// <summary>Drops what is waiting, after any job under way.</summary>
        public void Cancel()
        {
            lock (writing)
                lock (gate)
                {
                    if (disposed) return;
                    disposed = true; pending = null; timer.Dispose();
                }
        }

        public void Dispose() { Flush(); Cancel(); }

        /// <summary>Writes a file whole or not at all.</summary>
        public static void WriteWhole(string path, byte[] bytes)
        {
            string tmp = path + ".tmp";
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(tmp, bytes);
            if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
        }

        /// <summary>Several steps that must not stop each other; the first failure is thrown at the end.</summary>
        public sealed class Steps
        {
            Exception first;
            public bool Try(Action step)
            {
                try { step(); return true; }
                catch (Exception ex) { if (first == null) first = ex; return false; }
            }
            public void Done() { if (first != null) ExceptionDispatchInfo.Capture(first).Throw(); }
        }
    }

    /// <summary>
    /// Keeps a ClipHistory on disk, encrypted for this Windows account: a small index, and each picture in a file of its own.
    /// Only made when the person asks for that; without it the history is in memory only. Used on the history's thread.
    /// What was removed does not come back: when the index cannot be rewritten, a marker file lists what the next start may load.
    /// </summary>
    sealed class ClipStore : IDisposable
    {
        public const string FileName = "clipboard.dat", MarkerName = "clipboard.keep";
        const string Pinned = "pinned";      // a line of the marker: whatever is pinned may stay too
        const string Bad = "bad";            // another: a set aside file is to go as well
        const int BadDays = 7;
        const int Version = 2;
        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("BetterNotifications Clipboard 1");
        static readonly Dictionary<string, Saver> erasing = new Dictionary<string, Saver>(StringComparer.OrdinalIgnoreCase);

        readonly ClipHistory history;
        readonly string folder;
        readonly Saver saver;
        readonly Action<string> log;
        readonly Action<int, Action> later;
        bool loaded, closed, cleared, clearedUnread, clearedPinned, forgotten, noted;
        int wait = 500, unreadable;

        /// <summary>True once the file has failed to be read or written for some time, false again when it works.</summary>
        public bool Broken { get; private set; }
        /// <summary>What is stored has not been read yet: the list may still grow.</summary>
        public bool Loading { get { return !loaded && !closed; } }
        /// <summary>Broken changed. May come on a background thread.</summary>
        public event Action BrokenChanged;
        internal int Patience { set { saver.Limit = value; } }

        void Judge()
        {
            bool broken = saver.Stuck || !loaded && unreadable >= saver.Limit;
            if (broken == Broken) return;
            Broken = broken;
            var h = BrokenChanged; if (h != null) h();
        }

        sealed class Entry { public ClipData Data; public DateTime Time; public bool Pinned; public Guid Id; }

        /// <summary>Loads what the folder holds into the history, then follows its changes. A file that cannot be read now is tried again later.</summary>
        /// <param name="later">runs an action after so many milliseconds, on this thread</param>
        public ClipStore(ClipHistory history, string folder, int delay = 1000, Action<string> log = null, Action<int, Action> later = null)
        {
            this.history = history;
            this.folder = Path.GetFullPath(folder);
            this.log = log ?? Log.Write;
            this.later = later ?? ClipWatcher.Later;
            saver = new Saver(FileName, delay, this.log);
            saver.Tried = Judge;
            // A deletion still being tried would take the new files with it; its marker, or this, says what it was about
            Saver old;
            lock (erasing) { if (erasing.TryGetValue(this.folder, out old)) erasing.Remove(this.folder); }
            if (old != null) { old.Cancel(); forgotten = old.Failed; }
            history.Changed += Save;
            history.Cleared += OnCleared;
            Load(false);
        }

        string In(string name) { return Path.Combine(folder, name); }
        static string PictureName(Guid id) { return "clip-" + id.ToString("N") + ".pic"; }

        /// <returns>the lines of the marker, or null if there is none</returns>
        HashSet<string> Marker()
        {
            if (forgotten) return new HashSet<string>();
            return File.Exists(In(MarkerName)) ? new HashSet<string>(File.ReadAllLines(In(MarkerName))) : null;
        }

        void Load(bool last)
        {
            if (loaded || closed) return;
            var found = new List<Entry>();
            try
            {
                var keep = Marker();
                if (File.Exists(In(FileName)))
                {
                    var sealedBytes = File.ReadAllBytes(In(FileName));
                    try { found = Decode(sealedBytes); }
                    catch (Exception ex)
                    {
                        // Not ours to destroy: moved out of the way as it is. If even that fails, this is tried again.
                        log("Clipboard history could not be understood and was set aside: " + ex.GetType().Name);
                        SetAside();
                    }
                }
                if (keep != null && (keep.Count == 0 || keep.Contains(Bad))) cleared = true;      // a removal of everything, the old bad file too
                if (keep != null) found.RemoveAll(e => !keep.Contains(e.Id.ToString("N")) && !(e.Pinned && keep.Contains(Pinned)));
                if (clearedUnread) found.RemoveAll(e => clearedPinned || !e.Pinned);
                foreach (var e in found.Where(e => e.Data.Kind == ClipKind.Picture))
                {
                    string path = In(PictureName(e.Id));
                    if (!File.Exists(path)) continue;
                    var bytes = File.ReadAllBytes(path);      // held by another program: the whole load waits, so that it is not swept away
                    try { e.Data.Png = ProtectedData.Unprotect(bytes, Entropy, DataProtectionScope.CurrentUser); }
                    catch (CryptographicException ex) { log("A stored picture is damaged: " + ex.GetType().Name); }
                }
            }
            catch (Exception ex)
            {
                if (!noted) log("Clipboard history could not be read: " + ex.GetType().Name);
                noted = true;
                if (!last) later(wait, () => Load(false));
                wait = Math.Min(wait * 2, Saver.MaxWait);
                unreadable++;
                Judge();
                return;
            }
            loaded = true;
            Judge();
            foreach (var e in found) history.Restore(e.Data, e.Time, e.Pinned, e.Id);      // a picture without its file is left out here
            history.Restored();      // which saves: that also sweeps away files nothing refers to
        }

        /// <summary>
        /// The index and its pictures are renamed, so that they are not swept away. They are kept for a week, or until the next
        /// Clear or Forget. The index goes last: if something is held, all of this is simply done again.
        /// </summary>
        void SetAside()
        {
            string bad = In(FileName + ".bad");
            if (File.Exists(bad))
            {
                foreach (var f in Directory.GetFiles(folder, "clip-*.pic.bad")) File.Delete(f);
                File.Delete(bad);
            }
            foreach (var f in Directory.GetFiles(folder, "clip-*.pic").Where(f => f.EndsWith(".pic"))) File.Move(f, f + ".bad");
            File.Move(In(FileName), bad);
            try { File.SetLastWriteTimeUtc(bad, DateTime.UtcNow); }      // the week counts from now
            catch (Exception ex) { log("Clipboard history: " + ex.GetType().Name); }
        }

        void OnCleared()
        {
            cleared = true;
            if (loaded) return;
            // The old file cannot be read yet, so it is noted what of it is to stay: its pinned entries, unless they were cleared too
            clearedUnread = true;
            clearedPinned |= history.ClearedPinned;
            var lines = history.Items.Select(i => i.Id.ToString("N")).Concat(clearedPinned ? new[] { Bad } : new[] { Pinned, Bad }).ToArray();
            string marker = In(MarkerName);
            saver.Put(() =>
            {
                if (File.Exists(marker) && new FileInfo(marker).Length == 0) return;      // nothing at all may stay already
                Directory.CreateDirectory(Path.GetDirectoryName(marker));
                File.WriteAllLines(marker, lines);
            }, true);
        }

        void Save(bool now)
        {
            if (!loaded) return;      // never over what has not been read
            var copy = history.Items.Select(i => new Entry { Data = i.Data, Time = i.Time, Pinned = i.Pinned, Id = i.Id }).ToList();
            bool dropBad = cleared;
            saver.Put(() => Sync(copy, dropBad), now);
        }

        void Sync(List<Entry> entries, bool dropBad)
        {
            if (entries.Count == 0 && !Directory.Exists(folder)) return;
            Directory.CreateDirectory(folder);      // the first write: the sweep below looks into it
            var steps = new Saver.Steps();
            var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in entries.Where(e => e.Data.Kind == ClipKind.Picture))
            {
                string path = In(PictureName(e.Id));
                wanted.Add(path);
                if (!File.Exists(path)) steps.Try(() => Saver.WriteWhole(path, ProtectedData.Protect(e.Data.Png, Entropy, DataProtectionScope.CurrentUser)));
            }
            // What was removed goes first, whether or not the index can be written
            string bad = In(FileName + ".bad");
            bool keepBad = !dropBad && File.Exists(bad) && File.GetLastWriteTimeUtc(bad) > DateTime.UtcNow.AddDays(-BadDays);
            bool badGone = keepBad || steps.Try(() => File.Delete(bad));
            steps.Try(() =>
            {
                foreach (var f in Directory.GetFiles(folder, "clip-*.pic*").Where(f => !wanted.Contains(f) && !(keepBad && f.EndsWith(".bad"))))
                    badGone &= steps.Try(() => File.Delete(f)) || !f.EndsWith(".bad");
            });
            bool written = steps.Try(() =>
            {
                if (entries.Count > 0) Saver.WriteWhole(In(FileName), Encode(entries));
                else { File.Delete(In(FileName + ".tmp")); File.Delete(In(FileName)); }
            });
            // The marker stays as long as the next start would have something to finish
            if (written && (badGone || !dropBad)) steps.Try(() => File.Delete(In(MarkerName)));
            else steps.Try(() => File.WriteAllLines(In(MarkerName), entries.Select(e => e.Id.ToString("N")).Concat(dropBad ? new[] { Bad } : new string[0]).ToArray()));
            steps.Done();
        }

        /// <returns>false if something is not on disk yet; it is being tried again</returns>
        public bool Flush() { return saver.Flush(); }

        /// <summary>Stops keeping it and removes the files; the history stays in memory. See Delete for the result.</summary>
        public bool Forget()
        {
            Detach();
            saver.Cancel();
            return Delete(folder, log);
        }

        void Detach()
        {
            closed = true;
            history.Changed -= Save;
            history.Cleared -= OnCleared;
        }

        /// <summary>Writes what is still waiting.</summary>
        public void Dispose()
        {
            if (closed) return;
            Load(true);
            Detach();
            saver.Dispose();
        }

        /// <summary>
        /// Removes everything stored in the folder. Also for a start with storing off: an earlier removal may not have got through.
        /// If a file is held by another program, this keeps trying while the app runs, and a marker stops it from ever being loaded.
        /// </summary>
        /// <returns>true if it is all gone now; else see Gone, or call again</returns>
        public static bool Delete(string folder, Action<string> log = null)
        {
            folder = Path.GetFullPath(folder);
            Saver s;
            lock (erasing) { if (!erasing.TryGetValue(folder, out s)) erasing[folder] = s = new Saver(FileName, 0, log); }
            s.Put(() => Erase(folder), true);
            return s.Flush();
        }

        static List<string> Stored(string folder)
        {
            if (!Directory.Exists(folder)) return new List<string>();
            return Directory.GetFiles(folder, "clip-*.pic*").Concat(new[] { FileName, FileName + ".tmp", FileName + ".bad" }.Select(n => Path.Combine(folder, n)).Where(File.Exists)).ToList();
        }

        public static bool Gone(string folder) { return Stored(folder).Count == 0; }

        static void Erase(string folder)
        {
            if (!Directory.Exists(folder)) return;
            string marker = Path.Combine(folder, MarkerName);
            var files = Stored(folder);
            var steps = new Saver.Steps();
            if (files.Count > 0) steps.Try(() => File.WriteAllBytes(marker, new byte[0]));      // empty: nothing may be loaded
            bool all = true;
            foreach (var f in files) all &= steps.Try(() => File.Delete(f));
            if (all) steps.Try(() => File.Delete(marker));
            steps.Done();
        }

        static byte[] Encode(List<Entry> entries)
        {
            using (var m = new MemoryStream())
            using (var w = new BinaryWriter(m, Encoding.UTF8))
            {
                w.Write(Version);
                w.Write(entries.Count);
                foreach (var e in entries)
                {
                    w.Write((byte)e.Data.Kind); w.Write(e.Pinned); w.Write(e.Time.Ticks); w.Write(e.Id.ToByteArray());
                    if (e.Data.Kind == ClipKind.Text) { var b = Encoding.UTF8.GetBytes(e.Data.Text); w.Write(b.Length); w.Write(b); }
                    else if (e.Data.Kind == ClipKind.Files) { w.Write(e.Data.Files.Length); foreach (var f in e.Data.Files) w.Write(f); }
                }
                w.Flush();
                return ProtectedData.Protect(m.ToArray(), Entropy, DataProtectionScope.CurrentUser);
            }
        }

        static List<Entry> Decode(byte[] sealedBytes)
        {
            var list = new List<Entry>();
            using (var m = new MemoryStream(ProtectedData.Unprotect(sealedBytes, Entropy, DataProtectionScope.CurrentUser)))
            using (var r = new BinaryReader(m, Encoding.UTF8))
            {
                if (r.ReadInt32() != Version) throw new InvalidDataException();
                for (int n = r.ReadInt32(); n > 0; n--)
                {
                    var e = new Entry { Data = new ClipData { Kind = (ClipKind)r.ReadByte() }, Pinned = r.ReadBoolean(), Time = new DateTime(r.ReadInt64(), DateTimeKind.Utc), Id = new Guid(r.ReadBytes(16)) };
                    if (e.Data.Kind == ClipKind.Text) e.Data.Text = Encoding.UTF8.GetString(r.ReadBytes(r.ReadInt32()));
                    else if (e.Data.Kind == ClipKind.Files)
                    {
                        var files = new List<string>();
                        for (int k = r.ReadInt32(); k > 0; k--) files.Add(r.ReadString());
                        e.Data.Files = files.ToArray();
                    }
                    else if (e.Data.Kind != ClipKind.Picture) throw new InvalidDataException();
                    list.Add(e);
                }
            }
            return list;
        }
    }
}
