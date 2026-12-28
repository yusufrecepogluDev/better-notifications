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
    /// <summary>What an update in progress is about, kept beside the exe until it is over.</summary>
    sealed class UpdatePlan
    {
        public string From = "", To = "", OldHash = "", NewHash = "";
        public bool Good;           // the new version has run well: the backup may go
        public bool Failed;         // the new version was taken back

        public string Text()
        {
            return "From=" + From + "\r\nTo=" + To + "\r\nOldHash=" + OldHash + "\r\nNewHash=" + NewHash + "\r\nGood=" + (Good ? "1" : "0") + "\r\nFailed=" + (Failed ? "1" : "0") + "\r\nEnd=1\r\n";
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
            foreach (var k in new[] { "From", "To", "OldHash", "NewHash", "Good", "Failed", "End" }) if (!v.ContainsKey(k) || v[k].Length == 0) return null;
            return new UpdatePlan { From = v["From"], To = v["To"], OldHash = v["OldHash"], NewHash = v["NewHash"], Good = v["Good"] == "1", Failed = v["Failed"] == "1" };
        }
    }

    enum UpdateFound { None, Trial, Failed, Leftover }

    /// <summary>
    /// Puts a new exe in the place of the running one. Uses nothing else of the app, so the tests build small stand-ins with it.
    ///
    /// Files beside App.exe: App.update-new.exe (the download), App.update-old.exe (the backup), App.update.txt (the plan).
    ///   1. The download is written, forced to the disk and checked.              Power cut: App.exe is untouched, the rest is deleted at the next start.
    ///   2. The plan is written (both hashes), then App.exe is copied as the backup, forced to the disk and compared.          The same.
    ///   3. The backup is started as the guard. The app leaves its normal way only once the guard has answered.                The same.
    ///   4. The guard waits for the app to end, checks both files again and renames the new one over App.exe. That is one
    ///      step of the file system, so at every moment App.exe is either the old or the new version, whole, never missing.
    ///   5. The guard starts App.exe and waits for its signs: "up", and "good" after a minute.
    ///      Power cut: App.exe is the new version, and the plan says that it is on trial, so it starts the guard itself.
    ///   6. Good: noted in the plan, the guard ends, the app deletes the backup and, last, the plan.
    ///      Not good (it ends with an error, or gives no sign): a copy of the backup is renamed over App.exe, again in one step, and started.
    /// It is the old version that watches, not the new one, because the old one is known to work.
    /// The names, the plan and the signs are an agreement between two versions of the app: later ones must keep them.
    ///
    /// What cannot be helped: a new version so broken that it does not get as far as starting the guard, after a power cut in
    /// its first minute. Then App.update-old.exe is still there to be renamed by hand.
    /// </summary>
    sealed class UpdateFiles
    {
        public const string GuardArgument = "--update-guard";
        const string OldEnd = ".update-old.exe";

        public static Action<string> Report = m => { };     // to the log: never a path

        public readonly string Exe, New, Old, PlanFile;
        readonly string name;       // of the lock and the signs: the same for every copy that runs from this file

        // Milliseconds; the tests are less patient
        internal int LeaveMs = 60000, ReplaceMs = 30000, UpMs = 120000, GoodMs = 300000;

        public UpdateFiles(string exe)
        {
            Exe = Path.GetFullPath(exe);
            string stem = Path.Combine(Path.GetDirectoryName(Exe), Path.GetFileNameWithoutExtension(Exe));
            New = stem + ".update-new.exe";
            Old = stem + OldEnd;
            PlanFile = stem + ".update.txt";
            using (var h = SHA256.Create()) name = "BetterNotifications.Update." + Hex(h.ComputeHash(Encoding.UTF8.GetBytes(Exe.ToUpperInvariant()))).Substring(0, 32);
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
        EventWaitHandle Sign(string what, string version) { return new EventWaitHandle(false, EventResetMode.ManualReset, @"Local\" + name + "." + version + "." + what); }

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
        static void Write(string file, byte[] data)
        {
            using (var f = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None))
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
        static bool Replace(string from, string to, int patience)
        {
            const int replaceExisting = 1, writeThrough = 8;
            var took = Stopwatch.StartNew();
            while (true)
            {
                if (MoveFileEx(from, to, replaceExisting | writeThrough)) return true;
                int why = Marshal.GetLastWin32Error();
                if (took.ElapsedMilliseconds >= patience) { Report("Update: a file could not be replaced, error " + why); return false; }
                Thread.Sleep(200);
            }
        }

        static bool Delete(string file)
        {
            try { File.Delete(file); return true; }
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

        internal UpdatePlan ReadPlan()
        {
            try { return File.Exists(PlanFile) ? UpdatePlan.Parse(File.ReadAllText(PlanFile, Encoding.UTF8)) : null; }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        void WritePlan(UpdatePlan p)
        {
            Write(PlanFile + ".tmp", Encoding.UTF8.GetBytes(p.Text()));
            if (!Replace(PlanFile + ".tmp", PlanFile, 2000)) throw new IOException("plan");
        }

        // ------------------------------------------------------------------ the running app: before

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

        /// <summary>The plan, then the backup. The lock is held, and the new file is staged.</summary>
        public void Prepare(Version from, Version to)
        {
            var p = new UpdatePlan { From = from.ToString(3), To = to.ToString(3), OldHash = Hash(Exe), NewHash = Hash(New) };
            WritePlan(p);
            Write(Old, File.ReadAllBytes(Exe));
            if (Hash(Old) != p.OldHash) throw new IOException("backup");
        }

        /// <summary>Starts the backup as the guard and waits until it has this process in sight and the lock open.</summary>
        /// <param name="swap">true: put the new file in place once this process has ended; false: the new version is this one, watch it</param>
        public bool StartGuard(bool swap)
        {
            int me;
            using (var p = Process.GetCurrentProcess()) me = p.Id;
            using (var ready = Sign("ready", me.ToString()))
            {
                Process g = null;
                try
                {
                    g = Process.Start(new ProcessStartInfo(Old, GuardArgument + " " + me + (swap ? " swap" : " watch")) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(Exe) });
                    var took = Stopwatch.StartNew();
                    while (took.ElapsedMilliseconds < 20000 && !g.HasExited) if (ready.WaitOne(100)) return true;
                    if (!g.HasExited) g.Kill();
                    Report("Update: the guard gave no answer.");
                }
                catch (Exception ex) { Report("Update: the guard could not be started: " + ex.GetType().Name); }
                finally { if (g != null) g.Dispose(); }
                return false;
            }
        }

        // ------------------------------------------------------------------ the running app: after

        /// <summary>What an update left behind. Reads a few small files; hashes the exe only if there is a plan.</summary>
        public UpdateFound Look(out UpdatePlan plan)
        {
            plan = ReadPlan();
            if (plan != null)
            {
                if (plan.Good) return UpdateFound.Leftover;
                if (Is(Exe, plan.NewHash)) return UpdateFound.Trial;       // also if it was being taken back when the power went
                return plan.Failed ? UpdateFound.Failed : UpdateFound.Leftover;
            }
            return File.Exists(PlanFile) || File.Exists(PlanFile + ".tmp") || File.Exists(New) || File.Exists(Old) ? UpdateFound.Leftover : UpdateFound.None;
        }

        /// <summary>The new version is running. Without a guard (after a power cut) it starts one first.</summary>
        public void Up(UpdatePlan plan)
        {
            using (var free = Lock())
                if (free != null && Is(Old, plan.OldHash)) StartGuard(false);
            Give("up", plan.To);
        }

        /// <summary>The new version has run well for a minute.</summary>
        public void Good(UpdatePlan plan)
        {
            plan.Good = true;
            try { WritePlan(plan); }
            catch (IOException) { Report("Update: the plan could not be written."); }
            catch (UnauthorizedAccessException) { Report("Update: the plan could not be written."); }
            Give("good", plan.To);
        }

        /// <summary>Deletes what we made. The plan goes last, so that a power cut in between loses nothing.</summary>
        /// <returns>false: not all of it could go yet (the guard is only just ending)</returns>
        public bool Clean()
        {
            using (var mine = Lock()) return mine != null && CleanHeld();
        }

        /// <summary>For who holds the lock.</summary>
        public bool CleanHeld()
        {
            if (!(Delete(New) & Delete(Old) & Delete(PlanFile + ".tmp")) || !Delete(PlanFile)) return false;
            lock (given) { foreach (var e in given) e.Dispose(); given.Clear(); }
            return true;
        }

        // ------------------------------------------------------------------ the guard

        /// <summary>The process of the guard: args are the argument, the process to wait for and what to do.</summary>
        /// <param name="running">whether a copy of the app runs, for a new version that ended at once because of that</param>
        public static int Guard(string self, string[] args, Func<bool> running, Action<UpdateFiles> tune = null)
        {
            int pid;
            if (args.Length != 3 || !int.TryParse(args[1], out pid) || !self.EndsWith(OldEnd, StringComparison.OrdinalIgnoreCase)) return 2;
            var f = new UpdateFiles(self.Substring(0, self.Length - OldEnd.Length) + ".exe");
            if (tune != null) tune(f);
            using (new Mutex(false, @"Global\" + f.name))      // open before the app lets go of it, so nobody gets in between
            using (var app = Find(pid))
            {
                if (app == null) return 2;      // it has ended before we saw it: nothing is touched
                GC.KeepAlive(app.Handle);       // from here on its number cannot come to mean another process
                using (var ready = f.Sign("ready", pid.ToString())) ready.Set();
                var plan = f.ReadPlan();
                if (plan == null) return 2;
                return args[2] == "swap" ? f.Swap(app, plan, running) : f.Watch(app, plan, running);
            }
        }

        static Process Find(int pid) { try { return Process.GetProcessById(pid); } catch (ArgumentException) { return null; } }

        int Swap(Process app, UpdatePlan plan, Func<bool> running)
        {
            if (!app.WaitForExit(LeaveMs)) { Report("Update: the app did not end; nothing was changed."); Delete(New); return 3; }
            // Checked again: both files lay on the disk for a while
            if (!Is(New, plan.NewHash) || !Is(Exe, plan.OldHash) || !Replace(New, Exe, ReplaceMs))
            {
                Report("Update: the new version was not put in place.");
                Delete(New);
                plan.Failed = true;
                try { WritePlan(plan); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                try { using (Start()) return 3; }
                catch (Exception ex) { Report("Update: the app could not be started again: " + ex.GetType().Name); return 3; }
            }
            Process p;
            try { p = Start(); }
            catch (Exception ex) { Report("Update: the new version could not be started: " + ex.GetType().Name); return Back(null, plan); }
            using (p) return Watch(p, plan, running);
        }

        Process Start() { return Process.Start(new ProcessStartInfo(Exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(Exe) }); }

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
                    const int shuttingDown = 0x2000, endedByWindows = 0x40010004;
                    int code = p.ExitCode;
                    // The user left, or Windows ends: nothing is wrong with it. It stays on trial and is watched again when it next starts.
                    if (GetSystemMetrics(shuttingDown) != 0 || code == endedByWindows || code == 0 && (wasUp || running())) return 0;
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
            try
            {
                plan.Failed = true;
                WritePlan(plan);
                Write(New, File.ReadAllBytes(Old));
                if (!Is(New, plan.OldHash) || !Replace(New, Exe, ReplaceMs)) return 4;
                Report("Update: the old version was put back.");
                using (Start()) return 1;
            }
            catch (Exception ex) { Report("Update: the old version could not be put back: " + ex.GetType().Name); return 4; }
        }
    }
}
