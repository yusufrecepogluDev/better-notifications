using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace BetterNotifications
{
    /// <summary>A file that is written off the caller's thread a moment after the last change, whole or not at all.</summary>
    sealed class LazyFile : IDisposable
    {
        public readonly string FilePath;
        readonly int delay;
        readonly Action<string> log;
        readonly object gate = new object(), writing = new object();
        readonly Timer timer;
        Func<byte[]> pending;
        bool disposed;
        int failures;

        public LazyFile(string path, int delay, Action<string> log)
        {
            FilePath = path; this.delay = delay; this.log = log ?? Log.Write;
            timer = new Timer(_ => Flush());
        }

        /// <param name="content">makes the bytes, on another thread; null means there should be no file</param>
        public void Put(Func<byte[]> content, bool now = false)
        {
            lock (gate)
            {
                if (disposed) return;
                pending = content;
                failures = 0;
                timer.Change(now ? 0 : delay, Timeout.Infinite);
            }
        }

        /// <summary>Writes what is waiting, or returns once a write under way is done.</summary>
        public void Flush()
        {
            lock (writing)
            {
                Func<byte[]> make;
                lock (gate) { make = pending; pending = null; }
                if (make == null) return;
                try
                {
                    var bytes = make();
                    string tmp = FilePath + ".tmp";
                    if (bytes == null) { File.Delete(tmp); File.Delete(FilePath); return; }      // no error when they are not there
                    Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                    File.WriteAllBytes(tmp, bytes);
                    if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null); else File.Move(tmp, FilePath);
                }
                catch (DirectoryNotFoundException) { }      // deleting from a folder that was never made
                catch (Exception ex)
                {
                    log(Path.GetFileName(FilePath) + " could not be saved: " + ex.GetType().Name);
                    // Something else (a virus scanner, say) may hold the file for a moment: what was cleared must not stay there
                    lock (gate)
                        if (pending == null && !disposed && ++failures < 4) { pending = make; timer.Change(Math.Max(delay, 250), Timeout.Infinite); }
                }
            }
        }

        public void Dispose()
        {
            lock (gate) { if (disposed) return; disposed = true; timer.Dispose(); }
            Flush();
        }
    }

    /// <summary>
    /// Keeps a ClipHistory on disk, encrypted for this Windows account. Only made when the person asks for that; without it the history
    /// is in memory only. Dispose writes what is still waiting.
    /// </summary>
    sealed class ClipStore : IDisposable
    {
        public const string FileName = "clipboard.dat";
        const int Version = 1;
        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("BetterNotifications Clipboard 1");

        readonly ClipHistory history;
        readonly LazyFile file;

        sealed class Entry { public ClipData Data; public DateTime Time; public bool Pinned; }

        /// <summary>Loads what the folder holds into the history, then follows its changes.</summary>
        public ClipStore(ClipHistory history, string folder, int delay = 1000, Action<string> log = null)
        {
            this.history = history;
            log = log ?? Log.Write;
            file = new LazyFile(Path.Combine(folder, FileName), delay, log);
            bool hadSome = history.Items.Count > 0;
            try
            {
                if (File.Exists(file.FilePath))
                    foreach (var e in Decode(File.ReadAllBytes(file.FilePath))) history.Restore(e.Data, e.Time, e.Pinned);
            }
            catch (Exception ex) { log("Clipboard history could not be read: " + ex.GetType().Name); }
            history.Changed += Save;
            if (hadSome) Save(false);
        }

        void Save(bool now)
        {
            var copy = history.Items.Select(i => new Entry { Data = i.Data, Time = i.Time, Pinned = i.Pinned }).ToList();
            file.Put(() => copy.Count == 0 ? null : Encode(copy), now);
        }

        public void Flush() { file.Flush(); }

        /// <summary>Stops keeping it and removes the file; the history stays in memory.</summary>
        public void Forget()
        {
            history.Changed -= Save;
            file.Put(() => null);
            file.Dispose();
        }

        public void Dispose() { history.Changed -= Save; file.Dispose(); }

        /// <summary>For when storing is off but an old file may still be there.</summary>
        public static void Delete(string folder)
        {
            using (var f = new LazyFile(Path.Combine(folder, FileName), 0, null)) f.Put(() => null);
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
                    w.Write((byte)e.Data.Kind); w.Write(e.Pinned); w.Write(e.Time.Ticks);
                    if (e.Data.Kind == ClipKind.Text) Write(w, Encoding.UTF8.GetBytes(e.Data.Text));
                    else if (e.Data.Kind == ClipKind.Picture) Write(w, e.Data.Png);
                    else { w.Write(e.Data.Files.Length); foreach (var f in e.Data.Files) w.Write(f); }
                }
                w.Flush();
                return ProtectedData.Protect(m.ToArray(), Entropy, DataProtectionScope.CurrentUser);
            }
        }

        static void Write(BinaryWriter w, byte[] b) { w.Write(b.Length); w.Write(b); }

        static List<Entry> Decode(byte[] sealedBytes)
        {
            var list = new List<Entry>();
            using (var m = new MemoryStream(ProtectedData.Unprotect(sealedBytes, Entropy, DataProtectionScope.CurrentUser)))
            using (var r = new BinaryReader(m, Encoding.UTF8))
            {
                if (r.ReadInt32() != Version) throw new InvalidDataException();
                for (int n = r.ReadInt32(); n > 0; n--)
                {
                    var e = new Entry { Data = new ClipData { Kind = (ClipKind)r.ReadByte() }, Pinned = r.ReadBoolean(), Time = new DateTime(r.ReadInt64(), DateTimeKind.Utc) };
                    if (e.Data.Kind == ClipKind.Text) e.Data.Text = Encoding.UTF8.GetString(r.ReadBytes(r.ReadInt32()));
                    else if (e.Data.Kind == ClipKind.Picture) e.Data.Png = r.ReadBytes(r.ReadInt32());
                    else if (e.Data.Kind == ClipKind.Files)
                    {
                        var files = new List<string>();
                        for (int k = r.ReadInt32(); k > 0; k--) files.Add(r.ReadString());
                        e.Data.Files = files.ToArray();
                    }
                    else throw new InvalidDataException();
                    list.Add(e);
                }
            }
            return list;
        }
    }
}
