using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;

namespace BetterNotifications
{
    /// <summary>What we can tell about one window of WhatsApp. Plain data, so what the window is can be decided (and tested) apart from Windows.</summary>
    struct WinInfo
    {
        public string Process, Class;
        public int Width, Height;       // pixels
        public float Scale;             // 1 = 96 dpi
        public bool Visible, Minimized;
        public int Buttons;             // things that can be pressed, not counting the title bar's own
        public bool Accept, Decline;    // found among them, by id or by label
        public bool RingAddress;        // the page in the window has "incoming_ring" in its address
    }

    /// <summary>A ringing call that WhatsApp shows in a window of its own.</summary>
    class RingInfo
    {
        public uint Id;
        public string Caller = "";      // from the window, empty if it could not be read
        public bool CanAct;             // both buttons can be pressed from here
    }

    /// <summary>
    /// The rules for telling WhatsApp's "incoming call" pop-out from its other windows. Everything here is a guess from
    /// what the program contains, not from a window seen ringing, so it asks for positive evidence and says no when unsure.
    /// </summary>
    static class RingRules
    {
        public const string Process = "WhatsApp.Root";
        const double MinSide = 80, MaxSide = 640;       // of the pop-out, in units of 1/96 inch. The main window and a call in progress are bigger.
        public const int MaxButtons = 3;                       // answer, decline, and maybe "answer with video"

        public static bool IsWhatsApp(string process)
        {
            if (string.IsNullOrEmpty(process)) return false;
            if (process.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) process = process.Substring(0, process.Length - 4);
            return string.Equals(process, Process, StringComparison.OrdinalIgnoreCase);
        }

        public static bool LooksSmall(WinInfo w)
        {
            double s = w.Scale > 0 ? w.Scale : 1, a = w.Width / s, b = w.Height / s;
            return a >= MinSide && b >= MinSide && a <= MaxSide && b <= MaxSide;
        }

        /// <param name="why">what was seen, for the log; never names or texts</param>
        public static bool IsRing(WinInfo w, out string why)
        {
            why = "class=" + (w.Class ?? "") + " size=" + w.Width + "x" + w.Height + "@" + w.Scale.ToString("0.##", CultureInfo.InvariantCulture)
                + " buttons=" + w.Buttons + " accept=" + w.Accept + " decline=" + w.Decline + " address=" + w.RingAddress;
            if (!IsWhatsApp(w.Process) || !w.Visible || w.Minimized || !LooksSmall(w)) return false;
            // Two labelled buttons are only evidence while there are few buttons: a call in progress has many
            if (w.Accept && w.Decline && w.Buttons <= MaxButtons) return true;
            return w.RingAddress;
        }

        /// <summary>The caption buttons are not part of what the window offers.</summary>
        public static bool IsTitleBarPart(string id)
        {
            switch ((id ?? "").ToLowerInvariant())
            {
                case "minimize": case "maximize": case "restore": case "close": case "systemmenu": case "systemmenubar":
                case "minimizebutton": case "maximizebutton": case "restorebutton": case "closebutton": return true;
            }
            return false;
        }

        // Labels are in the user's language, so these are the common words of the 15 we know. AutomationIds are checked first.
        static readonly string[] AcceptWords =
        {
            "accept", "answer", "pick up", "kabul", "yanıtla", "yanitla", "cevapla", "aceptar", "contestar", "atender", "aceitar", "accepter",
            "répondre", "repondre", "décrocher", "decrocher", "annehmen", "accetta", "rispondi", "принять", "ответить", "接听", "接聽", "接受", "应答",
            "応答", "수락", "받기", "terima", "jawab", "angkat", "chấp nhận", "trả lời", "स्वीकार", "उठाएँ", "उठाएं", "قبول", "الرد على", "أجب"
        };
        static readonly string[] DeclineWords =
        {
            "decline", "reject", "hang up", "hangup", "hang_up", "refuse", "reddet", "rechazar", "rejeitar", "recusar", "desligar", "refuser",
            "raccrocher", "ablehnen", "auflegen", "rifiuta", "riattacca", "отклонить", "сбросить", "отказаться", "拒绝", "拒絕", "挂断", "掛斷",
            "拒否", "거절", "끊기", "tolak", "từ chối", "अस्वीकार", "رفض"
        };

        static readonly string[] AcceptIds = { "accept", "answer", "acceptbutton", "answerbutton", "acceptcall", "answercall", "accept_button", "answer_button" };
        static readonly string[] DeclineIds = { "decline", "reject", "hangup", "hang_up", "declinebutton", "rejectbutton", "declinecall", "rejectcall", "decline_button", "reject_button" };

        /// <param name="exact">the id or the whole label is one of the known words; "Answer with video" is an answer, but not exactly</param>
        /// <returns>"accept", "decline", or "" if the element is neither</returns>
        public static string Role(string id, string name, out bool exact)
        {
            string i = (id ?? "").Trim().ToLowerInvariant(), n = (name ?? "").Trim().TrimEnd('.', '!').ToLowerInvariant();
            exact = true;
            if (Array.IndexOf(DeclineIds, i) >= 0) return "decline";
            if (Array.IndexOf(AcceptIds, i) >= 0) return "accept";
            // Decline first: in Hindi "decline" contains the word for "accept"
            if (Array.IndexOf(DeclineWords, n) >= 0 || n == "decline call" || n == "reject call") return "decline";
            if (Array.IndexOf(AcceptWords, n) >= 0 || n == "answer call" || n == "accept call") return "accept";
            exact = false;
            if (ContainsAny(i, "decline", "reject", "hangup", "hang_up", "hang-up")) return "decline";
            if (ContainsAny(i, "accept", "answer")) return "accept";
            if (ContainsAny(n, DeclineWords)) return "decline";
            if (ContainsAny(n, AcceptWords)) return "accept";
            return "";
        }

        public static string RoleOf(string id, string name) { bool exact; return Role(id, name, out exact); }

        /// <summary>
        /// Which element to press: the only one that matches exactly. A loose match ("Answer with video") may help to recognise a
        /// ring, but is never pressed. -1 if it is not clear, then no button is offered.
        /// </summary>
        public static int Choose(IList<bool> exact)
        {
            int found = -1, exactCount = 0;
            for (int k = 0; k < exact.Count; k++) if (exact[k]) { exactCount++; found = k; }
            return exactCount == 1 ? found : -1;
        }

        /// <summary>Sizes in logical units, so moving to a screen with other scaling does not count as a change.</summary>
        public static bool SizeChanged(double w0, double h0, double w, double h)
        {
            return Math.Abs(w - w0) > w0 / 4 + 8 || Math.Abs(h - h0) > h0 / 4 + 8;
        }

        static bool ContainsAny(string s, params string[] words)
        {
            if (s.Length == 0) return false;
            foreach (var w in words) if (s.IndexOf(w, StringComparison.Ordinal) >= 0) return true;
            return false;
        }

        /// <summary>The caller is the first short text that is not the app's own name, a button, or a clock. Empty if none.</summary>
        public static string PickName(IList<string> texts, IList<string> labels)
        {
            foreach (var raw in texts)
            {
                string t = (raw ?? "").Trim();
                if (t.Length == 0 || t.Length > 60 || string.Equals(t, "WhatsApp", StringComparison.OrdinalIgnoreCase)) continue;
                bool label = false;
                foreach (var l in labels) if (string.Equals(l, t, StringComparison.OrdinalIgnoreCase)) label = true;
                if (label) continue;
                bool plain = true;     // digits and punctuation only: a timer, not a person
                foreach (char c in t) if (char.IsLetter(c)) plain = false;
                if (plain) continue;
                return t;
            }
            return "";
        }
    }

    /// <summary>Where a window of WhatsApp was before we moved it out of sight. Kept in a file, so a crash cannot lose the window.</summary>
    sealed class HiddenRecord
    {
        public long Hwnd;
        public string Class = "";
        public int OldX, OldY, NewX, NewY;

        public string Format() { return string.Join("|", new[] { Hwnd.ToString(CultureInfo.InvariantCulture), Class, OldX.ToString(), OldY.ToString(), NewX.ToString(), NewY.ToString() }); }

        public static HiddenRecord Parse(string text)
        {
            var p = (text ?? "").Trim().Split('|');
            long h; int a, b, c, d;
            if (p.Length != 6 || !long.TryParse(p[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out h) || h == 0
                || !int.TryParse(p[2], out a) || !int.TryParse(p[3], out b) || !int.TryParse(p[4], out c) || !int.TryParse(p[5], out d)) return null;
            return new HiddenRecord { Hwnd = h, Class = p[1], OldX = a, OldY = b, NewX = c, NewY = d };
        }

        /// <summary>The window is still the one we moved, and still where we put it. Anything else is not ours to touch.</summary>
        public bool StillThere(string cls, int x, int y) { return cls == Class && x == NewX && y == NewY; }

        /// <summary>Keeps a window of this size inside the area (a screen that was unplugged while it was hidden must not take it along).</summary>
        public static System.Drawing.Point Clamp(int x, int y, int w, int h, System.Drawing.Rectangle area)
        {
            return new System.Drawing.Point(Math.Max(area.Left, Math.Min(x, area.Right - w)), Math.Max(area.Top, Math.Min(y, area.Bottom - h)));
        }
    }

    enum AfterAct { Reveal, RevealAndShow, WaitForClose }

    /// <summary>
    /// Watches the windows of WhatsApp for the pop-out it shows while a call rings. Costs next to nothing: while WhatsApp is not
    /// running it only looks for the process every few seconds; while it runs, window events (shown, hidden, closed) from its
    /// own process wake the thread, plus a slow check as a safety net.
    /// The fail-safe rule is above everything else: a window we hid must come back whenever anything is unclear.
    /// </summary>
    class CallWindow : IDisposable
    {
        public event Action<RingInfo> Rang;
        public event Action<uint> Over;                 // the pop-out is gone, or turned into something else

        /// <summary>Only after the card is up may the pop-out be hidden, and only if the user wants that.</summary>
        public volatile bool HideRing = true;

        /// <summary>A hidden window never stays hidden longer than a card may ring, plus a little.</summary>
        public const double HoldMax = OverlayForm.MaxRing + 15;

        class Ring
        {
            public IntPtr Hwnd; public uint Id; public double W, H;      // size in logical units
            public object Accept, Decline;
            public bool Hidden, Released, Acting;
            public DateTime HiddenSince, ActedAt;
            public HiddenRecord Record;
        }

        readonly object gate = new object();
        readonly Dictionary<IntPtr, int> seen = new Dictionary<IntPtr, int>();        // window -> size when last looked at
        readonly HashSet<IntPtr> probing = new HashSet<IntPtr>();
        Ring ring;
        uint seq;
        readonly Dictionary<uint, IntPtr> hooks = new Dictionary<uint, IntPtr>();       // one per running process of WhatsApp
        UIntPtr timer;
        DateTime lastFind = DateTime.MinValue;
        Thread thread;
        uint threadId;
        volatile bool stop, checking, quick;
        uint lostId;
        Win.TimerProc timerProc;
        Win.EventProc eventProc;

        const uint WM_APP = 0x8000;

        static readonly object HeldGate = new object();
        static HiddenRecord held;

        static CallWindow() { AppDomain.CurrentDomain.ProcessExit += delegate { RestoreHeld(); }; }

        public void Start()
        {
            thread = new Thread(Run) { IsBackground = true, Name = "CallWindow" };
            thread.SetApartmentState(ApartmentState.MTA);
            thread.Start();
        }

        public void Dispose()
        {
            stop = true;
            if (thread != null)
            {
                for (int i = 0; i < 20 && threadId == 0; i++) Thread.Sleep(10);
                if (threadId != 0) Win.PostThreadMessage(threadId, 0x12, UIntPtr.Zero, IntPtr.Zero);     // WM_QUIT
                thread.Join(1500);
            }
            RestoreHeld();
        }

        // ------------------------------------------------------------------ the thread

        void Run()
        {
            threadId = Win.GetCurrentThreadId();
            timerProc = delegate { Tick(); };
            eventProc = delegate(IntPtr h, uint e, IntPtr hwnd, int idObject, int idChild, uint t, uint time)
            {
                if (idObject == 0 && idChild == 0 && hwnd != IntPtr.Zero && !quick) { quick = true; Every(40); }       // let the burst of events pass, then look once; more events must not push the look back
            };
            Every(100);
            Win.MSG m;
            while (!stop && Win.GetMessage(out m, IntPtr.Zero, 0, 0) > 0)
            {
                if (m.message == WM_APP) { Tick(); continue; }
                Win.TranslateMessage(ref m);
                Win.DispatchMessage(ref m);
            }
            if (timer != UIntPtr.Zero) Win.KillTimer(IntPtr.Zero, timer);
            Unhook();
            EndRing("app stopped");
        }

        void Every(uint ms)
        {
            if (timer != UIntPtr.Zero) Win.KillTimer(IntPtr.Zero, timer);
            timer = Win.SetTimer(IntPtr.Zero, UIntPtr.Zero, ms, timerProc);
        }

        void Tick()
        {
            quick = false;
            // Each part on its own: a failure in one must never stop the check that gives a hidden window back
            try { if (hooks.Count == 0 || (DateTime.UtcNow - lastFind).TotalSeconds >= 3) Follow(FindProcesses()); }
            catch (Exception ex) { Log.Write("Call window watch: " + ex.GetType().Name); }
            try { if (hooks.Count != 0) Scan(); }
            catch (Exception ex) { Log.Write("Call window scan: " + ex.GetType().Name); }
            try { CheckRing(); }
            catch (Exception ex) { Log.Write("Call window check: " + ex.GetType().Name); }
            // An event that came while this ran (calls above can let them in) must not be lost to the slow timer
            Every(quick ? 40u : ring != null ? 250u : hooks.Count != 0 ? 4000u : 5000u);
        }

        static List<uint> FindProcesses()
        {
            var ids = new List<uint>();
            foreach (var p in Process.GetProcessesByName(RingRules.Process)) { ids.Add((uint)p.Id); p.Dispose(); }
            return ids;
        }

        void Follow(List<uint> now)
        {
            lastFind = DateTime.UtcNow;
            // Gone: its windows are gone too
            foreach (var old in new List<uint>(hooks.Keys))
                if (!now.Contains(old))
                {
                    if (hooks[old] != IntPtr.Zero) Win.UnhookWinEvent(hooks[old]);
                    hooks.Remove(old);
                    if (hooks.Count == 0 && ring != null) EndRing("WhatsApp closed");
                }
            foreach (var p in now)
                if (!hooks.ContainsKey(p))
                {
                    // Destroyed, shown, hidden: three events, only from WhatsApp's own process
                    hooks[p] = Win.SetWinEventHook(0x8001, 0x8003, IntPtr.Zero, eventProc, p, 0, 2);
                    Log.Write("Watching WhatsApp's windows" + (hooks[p] == IntPtr.Zero ? " (events not available, checking slowly)" : ""));
                }
        }

        void Unhook()
        {
            foreach (var h in hooks.Values) if (h != IntPtr.Zero) Win.UnhookWinEvent(h);
            hooks.Clear();
        }

        void Scan()
        {
            var now = new List<IntPtr>();
            Win.EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                uint p;
                Win.GetWindowThreadProcessId(h, out p);
                if (hooks.ContainsKey(p) && Win.IsWindowVisible(h)) now.Add(h);
                return true;
            }, IntPtr.Zero);
            lock (gate)
            {
                foreach (var h in new List<IntPtr>(seen.Keys)) if (!now.Contains(h)) seen.Remove(h);
                foreach (var h in now)
                {
                    var w = Describe(h);
                    int size = w.Width * 100003 + w.Height;
                    int old;
                    if (seen.TryGetValue(h, out old) && old == size) continue;
                    seen[h] = size;
                    if (!RingRules.LooksSmall(w) || probing.Contains(h) || (ring != null && ring.Hwnd == h)) continue;
                    probing.Add(h);
                    var window = h;
                    var t = new Thread(() => Examine(window)) { IsBackground = true, Name = "CallWindowProbe" };
                    t.SetApartmentState(ApartmentState.MTA);
                    t.Start();
                }
            }
        }

        static WinInfo Describe(IntPtr h)
        {
            var w = new WinInfo { Process = RingRules.Process };
            Win.RECT r;
            if (Win.GetWindowRect(h, out r)) { w.Width = r.Right - r.Left; w.Height = r.Bottom - r.Top; }
            w.Scale = Win.Scale(h);
            w.Visible = Win.IsWindowVisible(h);
            w.Minimized = Win.IsIconic(h);
            w.Class = Win.ClassOf(h);
            return w;
        }

        /// <summary>A small window appeared. Its content is a web page that fills in a moment later, so look a few times.</summary>
        void Examine(IntPtr h)
        {
            try
            {
                string why = "";
                bool last = false;
                foreach (int wait in new[] { 200, 700, 1500, 3000, 5000 })
                {
                    Thread.Sleep(wait);
                    var w = Describe(h);
                    if (stop || !Win.IsWindow(h) || !w.Visible || !RingRules.LooksSmall(w)) return;
                    lock (gate) if (ring != null) { seen.Remove(h); return; }       // looked at again once that call is over
                    ProbeResult p = RingProbe.Read(h, false);
                    w.Buttons = p.Buttons; w.Accept = p.AcceptSeen; w.Decline = p.DeclineSeen; w.RingAddress = p.Address;
                    last = wait == 5000;
                    if (RingRules.IsRing(w, out why))
                    {
                        Log.Write("Call window found: " + why);
                        if ((p.AcceptSeen && p.Accept == null) || (p.DeclineSeen && p.Decline == null))
                            Log.Write("Call buttons were only a loose match, or more than one fit; the card gets no buttons.");
                        Found(h, w, p);
                        return;
                    }
                }
                if (last) Log.Write("Window of WhatsApp is not a call: " + why);
            }
            catch (Exception ex) { Log.Write("Window of WhatsApp could not be read: " + ex.GetType().Name); }
            finally { lock (gate) probing.Remove(h); }
        }

        void Found(IntPtr h, WinInfo w, ProbeResult p)
        {
            RingInfo info;
            lock (gate)
            {
                if (ring != null) return;
                ring = new Ring { Hwnd = h, Id = 0x80000000u + (++seq), W = w.Width / (double)(w.Scale > 0 ? w.Scale : 1), H = w.Height / (double)(w.Scale > 0 ? w.Scale : 1), Accept = p.Accept, Decline = p.Decline };
                info = new RingInfo { Id = ring.Id, Caller = p.Name, CanAct = p.Accept != null && p.Decline != null };
            }
            Win.PostThreadMessage(threadId, WM_APP, UIntPtr.Zero, IntPtr.Zero);     // from now on look every quarter second
            var handler = Rang;
            if (handler != null) handler(info);
        }

        // ------------------------------------------------------------------ while it rings

        void CheckRing()
        {
            Ring r;
            lock (gate) r = ring;
            if (r == null) return;
            string end = null;
            Win.RECT rc;
            if (!Win.IsWindow(r.Hwnd) || !Win.IsWindowVisible(r.Hwnd) || Win.IsIconic(r.Hwnd) || !Win.GetWindowRect(r.Hwnd, out rc)) end = "window closed";
            else
            {
                float sc = Win.Scale(r.Hwnd);
                if (RingRules.SizeChanged(r.W, r.H, (rc.Right - rc.Left) / sc, (rc.Bottom - rc.Top) / sc)) end = "window changed size";      // a call in progress is bigger
                lock (gate)
                    // The move is posted, not waited for, so give it a moment before judging where the window is
                    if (r.Hidden && (DateTime.UtcNow - r.HiddenSince).TotalSeconds > 1.5 && (rc.Left != r.Record.NewX || rc.Top != r.Record.NewY))
                    {
                        // It did not move, or WhatsApp put it back itself: leave it alone
                        r.Hidden = false;
                        BringBack(r.Record);
                        Log.Write("The call window is not where we put it; leaving it alone.");
                    }
            }
            if (end == null && lostId == r.Id) end = "buttons gone";
            if (end == null && (r.Accept != null || r.Decline != null)) CheckButtons(r);
            if (end != null) { EndRing(end); return; }
            lock (gate)
            {
                if (r.Hidden && (DateTime.UtcNow - r.HiddenSince).TotalSeconds > HoldMax) { Log.Write("A hidden window was held too long; showing it."); Unhide(r); }
                if (r.Acting && r.Hidden && (DateTime.UtcNow - r.ActedAt).TotalSeconds > 3) { r.Acting = false; Unhide(r); }    // declined, but the window stayed
            }
        }

        /// <summary>
        /// A page can replace its elements without the call being over, so a dead handle alone proves nothing: look again, and only
        /// if the buttons are really gone is the ring over. One look at a time, and never on this thread's time.
        /// </summary>
        void CheckButtons(Ring r)
        {
            if (checking) return;
            checking = true;
            var t = new Thread(() =>
            {
                try
                {
                    if (RingProbe.Alive(r.Accept ?? r.Decline)) return;
                    var p = RingProbe.Read(r.Hwnd, true);
                    if ((p.AcceptSeen && p.DeclineSeen) || p.Address) lock (gate) { if (p.Accept != null) r.Accept = p.Accept; if (p.Decline != null) r.Decline = p.Decline; }       // never trade a good handle for nothing
                    else lostId = r.Id;
                }
                catch (Exception) { }       // no answer is not an answer
                finally { checking = false; }
            }) { IsBackground = true, Name = "CallWindowCheck" };
            t.SetApartmentState(ApartmentState.MTA);
            t.Start();
        }

        void EndRing(string why)
        {
            Ring r;
            lock (gate)
            {
                r = ring;
                ring = null;
                if (r != null && r.Hidden) Unhide(r);
                seen.Clear();       // windows that came up during the ring are looked at now
            }
            if (r == null) return;
            Log.Write("Call window over: " + why);
            var h = Over; if (h != null) h(r.Id);
        }

        // ------------------------------------------------------------------ what the app asks for, from its own thread

        /// <summary>Takes the pop-out out of sight. The card must be up already.</summary>
        public bool Hide(uint id)
        {
            lock (gate)
            {
                var r = ring;
                if (!HideRing || r == null || r.Id != id || r.Hidden || r.Released || r.Acting) return false;
                var rec = MoveAway(r.Hwnd);
                if (rec == null) { Log.Write("The call window could not be hidden; it stays where it is."); return false; }
                r.Record = rec; r.Hidden = true; r.HiddenSince = DateTime.UtcNow;
                return true;
            }
        }

        /// <summary>The card is gone: whatever the reason, the pop-out comes back. Harmless if nothing is hidden.</summary>
        public void Release() { Release(0); }

        /// <param name="id">the ring whose card is gone, or 0 for whatever is hidden</param>
        public void Release(uint id)
        {
            lock (gate)
            {
                var r = ring;
                if (r == null || (id != 0 && r.Id != id)) return;
                r.Released = true;
                if (!r.Acting) Unhide(r);
            }
        }

        /// <summary>The user clicked the card: show the pop-out and bring it forward.</summary>
        public void Reveal(uint id)
        {
            IntPtr h = IntPtr.Zero;
            lock (gate)
            {
                var r = ring;
                if (r == null || r.Id != id) return;
                r.Released = true; r.Acting = false;
                Unhide(r);
                h = r.Hwnd;
            }
            Activate(h);
        }

        /// <summary>Presses one of WhatsApp's buttons for the user. done(false) means it did not work, and the pop-out is already back.</summary>
        public void Act(uint id, bool answer, Action<bool> done)
        {
            Ring r;
            bool can;
            lock (gate)
            {
                r = ring;
                can = r != null && r.Id == id && r.Accept != null && r.Decline != null;
                if (can) { r.Acting = true; r.ActedAt = DateTime.UtcNow; }
            }
            if (!can) { Reveal(id); done(false); return; }       // the click must never do nothing: show the real window
            ThreadPool.QueueUserWorkItem(delegate
            {
                // The button is looked up again now: the page may have replaced it since the ring was found
                bool ok = RunTimed(() => RingProbe.Press(r.Hwnd, answer, () => SameRing(r)), 4000);
                Log.Write("Call button pressed: " + (ok ? "worked" : "did not work"));
                var next = Outcome(answer, ok);
                IntPtr h = IntPtr.Zero;
                lock (gate)
                {
                    h = r.Hwnd;
                    if (next != AfterAct.WaitForClose) { r.Acting = false; Unhide(r); }
                }
                if (next == AfterAct.RevealAndShow) Activate(h);
                done(ok);
            });
        }

        /// <summary>Still the ring we found: not replaced, not closed, not grown into a call in progress.</summary>
        bool SameRing(Ring r)
        {
            lock (gate) if (ring != r) return false;
            Win.RECT rc;
            if (!Win.IsWindow(r.Hwnd) || !Win.IsWindowVisible(r.Hwnd) || !Win.GetWindowRect(r.Hwnd, out rc)) return false;
            float sc = Win.Scale(r.Hwnd);
            return !RingRules.SizeChanged(r.W, r.H, (rc.Right - rc.Left) / sc, (rc.Bottom - rc.Top) / sc);
        }

        /// <summary>What to do with the pop-out once a button was pressed. If it did not work the user must see it; after "answer" the call window is theirs to use.</summary>
        public static AfterAct Outcome(bool answer, bool pressed)
        {
            return !pressed ? AfterAct.RevealAndShow : answer ? AfterAct.Reveal : AfterAct.WaitForClose;
        }

        static bool RunTimed(Action a, int ms)
        {
            bool ok = false;
            var t = new Thread(() => { try { a(); ok = true; } catch (Exception ex) { Log.Write("Call button: " + ex.GetType().Name); } }) { IsBackground = true };
            t.SetApartmentState(ApartmentState.MTA);
            t.Start();
            return t.Join(ms) && ok;
        }

        /// <summary>On a thread of its own: if WhatsApp hangs, so does this call, and it must not be ours.</summary>
        static void Activate(IntPtr h)
        {
            if (h == IntPtr.Zero) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                if (!Win.IsWindow(h)) return;
                if (Win.IsIconic(h)) Win.ShowWindow(h, 9);       // SW_RESTORE
                Win.SetForegroundWindow(h);
            });
        }

        void Unhide(Ring r)
        {
            if (!r.Hidden || r.Record == null) return;
            r.Hidden = false;
            BringBack(r.Record);
        }

        // ------------------------------------------------------------------ moving a window out of sight and back

        // Moving it to the left of every screen was chosen over making it see-through: a transparent window still catches clicks and
        // has to be made "layered", which WinUI windows may not like. A moved window is the same window, and putting it back is one call.

        static string HeldFile { get { return Path.Combine(Settings.Dir, "held-window.txt"); } }

        /// <summary>
        /// Moves a window of another process by posting the move: a window that does not answer must not make us wait, and we never
        /// wait for it inside a lock. Whether it worked is looked at later (CheckRing). A window of our own thread is moved at once.
        /// </summary>
        static void Place(IntPtr h, int x, int y)
        {
            uint pid, tid = Win.GetWindowThreadProcessId(h, out pid);
            uint flags = Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Win.SWP_NOZORDER | (tid == Win.GetCurrentThreadId() ? 0 : Win.SWP_ASYNCWINDOWPOS);
            Native.SetWindowPos(h, IntPtr.Zero, x, y, 0, 0, flags);
        }

        /// <returns>how to undo it, or null if the window is gone or (when it is ours to check) did not move</returns>
        public static HiddenRecord MoveAway(IntPtr h)
        {
            Win.RECT rc;
            if (!Win.IsWindow(h) || !Win.GetWindowRect(h, out rc)) return null;
            var rec = new HiddenRecord { Hwnd = (long)h, Class = Win.ClassOf(h), OldX = rc.Left, OldY = rc.Top, NewY = rc.Top };
            rec.NewX = Win.GetSystemMetrics(76) - (rc.Right - rc.Left) - 300;      // left of the virtual screen
            lock (HeldGate)
            {
                held = rec;
                try { Directory.CreateDirectory(Settings.Dir); File.WriteAllText(HeldFile, rec.Format()); } catch (Exception) { }    // before the move, so a crash in between finds it
            }
            Place(h, rec.NewX, rec.NewY);
            uint pid;
            if (Win.GetWindowThreadProcessId(h, out pid) == Win.GetCurrentThreadId())
            {
                Win.RECT now;
                if (!(Win.GetWindowRect(h, out now) && now.Left == rec.NewX && now.Top == rec.NewY)) { BringBack(rec); return null; }
            }
            return rec;
        }

        /// <returns>true if the window was moved back; false if it was gone or somebody else had moved it</returns>
        public static bool BringBack(HiddenRecord rec)
        {
            bool posted = false;
            int tx = rec.OldX, ty = rec.OldY;
            try
            {
                var h = (IntPtr)rec.Hwnd;
                Win.RECT rc;
                // Either it is where we put it, or the move away has not been handled yet. Moves are handled in the order they were posted,
                // so the way back is posted in both cases and ends up last. Anywhere else, the app moved it and it is not ours.
                if (Win.IsWindow(h) && Win.GetWindowRect(h, out rc) && Win.ClassOf(h) == rec.Class
                    && ((rc.Left == rec.NewX && rc.Top == rec.NewY) || (rc.Left == rec.OldX && rc.Top == rec.OldY)))
                {
                    var spot = Win.Visible(rec.OldX, rec.OldY, rc.Right - rc.Left, rc.Bottom - rc.Top);
                    tx = spot.X; ty = spot.Y;
                    Place(h, tx, ty);
                    posted = true;
                }
            }
            catch (Exception) { }
            if (!posted) { Forget(rec); return false; }
            // The record stays until the window is seen back in place; if that never happens (it hangs, or we exit first) the next start finishes the job
            if (!Verify(rec, tx, ty))
            {
                var wait = new Thread(() => { for (int i = 0; i < 40 && !Verify(rec, tx, ty); i++) Thread.Sleep(250); }) { IsBackground = true, Name = "CallWindowBack" };
                wait.Start();
            }
            return true;
        }

        static bool Verify(HiddenRecord rec, int x, int y)
        {
            var h = (IntPtr)rec.Hwnd;
            if (!Win.IsWindow(h)) { Forget(rec); return true; }
            // At the place, and its thread has answered a message since: a move still waiting in its queue would have been handled by now
            if (!At(h, x, y) || !Win.Responds(h) || !At(h, x, y)) return false;
            Forget(rec);
            return true;
        }

        static bool At(IntPtr h, int x, int y) { Win.RECT rc; return Win.GetWindowRect(h, out rc) && rc.Left == x && rc.Top == y; }

        static void Forget(HiddenRecord rec)
        {
            lock (HeldGate)
                if (ReferenceEquals(held, rec))      // this very record, not another one of the same window
                {
                    held = null;
                    try { File.Delete(HeldFile); } catch (Exception) { }
                }
        }

        /// <summary>On exit and on a crash.</summary>
        public static void RestoreHeld()
        {
            HiddenRecord r;
            lock (HeldGate) r = held;
            if (r != null) BringBack(r);
        }

        /// <summary>At start: the last run may have ended while a window was hidden.</summary>
        public static void Recover()
        {
            try
            {
                if (!File.Exists(HeldFile)) return;
                var rec = HiddenRecord.Parse(File.ReadAllText(HeldFile));
                if (rec != null && Win.IsWindow((IntPtr)rec.Hwnd) && RingRules.IsWhatsApp(Win.ProcessOf((IntPtr)rec.Hwnd)))
                {
                    lock (HeldGate) held = rec;
                    Log.Write("A window of WhatsApp was left hidden by the last run: " + (BringBack(rec) ? "put back" : "not found"));
                }
                File.Delete(HeldFile);
            }
            catch (Exception ex) { Log.Write("Left-over window could not be checked: " + ex.GetType().Name); }
        }
    }

    class ProbeResult
    {
        public int Buttons;
        public bool AcceptSeen, DeclineSeen;    // a button with that role is there, even if it is not clear which
        public object Accept, Decline;          // UI Automation elements, only when exactly one fits; object so this file loads UI Automation only when needed
        public string Name = "";
        public bool Address;
    }

    /// <summary>Reads a window of WhatsApp through UI Automation. Only used on small new windows, a handful of times each.</summary>
    static class RingProbe
    {
        /// <param name="offscreen">also count elements that are out of sight: the window is hidden by us</param>
        public static ProbeResult Read(IntPtr hwnd, bool offscreen)
        {
            var res = new ProbeResult();
            var root = AutomationElement.FromHandle(hwnd);
            var labels = new List<string>();
            var accept = new List<AutomationElement>(); var decline = new List<AutomationElement>();
            var acceptExact = new List<bool>(); var declineExact = new List<bool>();
            foreach (AutomationElement e in root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.IsInvokePatternAvailableProperty, true)))
            {
                string id, name;
                try
                {
                    if (!offscreen && e.Current.IsOffscreen) continue;
                    id = e.Current.AutomationId ?? ""; name = e.Current.Name ?? "";
                }
                catch (ElementNotAvailableException) { continue; }
                if (RingRules.IsTitleBarPart(id)) continue;
                res.Buttons++;
                labels.Add(name);
                bool exact;
                string role = RingRules.Role(id, name, out exact);
                if (role == "accept") { accept.Add(e); acceptExact.Add(exact); }
                else if (role == "decline") { decline.Add(e); declineExact.Add(exact); }
            }
            res.AcceptSeen = accept.Count > 0; res.DeclineSeen = decline.Count > 0;
            int a = RingRules.Choose(acceptExact), d = RingRules.Choose(declineExact);
            if (a >= 0) res.Accept = accept[a];
            if (d >= 0) res.Decline = decline[d];
            var texts = new List<string>();
            foreach (AutomationElement e in root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text)))
            {
                try { texts.Add(e.Current.Name); } catch (ElementNotAvailableException) { }
                if (texts.Count >= 20) break;
            }
            res.Name = RingRules.PickName(texts, labels);
            try
            {
                var doc = root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document));
                object pattern;
                if (doc != null && doc.TryGetCurrentPattern(ValuePattern.Pattern, out pattern))
                    res.Address = ((ValuePattern)pattern).Current.Value.IndexOf("incoming_ring", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch (Exception) { }
            return res;
        }

        /// <summary>Looks the button up now and presses it. Throws if it is not clearly there.</summary>
        public static void Press(IntPtr hwnd, bool answer, Func<bool> sameRing)
        {
            var p = Read(hwnd, true);
            // Both buttons clearly there and few buttons in all: in a call in progress "decline" would hang up
            if (p.Accept == null || p.Decline == null || p.Buttons > RingRules.MaxButtons) throw new InvalidOperationException("not a ring any more");
            if (!sameRing()) throw new InvalidOperationException("not the same ring");
            Invoke(answer ? p.Accept : p.Decline);
        }

        public static void Invoke(object element)
        {
            ((InvokePattern)((AutomationElement)element).GetCurrentPattern(InvokePattern.Pattern)).Invoke();
        }

        /// <summary>false once the page has replaced the element, e.g. when the ring turned into a call.</summary>
        public static bool Alive(object element)
        {
            try { return ((AutomationElement)element).Current.ProcessId != 0; }
            catch (ElementNotAvailableException) { return false; }
        }
    }

    /// <summary>Windows calls used only here.</summary>
    static class Win
    {
        public const uint SWP_NOZORDER = 0x0004, SWP_ASYNCWINDOWPOS = 0x4000;

        public delegate bool EnumProc(IntPtr h, IntPtr l);
        public delegate void EventProc(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
        public delegate void TimerProc(IntPtr hwnd, uint msg, UIntPtr id, uint time);

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        public struct MSG { public IntPtr hwnd; public uint message; public UIntPtr wParam; public IntPtr lParam; public uint time; public int x, y; }

        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc p, IntPtr l);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int max);
        [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, EventProc proc, uint pid, uint thread, uint flags);
        [DllImport("user32.dll")] public static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("user32.dll")] public static extern UIntPtr SetTimer(IntPtr h, UIntPtr id, uint ms, TimerProc proc);
        [DllImport("user32.dll")] public static extern bool KillTimer(IntPtr h, UIntPtr id);
        [DllImport("user32.dll")] public static extern int GetMessage(out MSG m, IntPtr h, uint min, uint max);
        [DllImport("user32.dll")] public static extern bool TranslateMessage(ref MSG m);
        [DllImport("user32.dll")] public static extern IntPtr DispatchMessage(ref MSG m);
        [DllImport("user32.dll")] public static extern bool PostThreadMessage(uint thread, uint msg, UIntPtr w, IntPtr l);
        [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();

        [DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, UIntPtr w, IntPtr l, uint flags, uint ms, out UIntPtr result);

        /// <summary>Does the window's thread handle messages right now?</summary>
        public static bool Responds(IntPtr h)
        {
            UIntPtr res;
            return SendMessageTimeout(h, 0, UIntPtr.Zero, IntPtr.Zero, 2, 300, out res) != IntPtr.Zero;      // WM_NULL, SMTO_ABORTIFHUNG
        }

        [DllImport("user32.dll")] static extern IntPtr MonitorFromRect(ref RECT r, uint flags);
        [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int Size; public RECT Monitor, Work; public int Flags; }
        [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr m, ref MONITORINFO info);

        /// <summary>Where a window of this size and place can be seen: as it was if any screen shows it, else pulled into the nearest one.</summary>
        public static System.Drawing.Point Visible(int x, int y, int w, int h)
        {
            var r = new RECT { Left = x, Top = y, Right = x + w, Bottom = y + h };
            try
            {
                if (MonitorFromRect(ref r, 0) != IntPtr.Zero) return new System.Drawing.Point(x, y);          // MONITOR_DEFAULTTONULL
                var mon = MonitorFromRect(ref r, 2);                                                           // nearest
                var info = new MONITORINFO { Size = Marshal.SizeOf(typeof(MONITORINFO)) };
                if (mon != IntPtr.Zero && GetMonitorInfo(mon, ref info))
                    return HiddenRecord.Clamp(x, y, w, h, System.Drawing.Rectangle.FromLTRB(info.Work.Left, info.Work.Top, info.Work.Right, info.Work.Bottom));
            }
            catch (Exception) { }
            return new System.Drawing.Point(x, y);
        }

        public static string ClassOf(IntPtr h)
        {
            var s = new StringBuilder(256);
            return GetClassName(h, s, 256) > 0 ? s.ToString() : "";
        }

        public static float Scale(IntPtr h)
        {
            try { uint d = GetDpiForWindow(h); if (d > 0) return d / 96f; } catch (EntryPointNotFoundException) { }
            return 1f;
        }

        public static string ProcessOf(IntPtr h)
        {
            uint p;
            GetWindowThreadProcessId(h, out p);
            try { using (var pr = Process.GetProcessById((int)p)) return pr.ProcessName; } catch (Exception) { return ""; }
        }
    }
}
