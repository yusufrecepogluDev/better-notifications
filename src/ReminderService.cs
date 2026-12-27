using System;
using System.Collections.Generic;
using System.Linq;

namespace BetterNotifications
{
    /// <summary>What to do now with a due reminder's card. SoundOnly: nothing can be drawn, so it rings and the card comes later.</summary>
    enum CardGate { Show, Wait, SoundOnly }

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
        // The engine forgets a timer that rang (but for snoozing it); it stays here until dealt with, for this run
        readonly List<Ring> rung = new List<Ring>();
        readonly List<Ring> waiting = new List<Ring>();      // rang, no card yet
        readonly HashSet<Ring> sounded = new HashSet<Ring>();

        public Reminders Engine { get; private set; }        // null while switched off
        public event Action Changed;
        /// <summary>Something has just come due.</summary>
        public event Action<IList<Ring>> Due;

        public ReminderService(string folder, Func<IAlarm> clock, Action<Action> post) { this.folder = folder; this.clock = clock; this.post = post; }

        public DateTime Now { get { return alarm == null ? DateTime.UtcNow : alarm.UtcNow; } }
        public IList<Ring> Rung { get { return rung.ToList(); } }
        public bool Waiting { get { return waiting.Count > 0; } }

        /// <summary>Off: nothing rings. What was saved stays in its file, and what fell due meanwhile is told as missed.</summary>
        public void Switch(bool on)
        {
            if (on == (Engine != null)) return;
            if (!on) { Stop(); Tell(); return; }
            alarm = clock();
            var engine = Engine = new Reminders(folder, alarm);
            engine.Due += rings => post(() => { if (engine == Engine) Rang(rings); });
            engine.Changed += () => post(() => { if (engine == Engine) Tell(); });
            engine.Start();
            Tell();
        }

        void Rang(IList<Ring> rings)
        {
            rung.AddRange(rings.Where(r => r.IsTimer));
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
            if (timer) Tell(); else Engine.SetDone(id, true);
        }

        public void Forget(string id)
        {
            rung.RemoveAll(r => r.Id == id);
            waiting.RemoveAll(r => r.Id == id);
        }

        /// <summary>A card over games is what the app is for, so only its own rules hold one back.</summary>
        public static CardGate Gate(bool paused, bool quiet, bool onlyInGame, bool fullscreen, bool exclusive, bool callRinging)
        {
            if (paused || quiet || onlyInGame && !fullscreen || callRinging) return CardGate.Wait;
            return exclusive ? CardGate.SoundOnly : CardGate.Show;
        }

        /// <summary>Call for as long as something is Waiting. One card for all of them.</summary>
        public void Deliver(CardGate gate, Action<IList<Ring>> card, Action sound)
        {
            if (Engine != null)
            {
                // removed or snoozed meanwhile: not due any more
                var open = Engine.All.Where(r => !r.Done && r.Due <= Now).Select(r => r.Id).ToList();
                waiting.RemoveAll(w => !w.IsTimer && !open.Contains(w.Id));
            }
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
            card(all);
        }

        /// <summary>The card in the app's usual style. No app behind it, so a click on it does nothing.</summary>
        public static Toast Card(IList<Ring> rings, DateTime nowUtc, TimeZoneInfo zone)
        {
            var r = rings[0];
            string line = r.IsTimer && !r.Missed ? Lang.T("rem.timeup") : Lang.T("rem.due", Moment(r.Due, nowUtc, zone));
            if (rings.Count > 1) line += "  +" + (rings.Count - 1);
            return new Toast { AppName = Lang.T("island.reminders"), Title = r.Text, Own = line };
        }

        /// <summary>Day and clock time: "Today 14:05", "Tomorrow 09:00", else the date as on the island's clock.</summary>
        public static string Moment(DateTime utc, DateTime nowUtc, TimeZoneInfo zone)
        {
            DateTime at = TimeZoneInfo.ConvertTimeFromUtc(utc, zone), now = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, zone);
            string day = at.Date == now.Date ? Lang.T("rem.today") : at.Date == now.Date.AddDays(1) ? Lang.T("rem.tomorrow")
                : IslandTime.Date(at) + (at.Year == now.Year ? "" : " " + at.Year);
            return day + " " + IslandTime.Time(at, System.Globalization.CultureInfo.CurrentCulture);
        }

        /// <summary>For the end of the Windows session.</summary>
        public void Flush() { if (Engine != null) Engine.Flush(); }

        void Stop()
        {
            var e = Engine;
            Engine = null;
            if (e != null) e.Dispose();
            if (alarm != null) alarm.Dispose();
            alarm = null;
            rung.Clear(); waiting.Clear(); sounded.Clear();
        }

        public void Dispose() { Stop(); }
    }
}
