using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace BetterNotifications
{
    enum WallEvery { Off, Hour, Day }

    /// <summary>What Windows says about the desktop picture.</summary>
    sealed class WallState
    {
        public string[] Screens = new string[0];       // the names Windows has for them, from left to right; only those that are there
        public string[] Pictures = new string[0];      // of each; empty: none
        public int Fit;                                // DESKTOP_WALLPAPER_POSITION

        public bool Has(string screen) { return Array.IndexOf(Screens, screen) >= 0; }

        /// <param name="screen">null: all of them</param>
        public bool Shows(string screen, string path)
        {
            bool any = false;
            for (int i = 0; i < Screens.Length; i++)
            {
                if (screen != null && Screens[i] != screen) continue;
                if (!string.Equals(Pictures[i], path, StringComparison.OrdinalIgnoreCase)) return false;
                any = true;
            }
            return any;
        }
    }

    /// <summary>The desktop picture as Windows keeps it; tests have one of their own. Not for the UI thread: it can take a second.</summary>
    interface IWallDesktop
    {
        WallState Read();
        /// <param name="screen">null: all</param>
        void Set(string screen, string path);
        void SetFit(int fit);
    }

    /// <summary>
    /// The page "wallpaper" as the app holds it: a folder of pictures on this PC, one of them on the desktop, the one before,
    /// and, only if it was switched on, another one every hour or day. Files are only read. UI thread only; the disk and
    /// Windows are asked elsewhere, and a silent one is not waited for longer than Patience.
    /// </summary>
    sealed class WallpaperService : IDisposable
    {
        public static WallpaperService Current;
        public const int MostFiles = 5000, Kept = 18, Patience = 15000, Fill = 4, Fit = 3, Span = 5;
        const int Tries = 12, Often = 60000, Seldom = 600000;
        static readonly string[] Endings = { ".jpg", ".jpeg", ".png", ".bmp", ".webp" };
        internal static int Settle = 200;      // ms between two looks at whether Windows has taken it

        readonly Action<Action> post;
        readonly Func<IWallDesktop> desktop;
        readonly Action<string, Action<string>> pick;
        readonly Lane files, desk;
        readonly JsonFile store;
        readonly Random random = new Random();
        internal Func<DateTime> UtcNow = () => DateTime.UtcNow;
        internal Func<bool> Game = Native.IsFullscreenForeground;
        internal Func<string, int, int, Bitmap> Reader = (path, w, h) => { Size full; return PictureReader.Load(path, w, h, true, out full); };

        // kept in wallpaper.json
        string folder;                             // null: the user's own Pictures folder
        string screen;                             // null: all
        WallEvery every;
        DateTime last;                             // UTC, of the last change
        HashSet<string> shown = NewSet();          // names that had their turn in this round
        Dictionary<string, string> before = new Dictionary<string, string>();      // picture by screen
        volatile object snapshot;                  // what goes to the file, from whichever thread writes it
        bool touched, disposed, on, sure, opened;

        System.Windows.Forms.Timer timer;
        DateTime notBefore;                        // a change that failed is not tried again at once
        volatile int turn;                         // counts up when a change on its own is no longer wanted
        bool turning, picking, reading, listing;
        int listed, asked, working;
        bool busy;
        WallState now;
        string[] list;
        string trouble;                            // key of a text, about the folder

        sealed class Thumb { public Bitmap Picture; public bool Loading; public int Used; }
        readonly Dictionary<string, Thumb> thumbs = new Dictionary<string, Thumb>(StringComparer.OrdinalIgnoreCase);
        volatile HashSet<string> wanted = NewSet();
        int thumbW, thumbH, uses;

        public event Action Changed;
        /// <summary>Something to say for a moment: key of a text.</summary>
        public event Action<string> Said;

        static HashSet<string> NewSet() { return new HashSet<string>(StringComparer.OrdinalIgnoreCase); }

        /// <param name="dir">where the choices are kept; null: nowhere</param>
        /// <param name="pick">asks the user for a folder, from the one given; answers null if there was no choice, from any thread</param>
        public WallpaperService(string dir, Action<Action> post, Func<IWallDesktop> desktop = null, Action<string, Action<string>> pick = null, Action<Action> work = null)
        {
            this.post = post;
            this.desktop = desktop ?? (() => new WallDesktop());
            this.pick = pick ?? FolderPicker.Ask;
            files = new Lane(work); desk = new Lane(work);
            snapshot = Snapshot();
            if (dir == null) return;
            store = new JsonFile(dir, "wallpaper.json", () => snapshot);
            bool late = false;
            store.Load((d, take) =>
            {
                if (take && late) post(() => { if (!touched && !disposed) { Take(d); Apply(on, sure); Raise(); } });
                else if (take) Take(d);
                return true;
            });
            late = true;
        }

        // ------------------------------------------------------------------ what the page shows

        public string Folder { get { return folder ?? Environment.GetFolderPath(Environment.SpecialFolder.MyPictures); } }
        public WallEvery Every { get { return every; } }
        /// <summary>What Windows says; null until it has answered.</summary>
        public WallState Now { get { return now; } }
        /// <summary>Which screen is changed; null: all. One that is not there now counts as all, but is not forgotten.</summary>
        public string Screen { get { return screen != null && now != null && now.Has(screen) ? screen : null; } }
        /// <summary>The pictures of the folder; null until both the folder and Windows have answered.</summary>
        public string[] Files { get { return listing || reading ? null : list; } }
        public bool Loading { get { return listing || reading; } }
        public string Trouble { get { return Loading ? null : trouble; } }
        public bool CanGoBack { get { return before.Values.Any(p => p.Length > 0); } }
        /// <summary>Something is awaited: call Watch now and then.</summary>
        public bool Waiting { get { return Loading || busy || thumbs.Values.Any(t => t.Loading); } }

        public Bitmap Preview(string path) { Thumb t; return thumbs.TryGetValue(path, out t) ? t.Picture : null; }
        /// <summary>It was tried and cannot be shown: too large, broken, or of a kind this Windows cannot read.</summary>
        public bool Bad(string path) { Thumb t; return thumbs.TryGetValue(path, out t) && !t.Loading && t.Picture == null; }

        /// <summary>What is on the desktop is marked; with all screens chosen, what is on any of them.</summary>
        public bool IsPresent(string path)
        {
            if (now == null) return false;
            for (int i = 0; i < now.Screens.Length; i++)
                if ((Screen == null || now.Screens[i] == Screen) && string.Equals(now.Pictures[i], path, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        // ------------------------------------------------------------------ the page comes and goes

        public void Opened()
        {
            opened = true;
            ReadDesk();
            List();
        }

        /// <summary>Keeps nothing of the folder: neither names nor pictures.</summary>
        public void Closed()
        {
            opened = false;
            listed++; asked++;
            listing = reading = false;
            list = null;
            trouble = null;
            DropThumbs();
        }

        void DropThumbs()
        {
            wanted = NewSet();
            foreach (var t in thumbs.Values) if (t.Picture != null) t.Picture.Dispose();
            thumbs.Clear();
        }

        void ReadDesk()
        {
            int mine = ++asked;
            reading = true;
            if (!desk.Run(alive =>
            {
                WallState s = null;
                try { s = desktop().Read(); } catch (Exception ex) { Report("read", ex); }
                post(() =>
                {
                    if (mine != asked) return;
                    reading = false;
                    if (s != null) now = s;
                    Raise();
                });
            })) reading = false;
        }

        void List()
        {
            int mine = ++listed;
            string from = Folder;
            listing = true; list = null; trouble = null;
            if (files.Run(alive =>
            {
                string[] found = null;
                try { found = Find(from, alive); } catch (Exception ex) { Report("folder", ex); }
                post(() =>
                {
                    if (mine != listed) return;
                    listing = false;
                    list = found ?? new string[0];
                    trouble = found == null ? "wall.gone" : found.Length == 0 ? "wall.empty" : null;
                    Raise();
                });
            })) return;
            listing = false;
            trouble = "wall.slow";
        }

        /// <summary>The pictures right in the folder. What is only in the cloud is left out: showing it would download it.</summary>
        static string[] Find(string folder, Func<bool> alive)
        {
            var found = new List<string>();
            foreach (var f in new DirectoryInfo(folder).EnumerateFiles())
            {
                if (!alive() || found.Count >= MostFiles) break;
                if ((f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0 || PictureReader.InCloud(f.Attributes)) continue;
                if (Array.IndexOf(Endings, f.Extension.ToLowerInvariant()) >= 0) found.Add(f.FullName);
            }
            found.Sort((a, b) => StrCmpLogicalW(a, b));      // 2 before 10, as the Explorer does
            return found.ToArray();
        }

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)] static extern int StrCmpLogicalW(string a, string b);

        /// <summary>These are on screen now: what is missing is made, and what is in the queue for others is not.</summary>
        public void Want(string[] paths, int w, int h)
        {
            if (!opened) return;
            if (w != thumbW || h != thumbH) { DropThumbs(); thumbW = w; thumbH = h; }
            var want = NewSet();
            foreach (var p in paths) want.Add(p);
            wanted = want;
            uses++;
            foreach (var p in paths)
            {
                Thumb t;
                if (thumbs.TryGetValue(p, out t)) { t.Used = uses; continue; }
                t = new Thumb { Loading = true, Used = uses };
                thumbs[p] = t;
                string path = p;
                if (!files.Run(alive =>
                {
                    var picture = wanted.Contains(path) ? Reader(path, w, h) : null;
                    bool skipped = picture == null && !wanted.Contains(path);
                    post(() =>
                    {
                        Thumb mine;
                        if (!thumbs.TryGetValue(path, out mine) || mine != t || !t.Loading) { if (picture != null) picture.Dispose(); return; }
                        t.Loading = false;
                        t.Picture = picture;
                        if (skipped) thumbs.Remove(path);
                        if (wanted.Contains(path)) Raise();
                    });
                })) t.Loading = false;
            }
            foreach (var old in thumbs.Where(x => !want.Contains(x.Key) && !x.Value.Loading).OrderByDescending(x => x.Value.Used).Skip(Math.Max(0, Kept - want.Count)).ToArray())
            {
                if (old.Value.Picture != null) old.Value.Picture.Dispose();
                thumbs.Remove(old.Key);
            }
        }

        /// <summary>Gives up on what has been silent for too long.</summary>
        public void Watch()
        {
            bool news = false;
            if (files.Busy > Patience)
            {
                files.Abandon();
                listed++;
                if (listing) { listing = false; list = new string[0]; trouble = "wall.slow"; }
                foreach (var t in thumbs.Values) t.Loading = false;
                news = true;
            }
            if (desk.Busy > Patience)
            {
                desk.Abandon();
                asked++; working++; turn++;
                if (busy) Say("wall.slow.windows");
                reading = busy = turning = false;
                notBefore = UtcNow().AddMilliseconds(Seldom);
                news = true;
            }
            if (news) Raise();
        }

        // ------------------------------------------------------------------ changing it

        sealed class Outcome { public bool Ok; public WallState Before, After; public string Why = "wall.failed"; }

        /// <summary>By a click.</summary>
        public void Set(string path)
        {
            if (now != null && now.Shows(Screen, path)) return;
            string on = Screen;
            Do(d => { d.Set(on, path); return s => s.Shows(on, path); }, () => shown.Add(Path.GetFileName(path)), true);
        }

        /// <summary>What was there before the last change; once more brings the other back.</summary>
        public void GoBack()
        {
            var to = before.Where(x => x.Value.Length > 0).ToArray();
            if (to.Length == 0) return;
            Do(d =>
            {
                var s = d.Read();
                var here = to.Where(x => s.Has(x.Key)).ToArray();
                if (here.Length == 0 || !here.All(x => File.Exists(x.Value))) return null;
                if (here.Length == s.Screens.Length && here.All(x => x.Value == here[0].Value)) d.Set(null, here[0].Value);
                else foreach (var x in here) d.Set(x.Key, x.Value);
                return after => here.All(x => after.Shows(x.Key, x.Value));
            }, null, true, "wall.nobefore");
        }

        public void SetFit(int fit)
        {
            if (now != null && now.Fit == fit) return;
            Do(d => { d.SetFit(fit); return s => s.Fit == fit; }, null, false);
        }

        /// <summary>One at a time: more clicks meanwhile do nothing.</summary>
        /// <param name="act">does it, and says how to tell from what Windows says afterwards that it worked; null: it cannot be done</param>
        void Do(Func<IWallDesktop, Func<WallState, bool>> act, Action done, bool picture, string impossible = null)
        {
            if (busy) return;
            busy = true;
            turn++;                         // the user's hand comes first
            int mine = ++working;
            if (desk.Run(alive =>
            {
                var o = Try(act, impossible);
                post(() =>
                {
                    if (mine != working) return;
                    busy = false;
                    Took(o, picture);
                    if (o.Ok && done != null) done();
                    if (o.Ok && picture) { last = UtcNow(); Arm(); }
                    if (o.Ok) Save();
                    else Say(o.Why);
                    Raise();
                });
            })) return;
            busy = false;
            Say("wall.slow.windows");
        }

        /// <summary>Does it and reads it back. Not on the UI thread.</summary>
        Outcome Try(Func<IWallDesktop, Func<WallState, bool>> act, string impossible = null)
        {
            var o = new Outcome();
            try
            {
                var d = desktop();
                o.Before = d.Read();
                try
                {
                    var worked = act(d);
                    if (worked == null) { o.Why = impossible; return o; }
                    for (int i = 0; i < 4 && !o.Ok; i++)
                    {
                        if (i > 0) Thread.Sleep(Settle);
                        o.Ok = worked(o.After = d.Read());
                    }
                }
                catch (Exception ex) { Report("change", ex); o.After = d.Read(); }
            }
            catch (Exception ex) { Report("read", ex); }
            return o;
        }

        void Took(Outcome o, bool picture)
        {
            if (o.After != null) { now = o.After; asked++; reading = false; }       // newer than a look that was still on its way
            if (!o.Ok || !picture) return;
            before.Clear();
            for (int i = 0; i < o.Before.Screens.Length; i++) before[o.Before.Screens[i]] = o.Before.Pictures[i];
        }

        public void SetScreen(string to)
        {
            if (to == screen) return;
            screen = to; turn++;
            Save(); Raise();
        }

        /// <summary>Opens Windows's folder window.</summary>
        public void ChooseFolder()
        {
            if (picking) return;
            picking = true;
            pick(Folder, path => post(() =>
            {
                picking = false;
                if (path == null || disposed || string.Equals(path, Folder, StringComparison.OrdinalIgnoreCase)) return;
                folder = path; shown = NewSet(); notBefore = DateTime.MinValue; turn++;
                Save(); Arm();
                if (opened) { DropThumbs(); List(); }
                Raise();
            }));
        }

        // ------------------------------------------------------------------ on its own

        /// <summary>The present picture gets its full time: the next one comes in an hour, or with the next day.</summary>
        public void SetEvery(WallEvery to)
        {
            if (to == every) return;
            every = to; last = UtcNow(); notBefore = DateTime.MinValue; turn++;
            Save(); Arm(); Raise();
        }

        /// <summary>The page was switched on or off. Off, nothing changes on its own any more, and does not begin again by itself.</summary>
        /// <param name="sure">false: the settings could not be read, so "off" is only a stand-in</param>
        public void Apply(bool pageOn, bool sure)
        {
            on = pageOn; this.sure = sure;
            if (!on) turn++;
            if (!on && sure && every != WallEvery.Off) { every = WallEvery.Off; Save(); }
            Arm();
        }

        internal bool Ticking { get { return timer != null; } }
        internal int Next { get { return timer == null ? 0 : timer.Interval; } }

        /// <summary>How long until the next one is due, by the clock on the wall.</summary>
        TimeSpan DueIn()
        {
            var t = UtcNow();
            if (last > t) last = t;       // the clock was set back
            var due = every == WallEvery.Hour ? last.AddHours(1) : last.ToLocalTime().Date.AddDays(1).ToUniversalTime();
            if (due < notBefore) due = notBefore;
            return due > t ? due - t : TimeSpan.Zero;
        }

        /// <summary>The one timer, there only while it is switched on. It wakes at least every ten minutes, as it does not count while the PC sleeps.</summary>
        void Arm()
        {
            if (disposed || !on || every == WallEvery.Off)
            {
                if (timer != null) { timer.Dispose(); timer = null; }
                return;
            }
            if (timer == null) { timer = new System.Windows.Forms.Timer(); timer.Tick += delegate { Beat(); }; }
            timer.Stop();
            timer.Interval = (int)Math.Max(5000, Math.Min(Seldom, DueIn().TotalMilliseconds + 500));
            timer.Start();
        }

        internal void Beat()
        {
            if (disposed || !on || every == WallEvery.Off) return;
            Watch();
            bool due = DueIn() == TimeSpan.Zero, wait = due && (turning || busy || Game());
            if (due && !wait) Turn();
            Arm();
            if (timer != null && (wait || turning)) timer.Interval = Often;
        }

        /// <summary>Another picture of the folder, by chance, none twice before all had their turn. What cannot be read is passed over.</summary>
        void Turn()
        {
            int mine = ++turn;
            string from = Folder, to = screen;
            var had = new HashSet<string>(shown, StringComparer.OrdinalIgnoreCase);
            turning = true;
            if (desk.Run(alive =>
            {
                Outcome o = null;
                bool anew = false, given = false, alone = false;
                var passed = new List<string>();
                try
                {
                    var all = Find(from, alive);
                    var s = desktop().Read();
                    if (to != null && !s.Has(to)) return;      // that screen is away: the others are left alone
                    var rest = all.Where(p => !s.Shows(to, p)).ToList();
                    var fresh = rest.Where(p => !had.Contains(Path.GetFileName(p))).ToList();
                    alone = all.Length > 0 && rest.Count == 0;       // no other picture: nothing to do until the next time
                    for (int i = 0; i < Tries && rest.Count > 0; i++)
                    {
                        if (fresh.Count == 0) { anew = true; passed.Clear(); fresh = rest.ToList(); }      // all had their turn: the next round
                        int n = random.Next(fresh.Count);
                        string p = fresh[n];
                        fresh.RemoveAt(n);
                        rest.Remove(p);
                        passed.Add(Path.GetFileName(p));
                        using (var b = Reader(p, 32, 32)) if (b == null) continue;
                        // It may have taken long, and the user may have changed something or begun a game
                        if (!alive() || turn != mine || Game()) { given = true; return; }
                        o = Try(d => { d.Set(to, p); return x => x.Shows(to, p); });
                        return;
                    }
                }
                catch (Exception ex) { Report("folder", ex); }
                finally
                {
                    post(() =>
                    {
                        turning = false;
                        if (disposed) return;
                        if (o != null)
                        {
                            Took(o, true);
                            if (o.Ok) last = UtcNow();
                        }
                        else if (alone) last = UtcNow();
                        if (turn == mine && !given)
                        {
                            if (anew) shown = NewSet();
                            foreach (var name in passed) shown.Add(name);
                            if (!alone && (o == null || !o.Ok)) notBefore = UtcNow().AddMilliseconds(Seldom);
                        }
                        Save(); Arm(); Raise();
                    });
                }
            })) return;
            turning = false;
            notBefore = UtcNow().AddMilliseconds(Seldom);
        }

        // ------------------------------------------------------------------ the file

        object Snapshot()
        {
            var b = new Dictionary<string, object>();
            foreach (var x in before) b[x.Key] = x.Value;
            return new Dictionary<string, object>
            {
                { "folder", folder }, { "screen", screen }, { "every", every.ToString() }, { "last", JsonFile.Time(last) }, { "shown", shown.ToArray() }, { "before", b },
            };
        }

        void Take(Dictionary<string, object> d)
        {
            string f = Json.Str(d, "folder");
            folder = string.IsNullOrEmpty(f) ? null : f;
            screen = Json.Str(d, "screen");
            WallEvery e;
            every = Enum.TryParse(Json.Str(d, "every") ?? "", out e) && Enum.IsDefined(typeof(WallEvery), e) ? e : WallEvery.Off;
            DateTime t;
            last = JsonFile.Time(d, "last", out t) ? t.ToUniversalTime() : UtcNow();
            shown = NewSet();
            var names = Json.At(d, "shown") as object[];
            if (names != null) foreach (var n in names.OfType<string>().Take(MostFiles)) shown.Add(n);
            before.Clear();
            var b = Json.At(d, "before") as Dictionary<string, object>;
            if (b != null) foreach (var x in b) if (x.Value is string) before[x.Key] = (string)x.Value;
            snapshot = Snapshot();
        }

        void Save()
        {
            touched = true;
            snapshot = Snapshot();
            if (store != null) store.Changed();
        }

        public void Flush() { if (store != null) store.Flush(); }

        public void Dispose()
        {
            disposed = true; turn++;
            Arm();
            Closed();
            if (store != null) store.Dispose();
        }

        static void Report(string what, Exception ex) { Log.Write("Wallpaper, " + what + ": " + ex.GetType().Name); }      // the type only: a message names the file
        void Raise() { if (Changed != null) Changed(); }
        void Say(string key) { if (Said != null) Said(key); }

        /// <summary>For the pictures of the page: made up, and nothing is asked.</summary>
        internal static WallpaperService MadeUp(string folder, string[] files, Func<string, Bitmap> picture, WallState state, string trouble, bool canGoBack)
        {
            var s = new WallpaperService(null, a => { }, null, null, a => { }) { folder = folder, now = state, list = files, trouble = trouble, listing = files == null };
            foreach (var f in files ?? new string[0]) s.thumbs[f] = new Thumb { Picture = picture(f) };
            if (canGoBack) s.before["1"] = "x";
            return s;
        }
    }

    /// <summary>The real desktop, through IDesktopWallpaper.</summary>
    sealed class WallDesktop : IWallDesktop
    {
        static T With<T>(Func<IDesktopWallpaper, T> job)
        {
            var d = (IDesktopWallpaper)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("C2CF3110-460E-4fc1-B9D0-8A1C0C9CC4BD")));
            try { return job(d); } finally { Marshal.ReleaseComObject(d); }
        }

        public WallState Read()
        {
            return With(d =>
            {
                var found = new List<KeyValuePair<Native.RECT, string>>();
                uint n;
                Marshal.ThrowExceptionForHR(d.GetMonitorDevicePathCount(out n));
                for (uint i = 0; i < n; i++)
                {
                    string id;
                    Native.RECT r;
                    if (d.GetMonitorDevicePathAt(i, out id) < 0 || string.IsNullOrEmpty(id)) continue;
                    if (d.GetMonitorRECT(id, out r) != 0 || r.Right <= r.Left) continue;      // Windows also knows screens that are not plugged in
                    found.Add(new KeyValuePair<Native.RECT, string>(r, id));
                }
                var s = new WallState { Screens = found.OrderBy(x => x.Key.Left).ThenBy(x => x.Key.Top).Select(x => x.Value).ToArray() };
                s.Pictures = s.Screens.Select(id => { string p; Marshal.ThrowExceptionForHR(d.GetWallpaper(id, out p)); return p ?? ""; }).ToArray();
                Marshal.ThrowExceptionForHR(d.GetPosition(out s.Fit));
                return s;
            });
        }

        public void Set(string screen, string path) { Marshal.ThrowExceptionForHR(With(d => d.SetWallpaper(screen, path))); }
        public void SetFit(int fit) { Marshal.ThrowExceptionForHR(With(d => d.SetPosition(fit))); }

        [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDesktopWallpaper
        {
            [PreserveSig] int SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitor, [MarshalAs(UnmanagedType.LPWStr)] string path);
            [PreserveSig] int GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitor, [MarshalAs(UnmanagedType.LPWStr)] out string path);
            [PreserveSig] int GetMonitorDevicePathAt(uint index, [MarshalAs(UnmanagedType.LPWStr)] out string monitor);
            [PreserveSig] int GetMonitorDevicePathCount(out uint count);
            [PreserveSig] int GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitor, out Native.RECT r);
            void SetBackgroundColor_(); void GetBackgroundColor_();
            [PreserveSig] int SetPosition(int position);
            [PreserveSig] int GetPosition(out int position);
        }
    }

    /// <summary>Windows's own window for choosing a folder, on a thread of its own: the app goes on meanwhile.</summary>
    static class FolderPicker
    {
        public static void Ask(string from, Action<string> answer)
        {
            var t = new Thread(() =>
            {
                string path = null;
                try { path = With(from, d => d.Show(IntPtr.Zero) == 0); }
                catch (Exception ex) { Log.Write("The folder window failed: " + ex.GetType().Name); }
                answer(path);
            }) { IsBackground = true };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }

        /// <param name="show">false: no choice was made. A test does not show it</param>
        internal static string With(string from, Func<IFileOpenDialog, bool> show)
        {
            var d = (IFileOpenDialog)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")));
            IShellItem item = null, result = null;
            try
            {
                const uint PickFolders = 0x20, FileSystem = 0x40, NoChangeDir = 8, MustExist = 0x800;
                Marshal.ThrowExceptionForHR(d.SetOptions(PickFolders | FileSystem | NoChangeDir | MustExist));
                var iid = typeof(IShellItem).GUID;
                if (SHCreateItemFromParsingName(from, IntPtr.Zero, ref iid, out item) >= 0) d.SetFolder(item);
                if (!show(d)) return null;
                Marshal.ThrowExceptionForHR(d.GetResult(out result));
                string path;
                Marshal.ThrowExceptionForHR(result.GetDisplayName(0x80058000, out path));      // the path in the file system
                return path;
            }
            finally
            {
                if (result != null) Marshal.ReleaseComObject(result);
                if (item != null) Marshal.ReleaseComObject(item);
                Marshal.ReleaseComObject(d);
            }
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHCreateItemFromParsingName(string path, IntPtr context, ref Guid iid, out IShellItem item);

        [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IShellItem
        {
            void BindToHandler_(); void GetParent_();
            [PreserveSig] int GetDisplayName(uint kind, [MarshalAs(UnmanagedType.LPWStr)] out string name);
        }

        [ComImport, Guid("d57c7288-d4ad-4768-be02-9d969532d960"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IFileOpenDialog
        {
            [PreserveSig] int Show(IntPtr owner);
            void SetFileTypes_(); void SetFileTypeIndex_(); void GetFileTypeIndex_(); void Advise_(); void Unadvise_();
            [PreserveSig] int SetOptions(uint options);
            [PreserveSig] int GetOptions(out uint options);
            void SetDefaultFolder_();
            [PreserveSig] int SetFolder(IShellItem folder);
            [PreserveSig] int GetFolder(out IShellItem folder);
            void GetCurrentSelection_(); void SetFileName_(); void GetFileName_(); void SetTitle_(); void SetOkButtonLabel_(); void SetFileNameLabel_();
            [PreserveSig] int GetResult(out IShellItem item);
        }
    }
}
