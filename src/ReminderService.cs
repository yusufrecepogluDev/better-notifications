using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;

namespace BetterNotifications
{
    /// <summary>What to do now with a due reminder's card. SoundOnly: nothing can be drawn, so it rings and the card comes later.</summary>
    enum CardGate { Show, Wait, SoundOnly }

    /// <summary>Whether the session is locked or not the one on the screen. Asked, not followed by events: one that is missed would last for ever.</summary>
    static class SessionLock
    {
        [DllImport("wtsapi32.dll", SetLastError = true)]
        static extern bool WTSQuerySessionInformationW(IntPtr server, int session, int what, out IntPtr buffer, out int bytes);
        [DllImport("wtsapi32.dll")]
        static extern void WTSFreeMemory(IntPtr buffer);

        /// <summary>Flags as Windows 10 and 11 give them (Windows 7 had them the other way round): 0 locked, 1 unlocked, -1 not known.</summary>
        public static bool IsAway(int state, int flags) { return state != 0 || flags == 0; }       // state 0: active

        /// <returns>false if Windows would not say</returns>
        public static bool Read(out int state, out int flags)
        {
            state = flags = 0;
            IntPtr p;
            int bytes;
            try
            {
                // this server, this session, WTSSessionInfoEx
                if (!WTSQuerySessionInformationW(IntPtr.Zero, -1, 25, out p, out bytes)) return false;
                try
                {
                    // a level, then at 8: session id, state, flags
                    if (bytes < 20 || Marshal.ReadInt32(p) != 1) return false;
                    state = Marshal.ReadInt32(p, 12);
                    flags = Marshal.ReadInt32(p, 16);
                    return true;
                }
                finally { WTSFreeMemory(p); }
            }
            catch (DllNotFoundException) { return false; }
            catch (EntryPointNotFoundException) { return false; }
        }

        /// <summary>Not knowing counts as not locked: a card that is never shown is worse.</summary>
        public static bool Now()
        {
            int state, flags;
            return Read(out state, out flags) && IsAway(state, flags);
        }
    }

    /// <summary>
    /// The reminder engine as the app holds it: it runs while the page is switched on, whether or not the island is on screen.
    /// Keeps what has rung and what still waits to be shown. UI thread only; the engine's events are brought there by "post".
    /// </summary>
    sealed class ReminderService : IDisposable
    {
        /// <summary>The one the island's page shows.</summary>
        public static ReminderService Current;
        public const int SnoozeMinutes = 5;

        readonly string folder;
        readonly Func<IAlarm> clock;
        readonly Action<Action> post;
        IAlarm alarm;
        Reminders engine;            // kept while switched off, so that nothing has to be written there and then
        bool on;
        int switches;                // a ring from before the last switch is not for now
        readonly List<Ring> waiting = new List<Ring>();      // rang, no card yet
        readonly HashSet<Ring> sounded = new HashSet<Ring>(), repeats = new HashSet<Ring>();
        // shown but perhaps not seen: once more after a while, if it is still not dealt with
        readonly List<KeyValuePair<TimeSpan, Ring>> again = new List<KeyValuePair<TimeSpan, Ring>>();
        public static readonly TimeSpan Again = TimeSpan.FromMinutes(5);

        public Reminders Engine { get { return on ? engine : null; } }        // null while switched off
        public event Action Changed;
        /// <summary>Something has just come due.</summary>
        public event Action<IList<Ring>> Due;
        public ReminderService(string folder, Func<IAlarm> clock, Action<Action> post) { this.folder = folder; this.clock = clock; this.post = post; }

        public DateTime Now { get { return alarm == null ? DateTime.UtcNow : alarm.UtcNow; } }
        public TimeSpan Uptime { get { return alarm == null ? TimeSpan.Zero : alarm.Uptime; } }
        public IList<Ring> Rung { get { return Engine == null ? new List<Ring>() : Engine.Rung; } }
        public bool Waiting { get { return waiting.Count > 0 || again.Any(a => a.Key <= Uptime); } }

        /// <summary>Whether nobody can see a card now.</summary>
        public Func<bool> IsLocked = SessionLock.Now;

        /// <summary>The gate as things are at this moment.</summary>
        public CardGate GateNow(bool paused, bool quiet, bool exclusive, bool callRinging) { return Gate(paused, quiet, IsLocked(), exclusive, callRinging); }

        /// <summary>Off: nothing rings. What was saved stays in its file, and what fell due meanwhile is told as missed.</summary>
        public void Switch(bool to)
        {
            if (to == on) return;
            on = to;
            switches++;
            waiting.Clear(); sounded.Clear(); repeats.Clear(); again.Clear();
            if (!to) { engine.Stop(); Tell(); return; }
            if (engine == null)
            {
                alarm = clock();
                engine = new Reminders(folder, alarm);
                engine.Due += rings => { int at = switches; post(() => { if (at == switches && on) Rang(rings); }); };
                engine.Changed += () => post(() => { if (on) Tell(); });
            }
            engine.Start();
            Tell();
        }

        void Rang(IList<Ring> rings)
        {
            foreach (var r in rings) Forget(r.Id);
            waiting.AddRange(rings);
            if (Due != null) Due(rings);
            Tell();
        }

        void Tell() { if (Changed != null) Changed(); }

        /// <summary>Again in five minutes.</summary>
        public void Snooze(string id)
        {
            if (Engine == null) return;
            Forget(id);
            Engine.Snooze(id, SnoozeMinutes);
        }

        public void Done(string id, bool timer)
        {
            if (Engine == null) return;
            Forget(id);
            if (timer) Engine.Dismiss(id); else Engine.SetDone(id, true);
            Tell();
        }

        public void Forget(string id)
        {
            waiting.RemoveAll(r => r.Id == id);
            again.RemoveAll(a => a.Value.Id == id);
        }

        /// <summary>A card over games is what the app is for, and the user asked for this one: "only in fullscreen" does not count.</summary>
        public static CardGate Gate(bool paused, bool quiet, bool locked, bool exclusive, bool callRinging)
        {
            if (paused || quiet || callRinging) return CardGate.Wait;
            return locked || exclusive ? CardGate.SoundOnly : CardGate.Show;
        }

        /// <summary>Call for as long as something is Waiting. One card for all of them.</summary>
        /// <param name="card">false if it could not be shown; it then counts as never shown</param>
        public void Deliver(CardGate gate, Func<IList<Ring>, bool> card, Action sound)
        {
            if (Engine == null) return;
            // removed or snoozed meanwhile: not due any more
            var open = new HashSet<string>(Engine.All.Where(r => !r.Done && r.Due <= Now).Select(r => r.Id).Concat(Engine.Rung.Select(r => r.Id)));
            waiting.RemoveAll(w => !open.Contains(w.Id));
            again.RemoveAll(a => !open.Contains(a.Value.Id));
            foreach (var a in again.Where(a => a.Key <= Uptime).ToList()) { again.Remove(a); waiting.Add(a.Value); repeats.Add(a.Value); }
            if (waiting.Count == 0 || gate == CardGate.Wait) return;
            if (gate == CardGate.SoundOnly)
            {
                bool news = false;
                foreach (var w in waiting) news |= sounded.Add(w);
                if (news) sound();
                return;
            }
            var all = waiting.ToList();
            waiting.Clear();
            sounded.Clear();
            if (card(all)) Engine.MarkShown(all.Select(r => r.Id));
            again.AddRange(all.Where(r => !repeats.Remove(r)).Select(r => new KeyValuePair<TimeSpan, Ring>(Uptime + Again, r)));
        }

        /// <summary>The card in the app's usual style. No app behind it, so a click on it does nothing.</summary>
        public static Toast Card(IList<Ring> rings, DateTime nowUtc, TimeZoneInfo zone)
        {
            var r = rings[0];
            bool late = r.Missed || nowUtc - r.Due > TimeSpan.FromMinutes(1);
            string line = r.IsTimer && !late ? Lang.T("rem.timeup") : Lang.T("rem.due", Moment(r.Due, nowUtc, zone));
            string title = r.Text;
            int named = 1;
            if (rings.Count > 1)
            {
                title = NameOf(r);
                // as many names as the card has room for, measured as it draws its first line
                using (var f = new Font("Segoe UI Semibold", 18f, FontStyle.Regular, GraphicsUnit.Pixel))
                    while (named < rings.Count && TextRun.Measure(title + ", " + NameOf(rings[named]), f) <= NameRoom) title += ", " + NameOf(rings[named++]);
            }
            return new Toast
            {
                AppName = Lang.T("island.reminders"), Title = title,
                Own = named < rings.Count ? line + "  +" + (rings.Count - named) : line,
                OwnAlone = rings.Count > 1 ? line + "  +" + (rings.Count - 1) : line
            };
        }

        const int NameRoom = 250;       // the card's text is 350 wide, less the name of the page beside it
        static string NameOf(Ring r) { return r.Text.Length > 0 ? r.Text : Lang.T(r.IsTimer ? "rem.timeronly" : "rem.reminder"); }

        /// <summary>Day and clock time: "Today 14:05", "Tomorrow 09:00", else the date as on the island's clock.</summary>
        public static string Moment(DateTime utc, DateTime nowUtc, TimeZoneInfo zone)
        {
            DateTime at = TimeZoneInfo.ConvertTimeFromUtc(utc, zone), now = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, zone);
            string day = at.Date == now.Date ? Lang.T("rem.today") : at.Date == now.Date.AddDays(1) ? Lang.T("rem.tomorrow")
                : IslandTime.Date(at, at.Year == now.Year ? "island.clock.pattern" : "rem.dateyear");
            return day + " " + IslandTime.Time(at, System.Globalization.CultureInfo.CurrentCulture);
        }

        /// <summary>For the end of the Windows session.</summary>
        public void Flush() { if (engine != null) engine.Flush(); }

        public void Dispose()
        {
            on = false;
            switches++;
            if (engine != null) engine.Dispose();
            if (alarm != null) alarm.Dispose();
            engine = null; alarm = null;
            waiting.Clear(); again.Clear();
        }
    }
}
