using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace BetterNotifications
{
    /// <summary>What an update in progress is about, kept in the app's own data folder until it is over.</summary>
    sealed class UpdatePlan
    {
        public string From = "", To = "", OldHash = "", NewHash = "";
        public bool Good;           // the new version has run well: the backup may go
        public bool Failed;         // the new version was taken back
        public int Pid;             // the process the guard is to wait for or to watch, and when it began: a number alone can come to mean another one
        public long Began;

        public string Text()
        {
            return "From=" + From + "\r\nTo=" + To + "\r\nOldHash=" + OldHash + "\r\nNewHash=" + NewHash + "\r\nGood=" + (Good ? "1" : "0") + "\r\nFailed=" + (Failed ? "1" : "0") + "\r\nPid=" + Pid + "\r\nBegan=" + Began + "\r\nEnd=1\r\n";
        }

        /// <returns>null if it is not whole</returns>
        public static UpdatePlan Parse(string text)
        {
            var v = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var raw in (text ?? "").Split('\n'))
            {
                int eq = raw.IndexOf('=');
                if (eq > 0) v[raw.Substring(0, eq)] = raw.Substring(eq + 1).Trim();
            }
            foreach (var k in new[] { "From", "To", "OldHash", "NewHash", "Good", "Failed", "Pid", "Began", "End" }) if (!v.ContainsKey(k) || v[k].Length == 0) return null;
            int pid; long began;
            if (!int.TryParse(v["Pid"], out pid) || !long.TryParse(v["Began"], out began)) return null;
            return new UpdatePlan { Pid = pid, Began = began, From = v["From"], To = v["To"], OldHash = v["OldHash"], NewHash = v["NewHash"], Good = v["Good"] == "1", Failed = v["Failed"] == "1" };
        }
    }

    enum UpdateFound { None, Trial, Failed, Leftover }

    /// <summary>
    /// Puts a new exe in the place of the running one. Uses nothing else of the app, so the tests build small stand-ins with it.
    ///
    /// Files: App.update-new.exe (the download) and App.update-old.exe (the backup) beside App.exe, and the plan, which is kept in
    /// the app's data folder. A folder like Downloads can be written to by others (a web page can drop files there), so what lies
    /// beside the exe is only ever run or used if its SHA-256 is in the plan, and without a plan it is not even looked at.
    ///   1. The plan is written with both hashes, the new one as GitHub gave it.   Power cut: App.exe is untouched, the rest is deleted at the next start.
    ///   2. The download is written, forced to the disk and checked; later the same with the backup.                           The same.
    ///   3. The backup is started as the guard. It answers once it has read and checked everything, and only then the app
    ///      leaves its normal way.                                                                                             The same.
    ///   4. The guard waits for the app to end, checks both files again and renames the new one over App.exe. That is one
    ///      step of the file system, so at every moment App.exe is either the old or the new version, whole, never missing.
    ///   5. The guard starts App.exe and waits for its signs: "up", and "good" after a minute.
    ///      Power cut: App.exe is the new version, and the plan says that it is on trial, so it starts the guard itself.
    ///   6. Good: noted in the plan, the guard ends, the app deletes the backup and, last, the plan.
    ///      Not good (it ends with an error, or gives no sign): a copy of the backup is renamed over App.exe, again in one step, and started.
    /// It is the old version that watches, not the new one, because the old one is known to work.
    ///      If there is no room for the copy, the backup itself is renamed; if nothing can be renamed, the backup is started where it is.
    /// The names, the plan and the signs are an agreement between two versions of the app: later ones must keep them.
    ///
    /// What cannot be helped: a new version so broken that it does not get as far as starting the guard, after a power cut in
    /// its first minute. Then App.update-old.exe is still there to be renamed by hand.
    /// </summary>
    sealed class UpdateFiles
    {
        public const string GuardArgument = "--update-guard";
        public const string BackArgument = "--update-back";       // to the old version: the new one was taken back
        const string OldEnd = ".update-old.exe";

        public static Action<string> Report = m => { };     // to the log: never a path

        public readonly string Exe, New, Old, PlanFile;
        readonly string name;       // of the lock and the signs: the same for every copy that runs from this file

        // Milliseconds; the tests are less patient
        internal int ReplaceMs = 30000, UpMs = 120000, GoodMs = 300000;

        /// <summary>Stand in for a full disk and for a file that is held; the tests set them.</summary>
        internal Func<string, bool> Full, Held;

        /// <summary>The file this process runs from, as Windows has it. (Application.ExecutablePath reads "%41" in a name as "A".)</summary>
        public static string Self { get { using (var p = Process.GetCurrentProcess()) return Long(p.MainModule.FileName); } }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern int GetLongPathName(string path, StringBuilder to, int size);

        /// <summary>Without 8.3 names, so that a file has one name for the lock, the plan and the comparison. It need not be there.</summary>
        static string Long(string path)
        {
            var to = new StringBuilder(32768);
            int n = GetLongPathName(path, to, to.Capacity);
            if (n > 0 && n < to.Capacity) return to.ToString();
            string dir = Path.GetDirectoryName(path);
            return string.IsNullOrEmpty(dir) ? path : Path.Combine(Long(dir), Path.GetFileName(path));
        }

        /// <summary>The app's own file, also for a backup that runs in its place because nothing could be put back.</summary>
        public static string RealExe(string self) { return self.EndsWith(OldEnd, StringComparison.OrdinalIgnoreCase) ? self.Substring(0, self.Length - OldEnd.Length) + ".exe" : self; }

        /// <summary>For the running app.</summary>
        public static UpdateFiles Of(string self, string folder) 
        {
            string exe = RealExe(self);
            return new UpdateFiles(exe, folder) { asBackup = exe != self };
        }
        bool asBackup;       // this process is the backup: it is not to be cleaned up, and what lies in the place of the exe is not on trial

        /// <param name="folder">the app's data folder, for the plan</param>
        public UpdateFiles(string exe, string folder)
        {
            Exe = Long(Path.GetFullPath(exe));
            string stem = Path.Combine(Path.GetDirectoryName(Exe), Path.GetFileNameWithoutExtension(Exe));
            New = stem + ".update-new.exe";
            Old = stem + OldEnd;
            string id;
            using (var h = SHA256.Create()) id = Hex(h.ComputeHash(Encoding.UTF8.GetBytes(Exe.ToUpperInvariant()))).Substring(0, 32);
            name = "BetterNotifications.Update." + id;
            PlanFile = Path.Combine(folder, "update-" + id + ".txt");      // copies in different places have their own
        }

        // ------------------------------------------------------------------ one at a time

        /// <summary>
        /// Whoever holds this may touch the files. It exists as long as somebody has it open, on any thread and also in the
        /// Windows session of another user, and ends with the process. null: somebody else is at it.
        /// </summary>
        public IDisposable Lock()
        {
            try
            {
                bool mine;
                var m = new Mutex(false, @"Global\" + name, out mine);
                if (mine) return m;
                m.Dispose();
            }
            catch (UnauthorizedAccessException) { }     // of another user
            catch (IOException) { }
            catch (WaitHandleCannotBeOpenedException) { }
            return null;
        }

        /// <summary>"up" and "good". Whoever comes first makes it, so neither side can miss it.</summary>
        internal EventWaitHandle Sign(string what, string version) { return new EventWaitHandle(false, EventResetMode.ManualReset, @"Local\" + name + "." + version + "." + what); }

        readonly List<EventWaitHandle> given = new List<EventWaitHandle>();
        void Give(string what, string version)
        {
            try { var e = Sign(what, version); e.Set(); lock (given) given.Add(e); }     // kept open: the guard may look later
            catch (Exception ex) { Report("Update: no sign could be given: " + ex.GetType().Name); }
        }

        // ------------------------------------------------------------------ files

        internal static string Hex(byte[] b) { return BitConverter.ToString(b).Replace("-", "").ToLowerInvariant(); }

        public static string Hash(string file)
        {
            using (var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            using (var h = SHA256.Create()) return Hex(h.ComputeHash(f));
        }

        static bool Is(string file, string hash)
        {
            try { return File.Exists(file) && Hash(file) == hash; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        /// <summary>On the disk when it returns, not only in memory.</summary>
        void Write(string file, byte[] data)
        {
            if (Full != null && Full(file)) throw new IOException("full");
            File.Delete(file);      // not written through a link that somebody may have put there
            using (var f = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                f.Write(data, 0, data.Length);
                f.Flush(true);
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool MoveFileEx(string from, string to, int flags);
        [DllImport("user32.dll")]
        static extern int GetSystemMetrics(int what);

        /// <summary>One rename that takes the place of the other file. Tried again for a while: a virus scanner or an ending process may hold it.</summary>
        bool Replace(string from, string to, int patience)
        {
            const int replaceExisting = 1, writeThrough = 8;
            var took = Stopwatch.StartNew();
            while (true)
            {
                if ((Held == null || !Held(from)) && MoveFileEx(from, to, replaceExisting | writeThrough)) return true;
                int why = Marshal.GetLastWin32Error();
                if (took.ElapsedMilliseconds >= patience) { Report("Update: a file could not be replaced, error " + why); return false; }
                Thread.Sleep(200);
            }
        }

        static bool Delete(string file)
        {
            try { File.Delete(file); return true; }
            catch (DirectoryNotFoundException) { return true; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        /// <summary>Whether a file can be made beside the exe. Administrator rights are never asked for.</summary>
        public bool CanWrite()
        {
            try { Write(New, new byte[1]); return Delete(New); }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        /// <summary>A virus scanner may hold it for a moment, so it is tried for a while.</summary>
        /// <param name="held">it is there and still cannot be read</param>
        UpdatePlan ReadPlan(out bool held)
        {
            var took = Stopwatch.StartNew();
            held = false;
            while (true)
            {
                try { return File.Exists(PlanFile) ? UpdatePlan.Parse(File.ReadAllText(PlanFile, Encoding.UTF8)) : null; }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                if (took.ElapsedMilliseconds > 10000) { held = true; return null; }
                Thread.Sleep(100);
            }
        }

        bool TryWritePlan(UpdatePlan p)
        {
            try { WritePlan(p); return true; }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            Report("Update: the plan could not be written.");
            return false;
        }

        internal void WritePlan(UpdatePlan p)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PlanFile));
            Write(PlanFile + ".tmp", Encoding.UTF8.GetBytes(p.Text()));
            if (!Replace(PlanFile + ".tmp", PlanFile, 2000)) throw new IOException("plan");
        }

        // ------------------------------------------------------------------ the running app: before

        /// <summary>
        /// The first step, before anything is put beside the exe: from here on, what lies there under our names is ours. The lock is held.
        /// </summary>
        /// <param name="sha256">of the new file, as GitHub gave it. It stays the only one that counts, whatever is on the disk later.</param>
        public UpdatePlan Begin(Version from, Version to, string sha256)
        {
            var p = new UpdatePlan { From = from.ToString(3), To = to.ToString(3), OldHash = Hash(Exe), NewHash = sha256 };
            WritePlan(p);
            return p;
        }

        /// <summary>
        /// Writes the download beside the exe and checks what is on the disk: size, SHA-256, and that it is this app in the promised version.
        /// Throws IOException or UnauthorizedAccessException if it cannot be written.
        /// </summary>
        public bool Stage(byte[] data, long size, string sha256, Version version)
        {
            Write(New, data);
            if (Right(New, size, sha256, version)) return true;
            Delete(New);
            return false;
        }

        internal static bool Right(string file, long size, string sha256, Version version)
        {
            try
            {
                if (string.IsNullOrEmpty(sha256) || new FileInfo(file).Length != size || Hash(file) != sha256 || !IsProgram(file)) return false;
                var a = AssemblyName.GetAssemblyName(file);      // read, not loaded: nothing of it runs
                return a.Name == "BetterNotifications" && a.Version.Major == version.Major && a.Version.Minor == version.Minor && a.Version.Build == version.Build;
            }
            catch (BadImageFormatException) { return false; }
            catch (FileLoadException) { return false; }
        }

        /// <summary>A PE file that is a program, not a DLL.</summary>
        static bool IsProgram(string file)
        {
            using (var f = File.OpenRead(file))
            using (var r = new BinaryReader(f))
            {
                if (f.Length < 256 || r.ReadUInt16() != 0x5A4D) return false;
                f.Position = 0x3C;
                uint pe = r.ReadUInt32();
                if (pe > f.Length - 24) return false;
                f.Position = pe;
                if (r.ReadUInt32() != 0x4550) return false;
                f.Position = pe + 22;
                int kind = r.ReadUInt16();
                return (kind & 0x0002) != 0 && (kind & 0x2000) == 0;
            }
        }

        /// <summary>The backup. The lock is held, and the new file has been staged, perhaps hours ago.</summary>
        /// <returns>false: the new file or the exe is not what it was any more</returns>
        public bool Prepare(UpdatePlan p)
        {
            if (!Is(New, p.NewHash) || !Is(Exe, p.OldHash)) return false;
            Write(Old, File.ReadAllBytes(Exe));
            if (!Is(Old, p.OldHash)) throw new IOException("backup");
            return true;
        }

        static void Mark(UpdatePlan p) { using (var me = Process.GetCurrentProcess()) { p.Pid = me.Id; p.Began = me.StartTime.ToFileTimeUtc(); } }

        /// <summary>Starts the backup as the guard and waits until it has checked everything, has this process in sight and the lock open.</summary>
        /// <param name="swap">true: put the new file in place once this process has ended; false: the new version is this one, watch it</param>
        public bool StartGuard(UpdatePlan plan, bool swap)
        {
            Process g = null;
            try
            {
                Mark(plan);
                WritePlan(plan);
                using (var ready = Sign("ready", plan.Pid.ToString()))
                // Held while it is checked and started, so it cannot become another file in between
                using (var held = new FileStream(Old, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var h = SHA256.Create())
                {
                    if (Hex(h.ComputeHash(held)) != plan.OldHash) { Report("Update: the backup is not ours."); return false; }
                    g = Process.Start(new ProcessStartInfo(Old, GuardArgument + " " + plan.Pid + (swap ? " swap" : " watch")) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(Exe) });
                    var took = Stopwatch.StartNew();
                    while (took.ElapsedMilliseconds < 30000 && !g.HasExited) if (ready.WaitOne(100)) return true;
                    if (!g.HasExited) g.Kill();
                    Report("Update: the guard gave no answer.");
                }
            }
            catch (Exception ex) { Report("Update: the guard could not be started: " + ex.GetType().Name); }
            finally { if (g != null) g.Dispose(); }
            return false;
        }

        // ------------------------------------------------------------------ the running app: after

        /// <summary>What an update left behind. Without a plan of ours nothing beside the exe is looked at; the exe is hashed only if there is one.</summary>
        /// <param name="back">started with BackArgument: the plan may not have said so, on a full disk</param>
        public UpdateFound Look(out UpdatePlan plan, bool back = false)
        {
            bool held;
            plan = ReadPlan(out held);
            if (plan == null) return !held && (File.Exists(PlanFile) || File.Exists(PlanFile + ".tmp")) ? UpdateFound.Leftover : UpdateFound.None;
            if (asBackup) return UpdateFound.Failed;
            if (plan.Good) return UpdateFound.Leftover;
            if (Is(Exe, plan.NewHash)) return UpdateFound.Trial;       // also if it was being taken back when the power went
            return plan.Failed || back ? UpdateFound.Failed : UpdateFound.Leftover;
        }

        /// <summary>The new version is running. Without a guard (after a power cut) it starts one first, if the backup is the one of the plan.</summary>
        public void Up(UpdatePlan plan)
        {
            using (var free = Lock())
                if (free != null && Is(Old, plan.OldHash)) StartGuard(plan, false);
            Give("up", plan.To);
        }

        /// <summary>The new version has run well for a minute.</summary>
        public void Good(UpdatePlan plan)
        {
            plan.Good = true;
            TryWritePlan(plan);
            Give("good", plan.To);
        }

        /// <summary>Deletes what we made. The plan goes last, so that a power cut in between loses nothing.</summary>
        /// <returns>false: not all of it could go yet (the guard is only just ending)</returns>
        public bool Clean()
        {
            using (var mine = Lock()) return mine != null && CleanHeld();
        }

        /// <summary>For who holds the lock. Without a plan there is nothing of ours.</summary>
        public bool CleanHeld()
        {
            if (asBackup) return false;
            if (!File.Exists(PlanFile)) return Delete(PlanFile + ".tmp");
            if (!(Delete(New) & Delete(Old) & Delete(PlanFile + ".tmp")) || !Delete(PlanFile)) return false;
            lock (given) { foreach (var e in given) e.Dispose(); given.Clear(); }
            return true;
        }

        // ------------------------------------------------------------------ the guard

        /// <summary>The process of the guard: args are the argument, the process to wait for and what to do.</summary>
        /// <param name="running">whether a copy of the app runs, for a new version that ended at once because of that</param>
        public static int Guard(string self, string folder, string[] args, Func<bool> running, Action<UpdateFiles> tune = null)
        {
            int pid;
            if (args.Length != 3 || !int.TryParse(args[1], out pid) || !self.EndsWith(OldEnd, StringComparison.OrdinalIgnoreCase)) return 2;
            var f = new UpdateFiles(RealExe(self), folder);
            if (tune != null) tune(f);
            using (new Mutex(false, @"Global\" + f.name))      // open before the app lets go of it, so nobody gets in between
            using (var app = Find(pid))
            {
                if (app == null) return 2;      // it has ended before we saw it: nothing is touched
                bool held, swap = args[2] == "swap";
                var plan = f.ReadPlan(out held);
                // Everything is checked before the answer: until then the app stays, and nothing has happened
                if (plan == null || plan.Pid != pid || !f.IsApp(app, plan.Began) || !Is(f.Old, plan.OldHash) || !Is(f.Exe, swap ? plan.OldHash : plan.NewHash) || swap && !Is(f.New, plan.NewHash)) return 2;
                using (var ready = f.Sign("ready", pid.ToString())) ready.Set();
                return swap ? f.Swap(app, plan, running) : f.Watch(app, plan, running);
            }
        }

        static Process Find(int pid) { try { return Process.GetProcessById(pid); } catch (ArgumentException) { return null; } }

        /// <summary>It runs from our exe and is the one of the plan: no other process is ever waited for or ended.</summary>
        bool IsApp(Process p, long began)
        {
            try
            {
                GC.KeepAlive(p.Handle);       // from here on its number cannot come to mean another process
                return p.StartTime.ToFileTimeUtc() == began && string.Equals(Long(p.MainModule.FileName), Exe, StringComparison.OrdinalIgnoreCase);
            }
            catch (InvalidOperationException) { return false; }     // ended
            catch (System.ComponentModel.Win32Exception) { return false; }      // not ours to look into
        }

        static bool Leaving { get { const int shuttingDown = 0x2000; return GetSystemMetrics(shuttingDown) != 0; } }

        int Swap(Process app, UpdatePlan plan, Func<bool> running)
        {
            app.WaitForExit();      // however long it takes: once it has gone, nobody else would start it again
            if (Leaving) return 0;       // Windows ends: nothing is put in place now, the next start cleans up
            // Checked again: both files lay on the disk for a while
            if (!Is(New, plan.NewHash) || !Is(Exe, plan.OldHash) || !Replace(New, Exe, ReplaceMs))
            {
                Report("Update: the new version was not put in place.");
                Delete(New);
                plan.Failed = true;
                TryWritePlan(plan);
                return TryStart(Exe) || TryStart(Old) ? 3 : 4;       // the exe may be gone: then the backup runs where it is
            }
            if (!Is(Exe, plan.NewHash)) return Back(null, plan);        // changed between the look and the rename
            Process p;
            try { p = Start(Exe, ""); }
            catch (Exception ex) { Report("Update: the new version could not be started: " + ex.GetType().Name); return Back(null, plan); }
            using (p) return Watch(p, plan, running);
        }

        bool TryStart(string file)
        {
            try { using (Start(file, BackArgument)) return true; }
            catch (Exception ex) { Report("Update: the app could not be started again: " + ex.GetType().Name); return false; }
        }

        Process Start(string file, string args) { return Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(Exe) }); }

        sealed class Ended : WaitHandle { public Ended(Process p) { SafeWaitHandle = new Microsoft.Win32.SafeHandles.SafeWaitHandle(p.Handle, false); } }

        int Watch(Process p, UpdatePlan plan, Func<bool> running)
        {
            using (var up = Sign("up", plan.To))
            using (var good = Sign("good", plan.To))
            using (var ended = new Ended(p))
            {
                int first = WaitHandle.WaitAny(new WaitHandle[] { good, up, ended }, UpMs);
                bool wasUp = first == 1;
                if (wasUp) first = WaitHandle.WaitAny(new WaitHandle[] { good, ended }, GoodMs) == 0 ? 0 : p.HasExited ? 2 : WaitHandle.WaitTimeout;
                if (first == 0) return 0;
                if (first == 2)
                {
                    const int endedByWindows = 0x40010004;
                    int code = p.ExitCode;
                    // The user left, or Windows ends: nothing is wrong with it. It stays on trial and is watched again when it next starts.
                    if (Leaving || code == endedByWindows || code == 0 && (wasUp || running())) return 0;
                    Report("Update: the new version ended with " + code + ".");
                }
                else Report("Update: the new version gave no sign.");
                return Back(p, plan);
            }
        }

        /// <summary>Takes the new version back: a copy of the old one in its place, in one step.</summary>
        int Back(Process p, UpdatePlan plan)
        {
            try
            {
                if (p != null && !p.HasExited) { p.Kill(); p.WaitForExit(10000); }       // only ever the process that is on trial
            }
            catch (Exception ex) { Report("Update: the new version could not be ended: " + ex.GetType().Name); }
            // Nothing that goes wrong from here on may keep a version that works from starting
            plan.Failed = true;
            TryWritePlan(plan);
            bool back = false;
            try { Write(New, File.ReadAllBytes(Old)); back = Is(New, plan.OldHash) && Replace(New, Exe, ReplaceMs); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            if (!back) { Delete(New); back = Replace(Old, Exe, ReplaceMs); }       // no room for a copy: the backup itself, which this process runs from
            Report(back ? "Update: the old version was put back." : "Update: the old version could not be put back; it is started where it is.");
            return back && TryStart(Exe) || TryStart(Old) ? 1 : 4;
        }
    }
}
