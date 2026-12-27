using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Windows.Foundation;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace BetterNotifications
{
    enum WatcherState { Starting, Listening, NoPermission, Error }

    /// <summary>
    /// Watches the Windows notification centre. During a game Windows hides the pop-ups ("Do not disturb"),
    /// but the notifications still arrive in the centre, and that is where we read them.
    /// Runs on its own thread; events are raised on that thread.
    /// </summary>
    class NotificationWatcher
    {
        public event Action<Toast> Arrived;
        public event Action<uint> Gone;             // a call that stopped ringing
        public event Action<int> PendingChanged;
        public event Action<WatcherState> StateChanged;
        public event Action<string, string, string> SourceSeen;   // app id, app name, web site

        const double FreshSeconds = 120;

        volatile Settings cfg;
        volatile bool running;
        volatile WatcherState state = WatcherState.Starting;
        readonly object gate = new object();
        readonly Dictionary<uint, Toast> present = new Dictionary<uint, Toast>();
        readonly Dictionary<uint, DateTime> waiting = new Dictionary<uint, DateTime>();   // XML not there yet
        readonly HashSet<uint> opened = new HashSet<uint>();
        readonly HashSet<uint> dismissed = new HashSet<uint>();
        bool firstPoll = true;
        int lastPending = -1, errors;

        public NotificationWatcher(Settings s) { cfg = s; }
        public WatcherState State { get { return state; } }

        public void Update(Settings s)
        {
            lock (gate) { cfg = s; RaisePending(); }
        }

        public void Start()
        {
            running = true;
            var t = new Thread(Loop) { IsBackground = true, Name = "Watcher" };
            t.SetApartmentState(ApartmentState.MTA);
            t.Start();
        }

        public void Stop() { running = false; }

        /// <summary>Treat everything waiting right now as seen (clears the badge).</summary>
        public void DismissAll()
        {
            lock (gate) { foreach (var id in present.Keys) dismissed.Add(id); RaisePending(); }
        }

        /// <summary>The user opened this one, so it leaves the notification centre like it does after a click there.</summary>
        public void Remove(uint id)
        {
            lock (gate) { if (present.ContainsKey(id)) { opened.Add(id); dismissed.Add(id); RaisePending(); } }
        }

        void SetState(WatcherState s)
        {
            if (state == s) return;
            state = s;
            Log.Write("State: " + s);
            var h = StateChanged; if (h != null) h(s);
        }

        void Loop()
        {
            UserNotificationListener listener = null;
            while (running)
            {
                try
                {
                    if (listener == null) listener = UserNotificationListener.Current;
                    var access = listener.GetAccessStatus();
                    if (access == UserNotificationListenerAccessStatus.Unspecified)
                        access = Wait(listener.RequestAccessAsync(), 30000);
                    if (access != UserNotificationListenerAccessStatus.Allowed)
                    {
                        SetState(WatcherState.NoPermission);
                        Thread.Sleep(3000);
                        continue;
                    }
                    Poll(listener);
                    errors = 0;
                    SetState(WatcherState.Listening);
                }
                catch (Exception ex)
                {
                    errors++;
                    Log.Write("Read error: " + ex.GetType().Name + " 0x" + ex.HResult.ToString("X8"));
                    if (errors >= 5) SetState(WatcherState.Error);
                    listener = null;
                    Thread.Sleep(Math.Min(10000, 1000 * errors));
                }
                Thread.Sleep(600);
            }
        }

        static T Wait<T>(IAsyncOperation<T> op, int timeoutMs)
        {
            for (int waited = 0; op.Status == AsyncStatus.Started; waited += 10)
            {
                if (waited >= timeoutMs) { try { op.Cancel(); } catch { } throw new TimeoutException(); }
                Thread.Sleep(10);
            }
            if (op.Status == AsyncStatus.Error) throw op.ErrorCode ?? new Exception("WinRT error");
            if (op.Status == AsyncStatus.Canceled) throw new OperationCanceledException();
            return op.GetResults();
        }

        void Poll(UserNotificationListener listener)
        {
            uint[] gone;
            lock (gate) { gone = opened.ToArray(); opened.Clear(); }
            foreach (var id in gone) try { listener.RemoveNotification(id); } catch (Exception) { }    // the app was faster
            var list = Wait(listener.GetNotificationsAsync(NotificationKinds.Toast), 5000);
            var ids = new HashSet<uint>();
            var fresh = new List<Toast>();
            foreach (var n in list)
            {
                ids.Add(n.Id);
                lock (gate) if (present.ContainsKey(n.Id)) continue;
                bool complete;
                var t = Read(n, out complete);
                if (!complete && !firstPoll)
                {
                    // Without the XML we cannot tell a group from a person, so give Windows a moment to write it
                    DateTime since;
                    if (!waiting.TryGetValue(n.Id, out since)) waiting[n.Id] = since = DateTime.UtcNow;
                    if ((DateTime.UtcNow - since).TotalSeconds < 3) continue;
                }
                waiting.Remove(n.Id);
                lock (gate) present[t.Id] = t;
                if (!firstPoll && t.AgeSeconds < FreshSeconds) fresh.Add(t);
                if (!firstPoll)
                {
                    var h = SourceSeen; if (h != null) h(t.AppId, t.AppName, t.Host);
                }
            }
            firstPoll = false;
            foreach (var id in waiting.Keys.Where(x => !ids.Contains(x)).ToList()) waiting.Remove(id);

            lock (gate)
            {
                // Apps remove their own notification once you have read the message
                foreach (var id in present.Keys.Where(x => !ids.Contains(x)).ToList())
                {
                    bool rang = present[id].Ringing;
                    present.Remove(id); dismissed.Remove(id);
                    if (!rang) continue;
                    Log.Write("Call " + id + " is over");
                    var h = Gone; if (h != null) h(id);
                }

                foreach (var t in fresh.OrderBy(x => x.Id))
                {
                    string hidden = Filter.Check(cfg, t);
                    // No names or message text in the log
                    Log.Write("Notification " + t.Id + " " + t.AppId + (t.Host.Length > 0 ? " " + t.Host : "") + " " + t.Kind
                        + (t.ImageSrc.Length > 0 ? " picture" : "") + ": " + (hidden == null ? "shown (" + t.Alert + ")" : "hidden, " + hidden));
                    if (hidden != null) continue;
                    t.Count = Math.Max(1, present.Values.Count(x => !dismissed.Contains(x.Id) && x.CountKey == t.CountKey));
                    var h = Arrived; if (h != null) h(t);
                }
                RaisePending();
            }
        }

        static Toast Read(UserNotification n, out bool complete)
        {
            string name = "", appId = "", xml, tag, group;
            try { name = n.AppInfo.DisplayInfo.DisplayName ?? ""; } catch { }
            try { appId = n.AppInfo.AppUserModelId ?? ""; } catch { }
            if (appId.Length == 0) appId = name;
            var texts = new List<string>();
            try
            {
                var b = n.Notification.Visual.GetBinding(KnownNotificationBindings.ToastGeneric);
                if (b != null) foreach (var e in b.GetTextElements()) texts.Add(e.Text);
            }
            catch { }
            // The database row can appear a moment after the notification itself
            for (int i = 0; !ToastDb.Read(n.Id, out xml, out tag, out group) && i < 3; i++) Thread.Sleep(40);
            complete = xml != null;
            var t = ToastParser.Parse(n.Id, appId, name, xml, tag, texts);
            t.Group = group ?? "";
            try { t.AgeSeconds = (DateTimeOffset.Now - n.CreationTime).TotalSeconds; } catch { }
            return t;
        }

        void RaisePending()
        {
            int p = present.Values.Count(t => !dismissed.Contains(t.Id)
                && (t.Kind == ToastKind.Direct || t.Kind == ToastKind.Group) && Filter.Check(cfg, t) == null);
            if (p == lastPending) return;
            lastPending = p;
            var h = PendingChanged; if (h != null) h(p);
        }
    }
}
