using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace BetterNotifications
{
    enum UpdateMode { Tell, Install, Off }

    enum UpdateStep { None, Looking, Newest, Found, PageOnly, Skipped, Loading, Ready, Restarting, Offline, NoAnswer, Folder, Bad, Failed, Busy }

    /// <summary>What the settings window shows of the updates; also travels there as text.</summary>
    sealed class UpdateView
    {
        public UpdateStep Step;
        public string Version = "";     // the new one, or empty
        public bool Offer, CanInstall;  // the buttons for it

        public bool Working { get { return Step == UpdateStep.Looking || Step == UpdateStep.Loading || Step == UpdateStep.Restarting; } }
        public string Say() { return Lang.T("upd." + Step.ToString().ToLowerInvariant(), Version); }
        public string Text() { return (int)Step + "|" + Version + "|" + (Offer ? "1" : "0") + "|" + (CanInstall ? "1" : "0"); }
        public static UpdateView Parse(string s)
        {
            var p = s.Split('|');
            return new UpdateView { Step = (UpdateStep)int.Parse(p[0]), Version = p[1], Offer = p[2] == "1", CanInstall = p[3] == "1" };
        }
    }

    /// <summary>A version on the release page. The addresses are made here and never taken from an answer or a file.</summary>
    sealed class Release
    {
        public const string Latest = "https://api.github.com/repos/yusufrecepogluDev/better-notifications/releases/latest";
        public const string Asset = "BetterNotifications.exe";
        public const int MostBytes = 64 << 20;

        public Version Version;
        public int Size;
        public string Sha256;       // null: GitHub gave none, so the file could not be checked and is not taken

        public bool CanInstall { get { return Sha256 != null; } }
        public string Page { get { return TrayApp.Url + "/releases/tag/v" + Version; } }
        public string Download { get { return DownloadOf(Version); } }
        static string DownloadOf(Version v) { return TrayApp.Url + "/releases/download/v" + v + "/" + Asset; }

        public static Version ParseVersion(string s)
        {
            var m = Regex.Match(s ?? "", @"\Av?([0-9]{1,5})\.([0-9]{1,5})\.([0-9]{1,5})\z");
            return m.Success ? new Version(Number(m, 1), Number(m, 2), Number(m, 3)) : null;
        }
        static int Number(Match m, int i) { return int.Parse(m.Groups[i].Value, CultureInfo.InvariantCulture); }

        static string ShaOf(string digest)
        {
            var m = Regex.Match(digest ?? "", @"\Asha256:([0-9a-fA-F]{64})\z");
            return m.Success ? m.Groups[1].Value.ToLowerInvariant() : null;
        }

        /// <returns>null: not a finished release with our file, or the answer makes no sense (then "understood" is false)</returns>
        public static Release Parse(string json, out bool understood)
        {
            var o = Json.Parse(json);
            var v = ParseVersion(Json.Str(o, "tag_name"));
            understood = v != null;
            if (v == null || Json.Flag(o, true, "draft") || Json.Flag(o, true, "prerelease")) return null;
            foreach (var a in Json.List(o, "assets"))
            {
                if (Json.Str(a, "name") != Asset) continue;
                var r = new Release { Version = v, Size = Json.Int(a, 0, "size"), Sha256 = ShaOf(Json.Str(a, "digest")) };
                // An address or size we do not expect: then only the page is offered
                if (r.Size <= 0 || r.Size > MostBytes || Json.Str(a, "browser_download_url") != r.Download) r.Sha256 = null;
                return r;
            }
            return null;
        }

        /// <summary>The only other place a download may come from: where GitHub keeps the files.</summary>
        public static bool MayFollow(string to)
        {
            Uri u;
            return Uri.TryCreate(to, UriKind.Absolute, out u) && u.Scheme == "https" && u.IsDefaultPort && u.UserInfo.Length == 0
                && u.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>What has to be known at the next start. Nothing in it is about the user.</summary>
    sealed class UpdateMemory
    {
        public DateTime Checked;        // UTC
        public string Skip = "", Told = "", Failed = "";
        public Release Found;
        public DateTime Since;          // UTC, when that one was first seen
        readonly string file;

        public UpdateMemory(string folder)
        {
            file = Path.Combine(folder, "update.ini");
            try
            {
                if (!File.Exists(file)) return;
                Version v = null; int size = 0; string sha = null;
                foreach (var raw in File.ReadAllLines(file, Encoding.UTF8))
                {
                    int eq = raw.IndexOf('=');
                    if (eq <= 0) continue;
                    string x = raw.Substring(eq + 1).Trim();
                    switch (raw.Substring(0, eq))
                    {
                        case "Checked": long t; if (long.TryParse(x, NumberStyles.None, CultureInfo.InvariantCulture, out t) && t <= DateTime.MaxValue.Ticks) Checked = new DateTime(t, DateTimeKind.Utc); break;
                        case "Since": if (long.TryParse(x, NumberStyles.None, CultureInfo.InvariantCulture, out t) && t <= DateTime.MaxValue.Ticks) Since = new DateTime(t, DateTimeKind.Utc); break;
                        case "Skip": Skip = x; break;
                        case "Told": Told = x; break;
                        case "Failed": Failed = x; break;
                        case "Version": v = Release.ParseVersion(x); break;
                        case "Size": int.TryParse(x, NumberStyles.None, CultureInfo.InvariantCulture, out size); break;
                        case "Sha256": if (Regex.IsMatch(x, @"\A[0-9a-f]{64}\z")) sha = x; break;
                    }
                }
                if (v != null) Found = new Release { Version = v, Size = size, Sha256 = size > 0 && size <= Release.MostBytes ? sha : null };
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        public void Save()
        {
            var s = "Checked=" + Checked.Ticks.ToString(CultureInfo.InvariantCulture) + "\r\nSkip=" + Skip + "\r\nTold=" + Told + "\r\nFailed=" + Failed + "\r\n";
            if (Found != null) s += "Version=" + Found.Version + "\r\nSize=" + Found.Size.ToString(CultureInfo.InvariantCulture) + "\r\nSha256=" + Found.Sha256 + "\r\nSince=" + Since.Ticks.ToString(CultureInfo.InvariantCulture) + "\r\n";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.WriteAllText(file + ".tmp", s, new UTF8Encoding(false));
                if (File.Exists(file)) File.Replace(file + ".tmp", file, null); else File.Move(file + ".tmp", file);
            }
            catch (IOException ex) { Log.Write("The update file could not be saved: " + ex.GetType().Name); }
            catch (UnauthorizedAccessException ex) { Log.Write("The update file could not be saved: " + ex.GetType().Name); }
        }
    }

    /// <summary>
    /// Looks for a new version once a day and, if wanted, puts it in place. UI thread only; has no timer of its own (see Tick).
    ///
    /// A download is used only if its size and SHA-256 are those GitHub's API gave over HTTPS, and it is this app in the promised version.
    /// That protects against a damaged or cut off download, another file on the way or on the file server, an older version, and a wrong
    /// address. It does not protect against somebody who can publish releases in the project's GitHub account, or against GitHub itself:
    /// they would give a matching SHA-256 as well. Only a code signature with a key kept elsewhere could, and the app has none.
    /// </summary>
    sealed class Updates : IDisposable
    {
        public static readonly TimeSpan First = TimeSpan.FromMinutes(4), Patience = TimeSpan.FromDays(2), Every = TimeSpan.FromHours(24), Trial = TimeSpan.FromMinutes(1);
        const string Agent = "BetterNotifications";     // GitHub refuses requests without one; no version, nothing about the computer

        readonly UpdateFiles files;
        readonly UpdateMemory memory;
        readonly Version mine;
        readonly Action<Action> post;
        readonly CancellationTokenSource gone = new CancellationTokenSource();
        static readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();

        internal Func<DateTime> Now = () => DateTime.UtcNow;
        internal Func<TimeSpan> Uptime = () => clock.Elapsed;       // of the app
        internal Func<bool> Online = System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable;
        internal Func<UpdatePlan, bool> Guard;      // leaves the guard behind; the tests start none
        /// <summary>Whether a notice may come now; whether the app may restart now (true: the user asked for it).</summary>
        public Func<bool> MayTell = () => false;
        public Func<bool, bool> MayRestart = byHand => false;

        public event Action Changed;
        /// <summary>One notice: "found", "waits" or "failed", as in the texts, and the version.</summary>
        public event Action<string, string> Tell;
        /// <summary>Everything is ready: the app leaves its normal way now.</summary>
        public event Action Leave;
        /// <summary>Something the user asked for did not work, and the reason is on the settings page.</summary>
        public event Action Trouble;

        public UpdateMode Mode;
        UpdateStep step;
        string about = "";              // the version the step is about, if it is not the one found
        bool byHand;
        IDisposable hold;               // from the download until the guard has taken over
        Release staged;
        UpdatePlan plan;                // of the one that is staged
        TimeSpan askAt;                 // whether there is a network is asked once a minute at most, and not on this thread
        string cannot = "";             // could not be installed by itself: told instead
        TimeSpan again;                 // earliest next try by itself
        UpdatePlan trial;
        TimeSpan? goodAt, cleanAt;
        int cleans;
        string failedNow;               // to be told

        public Updates(UpdateFiles files, string folder, Version mine, Action<Action> post)
        {
            this.files = files; this.post = post;
            this.mine = new Version(mine.Major, mine.Minor, mine.Build);
            memory = new UpdateMemory(folder);
            Guard = p => files.StartGuard(p, true);
            if (memory.Found != null && memory.Found.Version <= this.mine) memory.Found = null;
            step = Resting();
        }

        /// <summary>The version that is offered, or null.</summary>
        public Release Offer { get { return memory.Found != null && memory.Found.Version.ToString() != memory.Skip ? memory.Found : null; } }

        public UpdateView View
        {
            get
            {
                var r = Offer;
                return new UpdateView { Step = step, Version = about.Length > 0 ? about : memory.Found != null ? memory.Found.Version.ToString() : "", Offer = r != null, CanInstall = r != null && r.CanInstall };
            }
        }

        UpdateStep Resting()
        {
            if (memory.Found == null) return memory.Checked == default(DateTime) ? UpdateStep.None : UpdateStep.Newest;
            return Offer == null ? UpdateStep.Skipped : Offer.CanInstall ? UpdateStep.Found : UpdateStep.PageOnly;
        }

        void Go(UpdateStep to, string version = "")
        {
            step = to; about = version;
            var h = Changed; if (h != null) h();
        }

        bool Working { get { return View.Working; } }
        internal bool Asking { get; private set; }
        internal bool OnTrial { get { return goodAt.HasValue; } }
        internal bool Cleaning { get { return cleanAt.HasValue; } }      // a try is still to come

        // ------------------------------------------------------------------ after a start

        /// <summary>Is this version on trial, or was one taken back? The files are read on a worker thread.</summary>
        /// <param name="back">the guard started this one after taking the new one back</param>
        public void Begin(bool back = false)
        {
            Task.Run(() =>
            {
                UpdatePlan plan;
                var found = files.Look(out plan, back);
                if (found == UpdateFound.None) return;
                // The sign says that the app's messages are being dealt with, so it is given only after a round through them
                if (found == UpdateFound.Trial) post(() => { trial = plan; goodAt = Uptime() + Trial; Task.Run(() => files.Up(plan)); });
                else post(() =>
                {
                    cleanAt = Uptime() + TimeSpan.FromSeconds(found == UpdateFound.Failed ? 5 : 60);
                    if (found != UpdateFound.Failed) return;
                    memory.Failed = failedNow = plan.To;
                    memory.Save();
                    if (!Working) Go(UpdateStep.Failed, plan.To);
                });
            });
        }

        void Settle()
        {
            var now = Uptime();
            if (goodAt.HasValue && now >= goodAt.Value)
            {
                goodAt = null;
                var p = trial;
                Task.Run(() => { files.Good(p); post(() => cleanAt = Uptime() + TimeSpan.FromSeconds(3)); });
            }
            if (cleanAt.HasValue && now >= cleanAt.Value && hold == null)
            {
                cleanAt = null;
                if (++cleans <= 20) Task.Run(() => { if (!files.Clean()) post(() => cleanAt = Uptime() + TimeSpan.FromSeconds(5)); });      // else at the next start
            }
        }

        // ------------------------------------------------------------------ now and then

        /// <summary>Called every second or two by a timer that runs anyway.</summary>
        public void Tick()
        {
            Settle();
            if (failedNow != null && MayTell()) { var v = failedNow; failedNow = null; Say("failed", v); }
            if (WaitsLong)
            {
                memory.Told = Offer.Version.ToString();
                memory.Save();
                Say("waits", memory.Told);
            }
            if (staged != null)
            {
                if (step != UpdateStep.Ready) return;
                if (!StillWanted) Rest(); else if (MayRestart(byHand)) Finish();
                return;
            }
            if (Mode == UpdateMode.Off || Uptime() < First || Working || Asking) return;
            if (Due && Net.Enabled && Uptime() >= askAt)
            {
                askAt = Uptime() + TimeSpan.FromMinutes(1);
                Asking = true;
                Task.Run(Online).ContinueWith(t => post(() =>
                {
                    Asking = false;
                    if (t.Status == TaskStatus.RanToCompletion && t.Result && Mode != UpdateMode.Off && Due && staged == null) Look(false);
                }));
                return;
            }
            var r = Offer;
            if (r == null) return;
            string name = r.Version.ToString();
            if (Mode == UpdateMode.Install && r.CanInstall && memory.Failed != name && (cannot != name || memory.Told == name))
            {
                if (Uptime() >= again && Net.Enabled && MayRestart(false)) Install(false);
            }
            else if (memory.Told != name && memory.Failed != name && MayTell())
            {
                memory.Told = name;
                memory.Save();
                Say("found", name);
            }
        }

        /// <summary>By themselves, but the quiet moment has not come for days, over restarts too: said once, and it goes on waiting.</summary>
        bool WaitsLong
        {
            get
            {
                var r = Offer;
                if (Mode != UpdateMode.Install || Uptime() < First || Working || r == null || !r.CanInstall || Now() - memory.Since < Patience) return false;
                string name = r.Version.ToString();
                return memory.Told != name && memory.Failed != name && cannot != name && !MayRestart(false) && MayTell();
            }
        }

        /// <summary>What was downloaded by itself is for "by themselves" only: the choice may have changed since.</summary>
        bool StillWanted { get { return byHand || Mode == UpdateMode.Install; } }

        void Rest() { LetGo(); Go(Resting()); }

        void Say(string what, string version) { var h = Tell; if (h != null) h(what, version); }

        /// <summary>A day has passed, or the clock was set back.</summary>
        bool Due { get { var now = Now(); return now - memory.Checked >= Every || memory.Checked > now; } }

        // ------------------------------------------------------------------ looking

        /// <param name="asked">by the user, now: then a skipped version counts again</param>
        public void Look(bool asked)
        {
            if (Working || staged != null) return;
            if (!Net.Enabled) { if (asked) Go(UpdateStep.Offline); return; }
            memory.Checked = Now();     // before the answer: one that fails is not repeated either
            memory.Save();
            Go(UpdateStep.Looking);
            Ask(new NetRequest { Url = Release.Latest, Agent = Agent, StepMs = 15000, TotalMs = 30000 }).ContinueWith(t => post(() =>
            {
                if (gone.IsCancellationRequested) return;
                bool understood = false;
                Release r = null;
                if (!t.IsFaulted && !t.IsCanceled && t.Result.Status == 200) r = Release.Parse(Encoding.UTF8.GetString(t.Result.Body ?? new byte[0]), out understood);
                if (!understood) { Go(WhyNot(t)); return; }
                var before = memory.Found;
                memory.Found = r != null && r.Version > mine ? r : null;
                if (memory.Found != null && (before == null || before.Version != r.Version)) memory.Since = Now();
                if (asked) memory.Skip = "";
                memory.Save();
                Go(Resting());
            }));
        }

        async Task<NetAnswer> Ask(NetRequest r) { return await Net.Send(r, gone.Token).ConfigureAwait(false); }

        static UpdateStep WhyNot(Task t)
        {
            var ex = t.Exception == null ? null : t.Exception.GetBaseException();
            if (t.IsCanceled || ex is OperationCanceledException) return UpdateStep.Offline;
            if (ex is BadUpdate) return UpdateStep.Bad;
            if (ex is WebException || ex is TimeoutException || ex is InvalidDataException || ex == null) return UpdateStep.NoAnswer;
            if (ex is IOException || ex is UnauthorizedAccessException) return UpdateStep.Folder;
            Log.Write("Update: " + Log.Describe(ex));
            return UpdateStep.NoAnswer;
        }

        public void Skip()
        {
            if (Offer == null || Working) return;
            if (staged != null) LetGo();
            memory.Skip = Offer.Version.ToString();
            memory.Save();
            Go(Resting());
        }

        // ------------------------------------------------------------------ installing

        sealed class BadUpdate : Exception { }

        public void Install(bool asked)
        {
            var r = Offer;
            if (r == null || !r.CanInstall || Working) return;
            if (staged != null) { byHand |= asked; if (MayRestart(byHand)) Finish(); return; }      // it waits for a quiet moment
            byHand = asked;
            if (!Net.Enabled) { Trouble_(UpdateStep.Offline); return; }
            hold = files.Lock();
            if (hold == null) { Trouble_(UpdateStep.Busy); return; }
            Go(UpdateStep.Loading);
            Task.Run(async () =>
            {
                // Leftovers of an earlier try are ours to delete: we hold the lock
                if (!files.CleanHeld()) throw new UnauthorizedAccessException();
                var p = files.Begin(mine, r.Version, r.Sha256);
                if (!files.CanWrite()) throw new UnauthorizedAccessException();
                var data = await Fetch(r).ConfigureAwait(false);
                if (data == null || data.Length != r.Size || !files.Stage(data, r.Size, r.Sha256, r.Version)) throw new BadUpdate();
                return p;
            }).ContinueWith(t => post(() =>
            {
                if (gone.IsCancellationRequested) return;       // Dispose has let go of everything
                if (t.IsFaulted || t.IsCanceled) { LetGo(); Trouble_(WhyNot(t)); return; }
                staged = r;
                plan = t.Result;
                if (!StillWanted) { Rest(); return; }
                Go(UpdateStep.Ready);
                if (MayRestart(byHand)) Finish();
            }));
        }

        /// <summary>From GitHub, or from the one place it sends us to: Net follows nothing by itself.</summary>
        async Task<byte[]> Fetch(Release r)
        {
            var a = await Ask(Part(r.Download, r.Size)).ConfigureAwait(false);
            if (a.Status >= 300 && a.Status < 400)
            {
                if (!Release.MayFollow(a.To)) throw new BadUpdate();
                a = await Ask(Part(a.To, r.Size)).ConfigureAwait(false);        // a second one is refused, like any other status
            }
            if (a.Status != 200) throw new WebException("status");
            return a.Body;
        }

        static NetRequest Part(string url, int size) { return new NetRequest { Url = url, Agent = Agent, StepMs = 20000, TotalMs = 600000, MaxBytes = size }; }

        void Finish()
        {
            var r = staged;
            var p = plan;
            Go(UpdateStep.Restarting);
            Task.Run(() => { if (!files.Prepare(p)) throw new BadUpdate(); return Guard(p); }).ContinueWith(t => post(() =>
            {
                if (gone.IsCancellationRequested) return;
                if (t.IsFaulted || !t.Result) { LetGo(); Trouble_(t.IsFaulted ? WhyNot(t) : UpdateStep.Folder); return; }
                staged = null;
                Log.Write("Leaving for version " + r.Version + ".");
                var h = Leave; if (h != null) h();        // the lock stays until this process has ended
            }));
        }

        void LetGo()
        {
            staged = null;
            files.CleanHeld();
            if (hold != null) hold.Dispose();
            hold = null;
        }

        void Trouble_(UpdateStep why)
        {
            again = Uptime() + Every;
            Log.Write("Update not installed: " + why);
            Go(why);
            if (byHand) { var h = Trouble; if (h != null) h(); }
            else if ((why == UpdateStep.Folder || why == UpdateStep.Bad) && Offer != null) cannot = Offer.Version.ToString();
        }

        public void Dispose()
        {
            if (gone.IsCancellationRequested) return;
            gone.Cancel();
            if (step == UpdateStep.Ready) LetGo();      // in the middle of a download the next start cleans up
        }
    }
}
