using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace BetterNotifications
{
    /// <summary>Updates, with a made-up web, temp folders and small stand-ins for the app. No real app is started or replaced.</summary>
    static partial class Tests
    {
        static byte[] app110, app120;       // stand-ins in two versions

        static void UpdateTests(string langDir)
        {
            WithFolder(dir =>
            {
                string src = Path.GetDirectoryName(Path.GetFullPath(langDir));
                app110 = StandIn(dir, src, "1.1.0"); app120 = StandIn(dir, src, "1.2.0");
            });
            foreach (var test in new Action[] { UpdateRelease, UpdateAddresses, UpdateStage, UpdatePowerCuts, UpdatePlanted, UpdateGuardChecks, UpdateOneAtATime, UpdateLooks, UpdateTells, UpdateInstalls, UpdateRefuses, UpdateByItself, UpdateSwapped, UpdateChangedMind, UpdateCannot, UpdateWaits, UpdateAsBackup, UpdateSwitchOff, UpdateAfterTrial, UpdateSettings, UpdateWindow, UpdateReminders }) test();
            // Real processes that mostly wait, each in a folder of its own: side by side
            var swaps = new Action[] { SwapGood, SwapSlow, () => SwapBack("crash-noplan", "start 1.2.0 crash-noplan"), () => SwapBack("crash-nocopy", "start 1.2.0 crash-nocopy"), SwapStuck, SwapGone, SwapShortName, SwapForeignBackup, () => SwapBack("crash", "start 1.2.0 crash"), () => SwapBack("hang", "start 1.2.0 hang"), () => SwapBack("upcrash", "start 1.2.0 upcrash"), SwapQuit, SwapPowerCut, SwapPowerCutThenCrash, SwapChanged, SwapHeld };
            System.Threading.Tasks.Task.WaitAll(swaps.Select(a => System.Threading.Tasks.Task.Factory.StartNew(a, System.Threading.Tasks.TaskCreationOptions.LongRunning)).ToArray());
        }

        // ------------------------------------------------------------------ stand-ins

        /// <summary>Has the real UpdateFiles in it and nothing else of the app. What the new version does is in how.txt beside it.</summary>
        const string StandInCode = @"
using System; using System.IO; using System.Threading; using BetterNotifications;
[assembly: System.Reflection.AssemblyVersion(""VERSION.0"")]
static class P
{
    static string dir;
    static void Say(string s) { for (int i = 0; i < 50; i++) try { File.AppendAllText(Path.Combine(dir, ""runs.txt""), s + ""\n""); return; } catch (IOException) { Thread.Sleep(20); } }
    static int Main(string[] a)
    {
        string self = UpdateFiles.Self;
        dir = Path.GetDirectoryName(self);
        string data = Path.Combine(dir, ""data""), how = ""VERSION"" == ""1.1.0"" ? ""old"" : File.ReadAllText(Path.Combine(dir, ""how.txt""));
        if (a.Length > 0 && a[0] == UpdateFiles.GuardArgument)
        {
            Say(""guard "" + a[2]);
            how = File.ReadAllText(Path.Combine(dir, ""how.txt""));
            return UpdateFiles.Guard(self, data, a, () => false, x =>
            {
                x.ReplaceMs = 2000; x.UpMs = 4000; x.GoodMs = 10000;
                Func<bool> late = () => File.ReadAllText(Path.Combine(dir, ""runs.txt"")).Contains(""start 1.2.0"");
                if (how == ""crash-noplan"") x.Full = n => n.StartsWith(x.PlanFile);
                if (how == ""crash-nocopy"") x.Full = n => n == x.New;
                if (how == ""crash-stuck"") x.Held = n => !n.StartsWith(x.PlanFile) && late();
            });
        }
        var f = UpdateFiles.Of(self, data);
        UpdatePlan plan;
        var found = f.Look(out plan, Array.IndexOf(a, UpdateFiles.BackArgument) >= 0);
        Say(""start VERSION "" + how + (how == ""old"" ? "" "" + found : """"));
        if (how == ""old"")
        {
            if (a.Length > 0 && a[0] == ""go"") { var p = f.Begin(new Version(1, 1, 0), new Version(1, 2, 0), a[1]); return f.Prepare(p) && f.StartGuard(p, true) ? 0 : 9; }
            if (a.Length > 0 && a[0] == ""wait"") Thread.Sleep(int.Parse(a[1]));
            return 0;
        }
        if (how.StartsWith(""crash"")) return 3;
        if (how == ""hang"") { Thread.Sleep(20000); return 0; }
        f.Up(plan);
        Thread.Sleep(300);
        if (how == ""upcrash"") return 5;
        if (how == ""quit"") return 0;
        f.Good(plan);
        for (int i = 0; i < 100; i++) if (f.Clean()) { Say(""clean""); return 0; } else Thread.Sleep(50);
        return 8;
    }
}";

        static byte[] StandIn(string dir, string src, string version)
        {
            string to = Path.Combine(dir, version, "BetterNotifications.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(to));
            var how = new CompilerParameters(new[] { "System.dll", "System.Core.dll" }, to) { GenerateExecutable = true, CompilerOptions = "/target:winexe /nologo" };
            using (var csc = new Microsoft.CSharp.CSharpCodeProvider())
            {
                var r = csc.CompileAssemblyFromSource(how, File.ReadAllText(Path.Combine(src, "UpdateFiles.cs")), StandInCode.Replace("VERSION", version));
                Eq("", string.Join("; ", r.Errors.Cast<CompilerError>().Where(e => !e.IsWarning).Select(e => e.ErrorText)), "stand-in " + version + " is built");
            }
            return File.ReadAllBytes(to);
        }

        static string Sha(byte[] b) { using (var h = System.Security.Cryptography.SHA256.Create()) return UpdateFiles.Hex(h.ComputeHash(b)); }
        static UpdateFiles Placed(string dir, byte[] app) { var f = new UpdateFiles(Path.Combine(dir, "My App.exe"), Path.Combine(dir, "data")); Directory.CreateDirectory(Path.Combine(dir, "data")); File.WriteAllBytes(f.Exe, app); return f; }
        static string In(string dir) { return string.Join(" ", Directory.GetFiles(dir).Select(Path.GetFileName).Where(n => n != "runs.txt" && n != "how.txt" && n != "update.ini").OrderBy(n => n, StringComparer.Ordinal)); }
        static string Which(UpdateFiles f) { string h = UpdateFiles.Hash(f.Exe); return h == Sha(app110) ? "1.1.0" : h == Sha(app120) ? "1.2.0" : "?"; }
        static string PlanOf(bool good, bool failed) { return new UpdatePlan { From = "1.1.0", To = "1.2.0", OldHash = Sha(app110), NewHash = Sha(app120), Good = good, Failed = failed, Pid = 1, Began = 1 }.Text(); }

        // ------------------------------------------------------------------ what is read

        static readonly string Digest = "sha256:" + new string('A', 64);

        static string ReleaseJson(string tag = "v1.2.0", string digest = "?", int size = 100, string more = "", string url = null, string name = "BetterNotifications.exe")
        {
            if (digest == "?") digest = Digest;
            return "{\"tag_name\":\"" + tag + "\",\"draft\":false,\"prerelease\":false," + more + "\"assets\":[{\"name\":\"other.zip\",\"size\":5},{\"name\":\"" + name + "\",\"size\":" + size
                + (digest == null ? "" : ",\"digest\":\"" + digest + "\"") + ",\"browser_download_url\":\"" + (url ?? TrayApp.Url + "/releases/download/" + tag + "/" + name) + "\"}]}";
        }

        static string ReadRelease(string json)
        {
            bool understood;
            var r = Release.Parse(json, out understood);
            return understood + " " + (r == null ? "none" : r.Version + " " + r.Size + " " + (r.CanInstall ? "file" : "page"));
        }

        static void UpdateRelease()
        {
            Eq("True 1.2.0 100 file", ReadRelease(ReleaseJson()), "a release");
            Eq("True 1.2.0 100 page", ReadRelease(ReleaseJson(digest: null)), "no digest: only the page");
            foreach (var d in new[] { "", "md5:" + new string('a', 64), "sha256:" + new string('a', 63), "sha256:" + new string('g', 64), "sha256:" + new string('a', 64) + "\\n" })
                Eq("True 1.2.0 100 page", ReadRelease(ReleaseJson(digest: d)), "not a digest: only the page");
            Eq("True none", ReadRelease(ReleaseJson().Replace("\"draft\":false", "\"draft\":true")), "a draft");
            Eq("True none", ReadRelease(ReleaseJson().Replace("\"prerelease\":false", "\"prerelease\":true")), "a prerelease");
            Eq("True none", ReadRelease(ReleaseJson().Replace("\"prerelease\":false,", "")), "not said whether it is one");
            Eq("True none", ReadRelease(ReleaseJson(name: "Other.exe")), "without our file");
            foreach (var u in new[] { "https://evil.test/BetterNotifications.exe", "http://github.com/yusufrecepogluDev/better-notifications/releases/download/v1.2.0/BetterNotifications.exe", TrayApp.Url + "/releases/download/v1.1.9/BetterNotifications.exe" })
                Eq("True 1.2.0 100 page", ReadRelease(ReleaseJson(url: u)), "another address: only the page");
            Eq("True 1.2.0 0 page", ReadRelease(ReleaseJson(size: 0)), "no size");
            Eq("True 1.2.0 99999999 page", ReadRelease(ReleaseJson(size: 99999999)), "too large");
            foreach (var bad in new[] { "", "[]", "{", "{\"message\":\"rate limit\"}", ReleaseJson("v1.2"), ReleaseJson("v1.2.0-beta"), ReleaseJson("v1.2.0.1"), ReleaseJson("v1.2.999999") }) Eq("False none", ReadRelease(bad), "not understood");
            Eq("1.10.0", Release.ParseVersion("v1.10.0").ToString(), "a version");
            Eq(true, Release.ParseVersion("1.10.0") > Release.ParseVersion("1.9.9"), "numbers, not letters");
        }

        static void UpdateAddresses()
        {
            foreach (var u in new[] { "https://release-assets.githubusercontent.com/a?b=c", "https://objects.githubusercontent.com/x" }) Eq(true, Release.MayFollow(u), "followed: " + u);
            foreach (var u in new[] { null, "", "/a", "http://objects.githubusercontent.com/x", "https://githubusercontent.com.evil.test/x", "https://evilgithubusercontent.com/x", "https://objects.githubusercontent.com:8443/x",
                "https://a@objects.githubusercontent.com/x", "https://objects.githubusercontent.com@evil.test/x", "https://github.com/x", "file:///c:/x", "https://evil.test/?.githubusercontent.com" }) Eq(false, Release.MayFollow(u), "not followed: " + u);
        }

        // ------------------------------------------------------------------ files

        static void UpdateStage()
        {
            WithFolder(dir =>
            {
                var f = Placed(dir, app110);
                var v = new Version(1, 2, 0);
                Eq(true, f.CanWrite(), "a folder that can be written to");
                Eq("My App.exe", In(dir), "and nothing left of the try");
                Eq(true, f.Stage(app120, app120.Length, Sha(app120), v), "the right file");
                Eq("My App.exe My App.update-new.exe", In(dir), "beside the exe");
                Eq(false, f.Stage(app120, app120.Length + 1, Sha(app120), v), "another size");
                Eq(false, f.Stage(app120, app120.Length, Sha(app110), v), "another SHA-256");
                Eq(false, f.Stage(app120, app120.Length, null, v), "no SHA-256");
                Eq(false, f.Stage(app120, app120.Length, Sha(app120), new Version(1, 2, 1)), "not the promised version");
                Eq(false, f.Stage(app110, app110.Length, Sha(app110), v), "the old version under a new name");
                var tests = File.ReadAllBytes(System.Reflection.Assembly.GetExecutingAssembly().Location);
                Eq(false, f.Stage(tests, tests.Length, Sha(tests), new Version(1, 1, 0)), "another program");
                var text = new byte[5000];
                Eq(false, f.Stage(text, text.Length, Sha(text), v), "not a program");
                var cut = app120.Take(app120.Length / 2).ToArray();
                Eq(false, f.Stage(cut, cut.Length, Sha(cut), v), "half a program");
                Eq("My App.exe", In(dir), "what is refused is deleted");
                Eq(false, new UpdateFiles(Path.Combine(dir, "gone", "a.exe"), dir).CanWrite(), "a folder that cannot be written to");
            });
        }

        /// <summary>The power goes after each step: what the next start finds, and that App.exe is always there and whole.</summary>
        static void UpdatePowerCuts()
        {
            Action<string, UpdateFound, string, Action<UpdateFiles>> cut = (what, want, version, make) => WithFolder(dir =>
            {
                var f = Placed(dir, version == "1.1.0" ? app110 : app120);
                make(f);
                UpdatePlan plan;
                var found = f.Look(out plan);
                Eq(want, found, what);
                Eq(version, Which(f), what + ": the exe");
                if (found == UpdateFound.Trial) return;
                Eq("True My App.exe " + version, f.Clean() + " " + In(dir) + " " + Which(f), what + ": cleaned up");
                Eq(UpdateFound.None, f.Look(out plan), what + ": and over");
            });
            Action<string, byte[]> put = File.WriteAllBytes;
            cut("nothing", UpdateFound.None, "1.1.0", f => { });
            cut("half a download", UpdateFound.Leftover, "1.1.0", f => { File.WriteAllText(f.PlanFile, PlanOf(false, false)); put(f.New, app120.Take(1000).ToArray()); });
            cut("a plan not renamed yet", UpdateFound.Leftover, "1.1.0", f => { File.WriteAllText(f.PlanFile + ".tmp", "From="); });
            cut("a plan without a backup", UpdateFound.Leftover, "1.1.0", f => { put(f.New, app120); File.WriteAllText(f.PlanFile, PlanOf(false, false)); });
            cut("half a backup", UpdateFound.Leftover, "1.1.0", f => { put(f.New, app120); File.WriteAllText(f.PlanFile, PlanOf(false, false)); put(f.Old, app110.Take(1000).ToArray()); });
            cut("before the swap", UpdateFound.Leftover, "1.1.0", f => { put(f.New, app120); File.WriteAllText(f.PlanFile, PlanOf(false, false)); put(f.Old, app110); });
            cut("after the swap", UpdateFound.Trial, "1.2.0", f => { File.WriteAllText(f.PlanFile, PlanOf(false, false)); put(f.Old, app110); });
            cut("while it is taken back", UpdateFound.Trial, "1.2.0", f => { File.WriteAllText(f.PlanFile, PlanOf(false, true)); put(f.Old, app110); put(f.New, app110.Take(10).ToArray()); });
            cut("after it was taken back", UpdateFound.Failed, "1.1.0", f => { File.WriteAllText(f.PlanFile, PlanOf(false, true)); put(f.Old, app110); });
            cut("found good, not cleaned", UpdateFound.Leftover, "1.2.0", f => { File.WriteAllText(f.PlanFile, PlanOf(true, false)); put(f.Old, app110); });
            cut("cleaned but for the plan", UpdateFound.Leftover, "1.2.0", f => File.WriteAllText(f.PlanFile, PlanOf(true, false)));
            cut("a plan full of zeros", UpdateFound.Leftover, "1.2.0", f => { put(f.PlanFile, new byte[200]); put(f.Old, app110); });
            Eq(null, UpdatePlan.Parse(PlanOf(false, false).Replace("End=1", "")), "a plan cut off is no plan");
        }

        /// <summary>Files under our names that somebody else put beside the exe, as a web page can in Downloads.</summary>
        static void UpdatePlanted()
        {
            WithFolder(dir =>
            {
                var f = Placed(dir, app120);
                File.WriteAllBytes(f.Old, app110);
                File.WriteAllBytes(f.New, app110);
                File.WriteAllText(Path.Combine(dir, "My App.update.txt"), PlanOf(false, false));
                UpdatePlan plan;
                Eq(UpdateFound.None, f.Look(out plan), "a plan beside the exe is not ours");
                Eq("True 4", f.Clean() + " " + Directory.GetFiles(dir).Length, "and what lies there is left alone");
            });
        }

        /// <summary>The guard refuses before it answers: a process that is not the app, a plan that is missing or held.</summary>
        static void UpdateGuardChecks()
        {
            WithFolder(dir =>
            {
                string other = Path.Combine(dir, "other");
                Directory.CreateDirectory(other);
                var f = Placed(dir, app110); var g = Placed(other, app110);
                File.WriteAllBytes(f.New, app120);
                var plan = f.Begin(new Version(1, 1, 0), new Version(1, 2, 0), Sha(app120));
                f.Prepare(plan);
                Func<int, string, int> guard = (pid, what) => UpdateFiles.Guard(f.Old, Path.Combine(dir, "data"), new[] { UpdateFiles.GuardArgument, pid.ToString(), what }, () => false, x => { x.UpMs = 300; x.ReplaceMs = 300; });
                using (var stranger = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(g.Exe, "wait 4000") { UseShellExecute = false }))
                using (var app = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(f.Exe, "wait 4000") { UseShellExecute = false }))
                {
                    Until(() => Runs(dir).Length > 0 && Runs(other).Length > 0, 5000);
                    Of(plan, stranger); f.WritePlan(plan);
                    Eq("2 2 False", guard(stranger.Id, "watch") + " " + guard(stranger.Id, "swap") + " " + stranger.HasExited, "a process of another program is not touched");
                    Of(plan, app); plan.Began--; f.WritePlan(plan);
                    Eq("2 False", guard(app.Id, "swap") + " " + app.HasExited, "nor one that began at another time");
                    using (var ready = f.Sign("ready", app.Id.ToString()))
                    {
                        plan.Began++; f.WritePlan(plan);
                        File.Move(f.PlanFile, f.PlanFile + ".x");
                        Eq("2 False", guard(app.Id, "swap") + " " + ready.WaitOne(0), "no plan: no answer, so the app stays");
                        File.Move(f.PlanFile + ".x", f.PlanFile);
                        System.Threading.Tasks.Task<int> t;
                        using (new FileStream(f.PlanFile, FileMode.Open, FileAccess.Read, FileShare.None))
                        {
                            t = System.Threading.Tasks.Task.Run(() => guard(app.Id, "swap"));
                            Eq(false, ready.WaitOne(500), "a plan that is held: no answer yet");
                            Eq(false, t.IsCompleted, "but it is tried again");
                        }
                        Eq(true, ready.WaitOne(3000), "and then answered");
                        File.WriteAllText(Path.Combine(dir, "how.txt"), "crash");
                        Eq(true, t.Wait(20000), "and done");
                    }
                    stranger.WaitForExit(8000);
                }
                Until(() => Runs(dir).EndsWith("Failed"), 5000);
                Thread.Sleep(200);      // that stand-in ends
            });
        }

        static void UpdateOneAtATime()
        {
            WithFolder(dir =>
            {
                UpdateFiles a = Placed(dir, app110), b = new UpdateFiles(a.Exe.ToUpperInvariant(), Path.Combine(dir, "data")), other = new UpdateFiles(Path.Combine(dir, "second.exe"), dir);
                a.Begin(new Version(1, 1, 0), new Version(1, 2, 0), Sha(app120));
                File.WriteAllBytes(a.New, app120);
                using (var held = a.Lock())
                {
                    Eq("True True", (held != null) + " " + (b.Lock() == null), "one copy at a time, however the path is written");
                    using (var o = other.Lock()) Eq(true, o != null, "a copy elsewhere is its own matter");
                    Eq("False True", b.Clean() + " " + File.Exists(a.New), "and nobody cleans up under it");
                }
                using (var free = b.Lock()) Eq(true, free != null, "let go");
            });
        }

        // ------------------------------------------------------------------ the swap, with real processes

        static void Swapping(string how, Action<string, UpdateFiles> test)
        {
            string dir = Path.Combine(Path.GetTempPath(), "bn-test-%41 #" + Guid.NewGuid().ToString("N"));       // a name that is not to be decoded
            Directory.CreateDirectory(dir);
            try
            {
                var f = Placed(dir, app110);
                File.WriteAllText(Path.Combine(dir, "how.txt"), how);
                test(dir, f);
            }
            finally { Until(() => { try { Directory.Delete(dir, true); return true; } catch (Exception) { return false; } }, 5000); }
        }

        static void RunStandIn(UpdateFiles f, string args)
        {
            using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(f.Exe, args) { UseShellExecute = false })) p.WaitForExit(30000);
        }

        static string Runs(string dir)
        {
            try { return File.ReadAllText(Path.Combine(dir, "runs.txt")).Trim().Replace("\n", "|"); }
            catch (IOException) { return ""; }
        }

        /// <summary>Until the lines are there and the guard has gone.</summary>
        static void Ran(string dir, UpdateFiles f, string want, string what)
        {
            Until(() => { if (Runs(dir) != want) return false; using (var l = f.Lock()) return l != null; }, 40000);
            lock (typeof(Tests)) Eq(want, Runs(dir), what);
        }

        static void EqLocked<T>(T want, T got, string what) { lock (typeof(Tests)) Eq(want, got, what); }

        static void SwapGood()
        {
            Swapping("good", (dir, f) =>
            {
                File.WriteAllBytes(f.New, app120);
                RunStandIn(f, "go " + Sha(app120));
                Ran(dir, f, "start 1.1.0 old None|guard swap|start 1.2.0 good|clean", "a good update");
                EqLocked("My App.exe 1.2.0", In(dir) + " " + Which(f), "the new version, at the same path, and nothing else");
            });
        }

        static void SwapBack(string how, string line)
        {
            Swapping(how, (dir, f) =>
            {
                File.WriteAllBytes(f.New, app120);
                RunStandIn(f, "go " + Sha(app120));
                Ran(dir, f, "start 1.1.0 old None|guard swap|" + line + "|start 1.1.0 old Failed", how + ": the old one is put back and started");
                EqLocked("1.1.0", Which(f), how + ": the exe");
                Until(() => f.Clean(), 5000);
                EqLocked("My App.exe", In(dir), how + ": cleaned up");
            });
        }

        static void SwapQuit()
        {
            Swapping("quit", (dir, f) =>
            {
                File.WriteAllBytes(f.New, app120);
                RunStandIn(f, "go " + Sha(app120));
                Ran(dir, f, "start 1.1.0 old None|guard swap|start 1.2.0 quit", "left by the user in its first minute: not taken back");
                UpdatePlan plan;
                EqLocked("1.2.0 Trial True", Which(f) + " " + f.Look(out plan) + " " + File.Exists(f.Old), "still on trial, with the backup");
                File.WriteAllText(Path.Combine(dir, "how.txt"), "good");
                RunStandIn(f, "");
                Ran(dir, f, "start 1.1.0 old None|guard swap|start 1.2.0 quit|start 1.2.0 good|guard watch|clean", "watched again at the next start");
                EqLocked("My App.exe", In(dir), "and then over");
            });
        }

        static void AfterCut(string dir, UpdateFiles f)
        {
            File.WriteAllBytes(f.Exe, app120);
            File.WriteAllBytes(f.Old, app110);
            File.WriteAllText(f.PlanFile, PlanOf(false, false));
            RunStandIn(f, "");
        }

        static void SwapSlow()
        {
            Swapping("good", (dir, f) =>
            {
                Guarded(dir, f, "wait 3000", () => EqLocked("1.1.0", Which(f), "nothing happens while the app is still ending"));
                Ran(dir, f, "start 1.1.0 old Leftover|guard swap|start 1.2.0 good|clean", "however long it takes to end, it is started again");
            });
        }

        /// <summary>Nothing can be renamed any more: the old version runs from where it is.</summary>
        static void SwapStuck()
        {
            Swapping("crash-stuck", (dir, f) =>
            {
                File.WriteAllBytes(f.New, app120);
                RunStandIn(f, "go " + Sha(app120));
                Ran(dir, f, "start 1.1.0 old None|guard swap|start 1.2.0 crash-stuck|start 1.1.0 old Failed", "started all the same, and it knows why");
                EqLocked(true, File.Exists(f.Old) && File.Exists(f.PlanFile), "what it runs from and the plan stay");
            });
        }

        /// <summary>The exe is moved away while the guard waits: the backup runs instead of nothing.</summary>
        static void SwapGone()
        {
            Swapping("good", (dir, f) =>
            {
                Guarded(dir, f, "wait 2500", () => File.Move(f.Exe, Path.Combine(dir, "moved.exe")));
                Ran(dir, f, "start 1.1.0 old Leftover|guard swap|start 1.1.0 old Failed", "the exe is gone: the backup is started");
                EqLocked(false, File.Exists(f.Exe), "and nothing is put where the user took it away");
            });
        }

        static void SwapShortName()
        {
            Swapping("good", (dir, f) =>
            {
                var s = new StringBuilder(500);
                GetShortPathName(f.Exe, s, s.Capacity);
                if (s.ToString() == f.Exe) { lock (typeof(Tests)) Console.WriteLine("no short names on this drive: not tried"); return; }
                File.WriteAllBytes(f.New, app120);
                using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(s.ToString(), "go " + Sha(app120)) { UseShellExecute = false })) { p.WaitForExit(30000); EqLocked(0, p.ExitCode, "started by its short name: the guard answers"); }
                Ran(dir, f, "start 1.1.0 old None|guard swap|start 1.2.0 good|clean", "a short name");
                EqLocked("My App.exe 1.2.0", In(dir) + " " + Which(f), "the right file is replaced");
                EqLocked(f.PlanFile, new UpdateFiles(s.ToString(), Path.Combine(dir, "data")).PlanFile, "one plan and one lock, however the path is written");
            });
        }

        /// <summary>On trial after a power cut, and the backup is not the file it was: it is not run.</summary>
        static void SwapForeignBackup()
        {
            Swapping("good", (dir, f) =>
            {
                File.WriteAllBytes(f.Exe, app120);
                File.WriteAllBytes(f.Old, app110.Concat(new byte[1]).ToArray());
                File.WriteAllText(f.PlanFile, PlanOf(false, false));
                RunStandIn(f, "");
                Ran(dir, f, "start 1.2.0 good|clean", "a backup that is not ours is not started");
            });
        }

        static void SwapPowerCut()
        {
            Swapping("good", (dir, f) =>
            {
                AfterCut(dir, f);
                Ran(dir, f, "start 1.2.0 good|guard watch|clean", "a power cut after the swap: the new version calls the guard");
                EqLocked("My App.exe 1.2.0", In(dir) + " " + Which(f), "and stays");
            });
        }

        static void SwapPowerCutThenCrash()
        {
            Swapping("upcrash", (dir, f) =>
            {
                AfterCut(dir, f);
                Ran(dir, f, "start 1.2.0 upcrash|guard watch|start 1.1.0 old Failed", "or is taken back");
                EqLocked("1.1.0", Which(f), "the old one");
            });
        }

        /// <summary>The guard while the app is still running; "late" can happen before the app ends.</summary>
        static void Guarded(string dir, UpdateFiles f, string appRuns, Action late)
        {
            File.WriteAllBytes(f.New, app120);
            var plan = f.Begin(new Version(1, 1, 0), new Version(1, 2, 0), Sha(app120));
            f.Prepare(plan);
            using (var me = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(f.Exe, appRuns) { UseShellExecute = false }))
            {
            Until(() => Runs(dir).EndsWith("old Leftover"), 10000);
            Of(plan, me);
            f.WritePlan(plan);
            using (var ready = f.Sign("ready", me.Id.ToString()))
            using (var g = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(f.Old, UpdateFiles.GuardArgument + " " + me.Id + " swap") { UseShellExecute = false }))
            {
                ready.WaitOne(10000);
                late();
                g.WaitForExit(30000);
            }
            }
        }

        static void Of(UpdatePlan plan, System.Diagnostics.Process p) { plan.Pid = p.Id; plan.Began = p.StartTime.ToFileTimeUtc(); }

        /// <summary>The download is changed after it was checked, before it is used.</summary>
        static void SwapChanged()
        {
            Swapping("good", (dir, f) =>
            {
                Guarded(dir, f, "wait 2500", () => { using (var x = File.OpenWrite(f.New)) { x.Position = 900; x.WriteByte(77); } });
                UpdatePlan plan;
                EqLocked("1.1.0 Failed False", Which(f) + " " + f.Look(out plan) + " " + File.Exists(f.New), "a changed file is not used");
                Until(() => Runs(dir).EndsWith("Failed"), 5000);
                EqLocked(true, Runs(dir).EndsWith("start 1.1.0 old Failed"), "the old version is started again");
            });
        }

        /// <summary>A second copy runs from the same file and does not end.</summary>
        static void SwapHeld()
        {
            Swapping("good", (dir, f) =>
            {
                using (var second = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(f.Exe, "wait 7000") { UseShellExecute = false }))
                {
                    Until(() => Runs(dir).Length > 0, 5000);
                    Guarded(dir, f, "wait 1500", () => { });
                    UpdatePlan plan;
                    EqLocked("1.1.0 Failed False", Which(f) + " " + f.Look(out plan) + " " + second.HasExited, "a file in use is left alone, and so is who uses it");
                    second.WaitForExit(20000);
                }
            });
        }

        // ------------------------------------------------------------------ the service

        sealed class UpdateBench : IDisposable
        {
            public readonly FakeWeb Web = new FakeWeb();
            public readonly UpdateFiles Files;
            public readonly Updates U;
            public readonly string Dir;
            public DateTime Now = new DateTime(2030, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            public TimeSpan Up;
            public bool Tell = true, Restart = true, Online = true;
            public string Did = "";
            public int Asked;
            readonly Queue<Action> todo = new Queue<Action>();

            public UpdateBench(string dir, UpdateMode mode = UpdateMode.Tell)
            {
                Dir = dir;
                Files = Placed(dir, app110);
                U = new Updates(Files, dir, new Version(1, 1, 0, 0), a => { lock (todo) todo.Enqueue(a); }) { Mode = mode };
                U.Now = () => Now; U.Uptime = () => Up; U.Online = () => { Interlocked.Increment(ref Asked); return Online; }; U.Guard = p => { Did += "guard "; return true; };
                U.MayTell = () => Tell; U.MayRestart = hand => Restart;
                U.Tell += (what, v) => Did += (what == "found" ? "new " : what == "failed" ? "back " : what + " ") + v + " ";
                U.Leave += () => Did += "leave ";
                U.Trouble += () => Did += "trouble ";
            }

            public void Pump(int ms = 0)
            {
                var took = System.Diagnostics.Stopwatch.StartNew();
                do
                {
                    Action a = null;
                    lock (todo) if (todo.Count > 0) a = todo.Dequeue();
                    if (a != null) a(); else if (ms > 0) Thread.Sleep(5);
                    lock (todo) if (ms == 0 && todo.Count == 0) return;
                } while (ms == 0 || took.ElapsedMilliseconds < ms);
            }

            /// <summary>What a worker thread does takes its time on a busy computer.</summary>
            public void PumpUntil(Func<bool> done)
            {
                var took = System.Diagnostics.Stopwatch.StartNew();
                while (!done() && took.ElapsedMilliseconds < 8000) Pump(10);
                Pump();
            }

            public UpdateStep Settled()
            {
                var took = System.Diagnostics.Stopwatch.StartNew();
                do { Pump(); Thread.Sleep(3); } while (took.ElapsedMilliseconds < 8000 && (U.Asking || U.View.Step == UpdateStep.Looking || U.View.Step == UpdateStep.Loading || U.View.Step == UpdateStep.Restarting && !Did.EndsWith("leave ")));
                Pump();
                return U.View.Step;
            }

            public void Has(string json) { Web.Answer = r => FakeWeb.Ok(json); }

            /// <summary>The release and its file, by way of a redirect.</summary>
            public void Serves(byte[] file, string digest, string to = "https://release-assets.githubusercontent.com/f?x=1", int size = 0)
            {
                string json = ReleaseJson(digest: digest, size: size > 0 ? size : file.Length);
                Web.Answer = r => r.Url == Release.Latest ? FakeWeb.Ok(json) : r.Url.StartsWith(TrayApp.Url) ? new NetAnswer { Status = 302, Body = new byte[0], To = to } : new NetAnswer { Status = 200, Body = file };
            }
            public void Dispose() { U.Dispose(); Web.Dispose(); }
        }

        static void Bench(UpdateMode mode, Action<UpdateBench> test) { WithFolder(dir => { using (var b = new UpdateBench(dir, mode)) test(b); }); }

        static void UpdateLooks()
        {
            Bench(UpdateMode.Tell, b =>
            {
                b.Has(ReleaseJson("v1.1.0"));
                Eq(UpdateStep.None, b.U.View.Step, "nothing looked for yet");
                b.U.Tick();
                Eq(0, b.Web.Count, "not right at the start");
                b.Up = TimeSpan.FromMinutes(5);
                b.Online = false; b.U.Tick(); b.Settled();
                for (int i = 0; i < 30; i++) { b.U.Tick(); b.Settled(); }
                Eq(1, b.Asked, "asked once a minute at most");
                Eq(0, b.Web.Count, "not without a network");
                b.Online = true; b.Up += TimeSpan.FromMinutes(1); b.U.Tick();
                Eq(UpdateStep.Newest, b.Settled(), "the same version is not newer");
                var r = b.Web.Asked.Single();
                Eq("https://api.github.com/repos/yusufrecepogluDev/better-notifications/releases/latest||BetterNotifications", r.Url + "|" + r.Body + "|" + r.Agent, "what is sent");
                b.Up += TimeSpan.FromMinutes(2); b.Now = b.Now.AddHours(23); b.U.Tick(); b.Settled();
                Eq(1, b.Web.Count, "once a day");
                b.Now = b.Now.AddHours(2); b.Web.Answer = x => { throw new System.Net.WebException("x"); }; b.U.Tick();
                Eq("NoAnswer 2", b.Settled() + " " + b.Web.Count, "no answer");
                b.U.Tick(); b.Pump();
                Eq(2, b.Web.Count, "is not repeated the same day");
                using (var again = new Updates(b.Files, b.Dir, new Version(1, 1, 0), a => a()) { Mode = UpdateMode.Tell })
                {
                    again.Now = () => b.Now; again.Uptime = () => b.Up; again.Online = () => true;
                    again.Tick();
                    Eq(2, b.Web.Count, "nor after a restart");
                }
                b.U.Mode = UpdateMode.Off; b.Now = b.Now.AddDays(9); b.U.Tick();
                Eq(2, b.Web.Count, "off: never");
                b.Has(ReleaseJson("v1.0.9")); b.U.Look(true);
                Eq("Newest 3", b.Settled() + " " + b.Web.Count, "but when asked; an older one is not offered");
                b.Has("{}"); b.U.Look(true);
                Eq(UpdateStep.NoAnswer, b.Settled(), "nonsense");
                Net.Switch(false); b.U.Look(true);
                Eq("Offline 4", b.Settled() + " " + b.Web.Count, "with the internet off");
                b.U.Mode = UpdateMode.Tell; b.U.Tick();
                Eq(4, b.Web.Count, "nothing is sent");
            });
        }

        static void UpdateTells()
        {
            Bench(UpdateMode.Tell, b =>
            {
                b.Up = TimeSpan.FromMinutes(5);
                b.Has(ReleaseJson());
                b.Tell = false;
                b.U.Tick(); b.Settled(); b.U.Tick();
                Eq("Found True True |", b.U.View.Step + " " + b.U.View.Offer + " " + b.U.View.CanInstall + " |" + b.Did, "found; no notice in a game");
                b.Tell = true; b.U.Tick(); b.U.Tick();
                Eq("new 1.2.0 ", b.Did, "one notice later");
                Eq(1, b.Web.Count, "nothing is downloaded by itself");
                using (var next = new UpdateBenchView(b)) Eq("Found True", next.U.View.Step + " " + next.U.View.Offer, "still offered after a restart");
                b.U.Skip();
                Eq("Skipped False", b.U.View.Step + " " + b.U.View.Offer, "skipped");
                b.Up += TimeSpan.FromMinutes(2); b.Now = b.Now.AddDays(1); b.U.Tick(); b.Settled(); b.U.Tick();
                Eq("Skipped new 1.2.0 ", b.U.View.Step + " " + b.Did, "and quiet the next day");
                b.Has(ReleaseJson("v1.3.0")); b.Up += TimeSpan.FromMinutes(2); b.Now = b.Now.AddDays(1); b.U.Tick(); b.Settled(); b.U.Tick();
                Eq("new 1.2.0 new 1.3.0 ", b.Did, "a later one is told");
                b.U.Skip(); b.U.Look(true);
                Eq("Found", b.Settled().ToString(), "asked for by hand, a skipped one is offered again");
            });
        }

        /// <summary>The same folder as the next start sees it.</summary>
        sealed class UpdateBenchView : IDisposable
        {
            public readonly Updates U;
            public UpdateBenchView(UpdateBench b) { U = new Updates(b.Files, b.Dir, new Version(1, 1, 0), a => { }); }
            public void Dispose() { U.Dispose(); }
        }

        static void UpdateInstalls()
        {
            Bench(UpdateMode.Tell, b =>
            {
                b.Serves(app120, "sha256:" + Sha(app120));
                b.U.Look(true); b.Settled();
                b.Restart = false;
                b.U.Install(true);
                b.Settled();
                Eq("Ready ", b.U.View.Step + " " + b.Did, "downloaded; a game has come to the front meanwhile");
                Eq(TrayApp.Url + "/releases/download/v1.2.0/BetterNotifications.exe https://release-assets.githubusercontent.com/f?x=1", string.Join(" ", b.Web.Asked.Skip(1).Select(r => r.Url)), "from GitHub and the one place it points to");
                Eq(true, b.Web.Asked.Skip(1).All(r => r.MaxBytes == app120.Length && r.Agent == "BetterNotifications" && r.Body == null), "no more than promised, nothing sent along");
                b.U.Tick(); b.Pump(50);
                Eq("", b.Did, "still waiting");
                b.Restart = true; b.U.Tick(); b.Settled();
                Eq("Restarting guard leave ", b.U.View.Step + " " + b.Did, "then the guard, then the way out");
                Eq("My App.exe My App.update-new.exe My App.update-old.exe", In(b.Dir), "all in place");
                Eq("1.1.0 True", Which(b.Files) + " " + (b.Files.Lock() == null), "the exe is untouched, and no other copy gets in");
            });
            Bench(UpdateMode.Tell, b =>
            {
                b.Serves(app120, "sha256:" + Sha(app120));
                b.U.Look(true); b.Settled();
                b.U.Guard = p => false;
                b.U.Install(true);
                Eq("Folder trouble ", b.Settled() + " " + b.Did, "no guard: the app stays");
                Eq("My App.exe", In(b.Dir), "and nothing is left");
                using (b.Files.Lock()) { b.U.Install(true); Eq(UpdateStep.Busy, b.Settled(), "another copy is at it"); }
            });
        }

        static void UpdateRefuses()
        {
            Action<string, string, Action<UpdateBench>> refused = (what, want, make) => Bench(UpdateMode.Tell, b =>
            {
                make(b);
                b.U.Look(true); b.Settled(); b.U.Install(true);
                Eq(want + " My App.exe 1.1.0", b.Settled() + " " + In(b.Dir) + " " + Which(b.Files), what);
                Eq(false, b.Did.Contains("leave"), what + ": the app stays");
            });
            string right = "sha256:" + Sha(app120);
            refused("another file", "Bad", b => b.Serves(app110, right));
            refused("a wrong digest", "Bad", b => b.Serves(app120, Digest));
            refused("too short", "Bad", b => b.Serves(app120, right, size: app120.Length + 1));
            refused("too long", "NoAnswer", b => b.Serves(app120, right, size: app120.Length - 1));
            refused("sent elsewhere", "Bad", b => b.Serves(app120, right, "https://evil.test/f"));
            refused("sent on without https", "Bad", b => b.Serves(app120, right, "http://release-assets.githubusercontent.com/f"));
            refused("sent on twice", "NoAnswer", b =>
            {
                b.Serves(app120, right);
                var first = b.Web.Answer;
                b.Web.Answer = r => r.Url.Contains("githubusercontent") ? new NetAnswer { Status = 302, Body = new byte[0], To = r.Url } : first(r);
            });
            refused("no digest: no download", "PageOnly", b => b.Has(ReleaseJson(digest: null)));
            Bench(UpdateMode.Install, b =>
            {
                b.Up = TimeSpan.FromMinutes(5);
                b.Has(ReleaseJson(digest: null));
                b.U.Tick(); b.Settled(); b.U.Tick(); b.U.Tick(); b.Settled();
                Eq("new 1.2.0  1", b.Did + " " + b.Web.Count, "by themselves, but this one cannot be checked: told instead");
            });
        }

        static void UpdateByItself()
        {
            Bench(UpdateMode.Install, b =>
            {
                b.Up = TimeSpan.FromMinutes(5);
                b.Serves(app120, "sha256:" + Sha(app120));
                b.Restart = false;
                b.U.Tick(); b.Settled(); b.U.Tick(); b.Settled();
                Eq("Found 1 ", b.U.View.Step + " " + b.Web.Count + " " + b.Did, "busy: not even downloaded");
                b.Restart = true; b.U.Tick(); b.Settled();
                Eq("guard leave ", b.Did, "at a quiet moment, without a notice");
            });
            Bench(UpdateMode.Install, b =>
            {
                b.Up = TimeSpan.FromMinutes(5);
                b.Serves(app120, Digest);
                b.U.Tick(); b.Settled(); b.U.Tick(); b.Settled();
                int n = b.Web.Count;
                for (int i = 0; i < 5; i++) { b.U.Tick(); b.Settled(); }
                Eq("3 3 new 1.2.0 ", n + " " + b.Web.Count + " " + b.Did, "a bad file is not fetched over and over; told once instead");
            });
        }

        /// <summary>Downloaded by itself while the PC was free, which it is not any more.</summary>
        static void Ready(UpdateBench b)
        {
            b.Up = TimeSpan.FromMinutes(5);
            b.Serves(app120, "sha256:" + Sha(app120));
            b.U.Tick(); b.Settled(); b.U.Tick();
            b.Restart = false; b.Settled();
            Eq("Ready My App.exe My App.update-new.exe", b.U.View.Step + " " + In(b.Dir), "downloaded and waiting");
        }

        static void UpdateSwapped()
        {
            Bench(UpdateMode.Install, b =>
            {
                Ready(b);
                File.WriteAllBytes(b.Files.New, app120.Concat(new byte[1]).ToArray());      // still our name and version
                b.Restart = true; b.U.Tick(); b.Settled();
                Eq("Bad  My App.exe", b.U.View.Step + " " + b.Did + " " + In(b.Dir), "another file put in its place meanwhile is not installed");
            });
        }

        static void UpdateChangedMind()
        {
            foreach (var m in new[] { UpdateMode.Tell, UpdateMode.Off }) Bench(UpdateMode.Install, b =>
            {
                Ready(b);
                b.U.Mode = m; b.Restart = true; b.Tell = false; b.U.Tick(); b.Settled();
                Eq("Found  My App.exe", b.U.View.Step + " " + b.Did + " " + In(b.Dir), "switched to " + m + " meanwhile: let go");
                using (var l = b.Files.Lock()) Eq(true, l != null, "for other copies too");
            });
            Bench(UpdateMode.Install, b =>
            {
                b.Up = TimeSpan.FromMinutes(5);
                b.Serves(app120, "sha256:" + Sha(app120));
                b.U.Tick(); b.Settled(); b.U.Tick();
                b.U.Mode = UpdateMode.Off; b.Settled();
                Eq("Found  My App.exe", b.U.View.Step + " " + b.Did + " " + In(b.Dir), "during the download as well");
            });
            Bench(UpdateMode.Install, b =>
            {
                Ready(b);
                Eq(false, b.U.View.Working, "the buttons work while it waits");
                b.U.Skip(); b.Restart = true; b.U.Tick(); b.Settled();
                Eq("Skipped  My App.exe", b.U.View.Step + " " + b.Did + " " + In(b.Dir), "skipped");
            });
            Bench(UpdateMode.Install, b =>
            {
                Ready(b);
                b.Restart = true; b.U.Install(true); b.Settled();
                Eq("guard leave ", b.Did, "or asked for now");
            });
        }

        static void UpdateCannot()
        {
            Bench(UpdateMode.Install, b =>
            {
                b.Files.Full = n => n == b.Files.New;
                b.Up = TimeSpan.FromMinutes(5);
                b.Serves(app120, "sha256:" + Sha(app120));
                b.U.Tick(); b.Settled(); b.U.Tick(); b.Settled(); b.U.Tick(); b.U.Tick();
                Eq("Folder 1 new 1.2.0 ", b.U.View.Step + " " + b.Web.Count + " " + b.Did, "a folder that cannot be written to: told instead, once");
            });
        }

        /// <summary>By themselves, but the quiet moment never comes: said once after two days.</summary>
        static void UpdateWaits()
        {
            WithFolder(dir =>
            {
                var start = new DateTime(2030, 1, 1, 12, 0, 0, DateTimeKind.Utc);
                Func<UpdateBench, double, string> after = (b, hours) =>
                {
                    b.Up += TimeSpan.FromMinutes(5); b.Now = start.AddHours(hours);
                    for (int i = 0; i < 3; i++) { b.U.Tick(); b.Settled(); }
                    return b.Did;
                };
                using (var b = new UpdateBench(dir, UpdateMode.Install))
                {
                    b.Serves(app120, "sha256:" + Sha(app120)); b.Restart = false;
                    Eq("", after(b, 0) + after(b, 30), "it waits quietly");
                }
                using (var b = new UpdateBench(dir, UpdateMode.Install))
                {
                    b.Serves(app120, "sha256:" + Sha(app120)); b.Restart = false; b.Tell = false;
                    Eq("", after(b, 47) + after(b, 49), "two days, but a game is in front");
                    b.Tell = true;
                    Eq("waits 1.2.0 ", after(b, 50), "told, counted across restarts");
                    Eq("waits 1.2.0 ", after(b, 200), "once");
                    b.Restart = true;
                    Eq("waits 1.2.0 guard leave ", after(b, 201), "and still installed when it can be");
                }
            });
            Bench(UpdateMode.Install, b =>
            {
                Ready(b);
                b.Now = b.Now.AddDays(3); b.U.Tick(); b.Settled();
                Eq("Ready waits 1.2.0 ", b.U.View.Step + " " + b.Did, "also when it is downloaded already");
            });
        }

        static void UpdateAsBackup()
        {
            Eq("C:\\x\\App.exe C:\\x\\App.exe", UpdateFiles.RealExe("C:\\x\\App.exe") + " " + UpdateFiles.RealExe("C:\\x\\App.update-old.exe"), "the app's own name");
            Eq("\"C:\\x\\App.exe\"", Settings.RunCommand("C:\\x\\App.update-old.exe"), "what starts with Windows is never the backup");
            WithFolder(dir =>
            {
                var f = Placed(dir, app120);
                File.WriteAllBytes(f.Old, app110);
                File.WriteAllText(f.PlanFile, PlanOf(false, false));
                string did = "";
                var todo = new System.Collections.Concurrent.ConcurrentQueue<Action>();
                var up = TimeSpan.Zero;
                using (var u = new Updates(UpdateFiles.Of(f.Old, Path.Combine(dir, "data")), dir, new Version(1, 1, 0), todo.Enqueue))
                {
                    u.Uptime = () => up; u.Tell += (what, v) => did += what + " " + v; u.MayTell = () => true;
                    u.Begin(true);
                    Until(() => { Action a; if (todo.TryDequeue(out a)) a(); u.Tick(); return did != ""; }, 3000);
                    Eq("failed 1.2.0 Failed", did + " " + u.View.Step, "the user is told");
                    for (int i = 0; i < 10; i++) { up += TimeSpan.FromMinutes(1); u.Tick(); Thread.Sleep(20); Action a; if (todo.TryDequeue(out a)) a(); }
                    Eq(true, File.Exists(f.Old) && File.ReadAllText(f.PlanFile).Contains("Good=0"), "the broken version is not taken for a good one, and the backup stays");
                }
            });
        }

        static void UpdateSwitchOff()
        {
            Bench(UpdateMode.Tell, b =>
            {
                b.Serves(app120, "sha256:" + Sha(app120));
                b.U.Look(true); b.Settled();
                b.Web.Answer = null;
                b.U.Install(true);
                Eq(true, Until(() => b.Web.Count == 2, 4000), "on its way");
                Net.Switch(false);
                Eq("Offline My App.exe", b.Settled() + " " + In(b.Dir), "switching the internet off ends the download");
                using (var l = b.Files.Lock()) Eq(true, l != null, "and lets go");
            });
        }

        static void UpdateAfterTrial()
        {
            WithFolder(dir =>
            {
                // Taken back: said once, not tried again by itself
                using (var b = new UpdateBench(dir, UpdateMode.Install))
                {
                    b.Up = TimeSpan.FromMinutes(5);
                    b.Serves(app120, "sha256:" + Sha(app120));
                    b.U.Look(true); b.Settled();
                    File.WriteAllBytes(b.Files.Old, app110);
                    File.WriteAllText(b.Files.PlanFile, PlanOf(false, true));
                    b.U.Begin(); b.PumpUntil(() => b.U.View.Step == UpdateStep.Failed);
                    Eq("Failed 1.2.0", b.U.View.Step + " " + b.U.View.Version, "known after the start");
                    for (int i = 0; i < 3; i++) { b.U.Tick(); b.Pump(20); }
                    Eq("back 1.2.0  1", b.Did + " " + b.Web.Count, "one notice, no second try");
                    b.Up += TimeSpan.FromSeconds(10); b.U.Tick(); b.PumpUntil(() => !File.Exists(b.Files.PlanFile));
                    Eq("My App.exe", In(dir), "cleaned up");
                    b.U.Install(true); b.Settled();
                    Eq("back 1.2.0 guard leave ", b.Did, "by hand it may be tried again");
                }
            });
            WithFolder(dir =>
            {
                // The new version itself, its guard played by the lock
                using (var b = new UpdateBench(dir))
                {
                    File.WriteAllBytes(b.Files.Exe, app120);
                    File.WriteAllBytes(b.Files.Old, app110);
                    File.WriteAllText(b.Files.PlanFile, PlanOf(false, false));
                    using (b.Files.Lock())
                    {
                        b.U.Begin(); b.PumpUntil(() => b.U.OnTrial);
                        b.Up = TimeSpan.FromSeconds(50); b.U.Tick(); b.Pump(100);
                        Eq(false, File.ReadAllText(b.Files.PlanFile).Contains("Good=1"), "not good before a minute");
                        b.Up = TimeSpan.FromSeconds(61); b.U.Tick(); b.PumpUntil(() => b.U.Cleaning);
                        Eq("True True", File.ReadAllText(b.Files.PlanFile).Contains("Good=1") + " " + File.Exists(b.Files.Old), "good after it; the backup is the guard's program until it ends");
                        b.Up += TimeSpan.FromSeconds(4); b.U.Tick(); b.PumpUntil(() => b.U.Cleaning);
                        Eq(true, File.Exists(b.Files.Old), "still there");
                    }
                    b.Up += TimeSpan.FromSeconds(6); b.U.Tick(); b.PumpUntil(() => !File.Exists(b.Files.PlanFile));
                    Eq("My App.exe 1.2.0", In(dir) + " " + Which(b.Files), "then it goes");
                }
            });
        }

        // ------------------------------------------------------------------ settings

        static void UpdateSettings()
        {
            Eq(UpdateMode.Tell, Settings.Parse("").Updates, "told unless chosen otherwise");
            foreach (UpdateMode m in Enum.GetValues(typeof(UpdateMode))) Eq(m, Settings.Parse(new Settings { Updates = m }.Serialize()).Updates, "kept: " + m);
            Eq(UpdateMode.Tell, Settings.Parse("Updates=7").Updates, "nonsense");
            Eq(UpdateMode.Off, Ui.SettingsProcess.Reset(new Settings { Updates = UpdateMode.Off }).Updates, "a reset does not switch it on again");
            var v = UpdateView.Parse(new UpdateView { Step = UpdateStep.PageOnly, Version = "1.2.0", Offer = true }.Text());
            Eq("PageOnly 1.2.0 True False", v.Step + " " + v.Version + " " + v.Offer + " " + v.CanInstall, "sent to the window");
            foreach (UpdateStep s in Enum.GetValues(typeof(UpdateStep))) Eq(false, new UpdateView { Step = s, Version = "1.2.0" }.Say().StartsWith("upd."), "a text for " + s);
        }

        static void UpdateWindow()
        {
            Exception error = null;
            var th = new Thread(() =>
            {
                try
                {
                    var app = new WindowApp { Settings = new Settings() };
                    var w = new Ui.SettingsWindow(app);      // never shown
                    w.ShowPage("updates");
                    Eq("True True", w.Says(Lang.T("upd.none")) + " " + (w.Press(Lang.T("upd.install")) == null), "nothing found: no buttons for it");
                    w.Press(Lang.T("upd.look")).RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    app.Say(new UpdateView { Step = UpdateStep.Looking });
                    Idle(w);
                    Eq("look  False", app.Asked + " " + w.Press(Lang.T("upd.look")).IsEnabled, "asked once");
                    app.Say(new UpdateView { Step = UpdateStep.Found, Version = "1.2.0", Offer = true, CanInstall = true });
                    Idle(w);
                    Eq("True True True True", w.Says(Lang.T("upd.found", "1.2.0")) + " " + (w.Press(Lang.T("upd.install")) != null) + " " + (w.Press(Lang.T("upd.page")) != null) + " " + (w.Press(Lang.T("upd.skip")) != null), "found");
                    app.Say(new UpdateView { Step = UpdateStep.PageOnly, Version = "1.2.0", Offer = true });
                    Idle(w);
                    Eq("True True", (w.Press(Lang.T("upd.install")) == null) + " " + (w.Press(Lang.T("upd.page")) != null), "only the page");
                    w.Close();
                }
                catch (Exception ex) { error = ex; }
            });
            th.SetApartmentState(ApartmentState.STA);
            th.Start(); th.Join();
            Eq(null, error == null ? null : error.ToString(), "the window is made");
        }

        static void Idle(System.Windows.Threading.DispatcherObject w) { w.Dispatcher.Invoke(new Action(() => { }), System.Windows.Threading.DispatcherPriority.ApplicationIdle); }

        static void UpdateReminders()
        {
            WithFolder(dir =>
            {
                using (var s = new ReminderService(dir, () => new SystemAlarm(), a => a()))
                {
                    Eq(false, TrayApp.RingsSoon(s), "reminders switched off");
                    s.Switch(true);
                    Until(() => !s.Engine.Loading, 4000);
                    Eq(false, TrayApp.RingsSoon(s), "none");
                    s.Engine.Add("a", DateTime.UtcNow.AddHours(1));
                    Eq(false, TrayApp.RingsSoon(s), "in an hour");
                    var set = new Settings();
                    Eq(false, TrayApp.Loses(false, set, s, null, null), "nothing to lose");
                    Eq(true, TrayApp.Loses(true, set, s, null, null), "a pause");
                    var q = new QuickService();       // as for pictures: touches nothing
                    q.FakeAwake(30, TimeSpan.FromMinutes(30));
                    Eq(true, TrayApp.Loses(false, set, s, q, null), "keep awake");
                    set.SetPage("clipboard", true);
                    using (var c = Clipper(Path.Combine(dir, "clip"), new FakeClipboard()))
                    {
                        c.Apply(true, false, true);
                        Eq(false, TrayApp.Loses(false, set, s, null, c), "an empty clipboard list");
                        c.History.Add(ClipData.OfText("x"), DateTime.UtcNow);
                        Eq(true, TrayApp.Loses(false, set, s, null, c), "one that is not kept");
                        set.ClipboardKeep = true;
                        Eq(false, TrayApp.Loses(false, set, s, null, c), "one that is");
                    }
                    s.Engine.StartTimer(TimeSpan.FromHours(5));
                    Eq(true, TrayApp.RingsSoon(s), "a running timer");
                }
            });
        }
    }
}
