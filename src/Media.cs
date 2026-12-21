using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Media.Control;

namespace BetterNotifications
{
    /// <summary>What is playing now.</summary>
    sealed class MediaInfo
    {
        public string AppId = "", Title = "", Artist = "";
        public bool Playing, CanToggle, CanPrev, CanNext;
        public Bitmap Cover;        // 96 px square; owned by the watcher, which may dispose it when the next one comes

        public string Key { get { return AppId + "\u0001" + Title + "\u0001" + Artist; } }
    }

    /// <summary>
    /// The media Windows knows about (music, videos, browser tabs), through the system media controls. It works on
    /// events: nothing runs between them. Everything it raises and every call to it is on the UI thread.
    /// </summary>
    sealed class MediaWatcher : IDisposable
    {
        readonly Action<Action> post;       // runs something on the UI thread
        GlobalSystemMediaTransportControlsSessionManager manager;
        readonly List<GlobalSystemMediaTransportControlsSession> hooked = new List<GlobalSystemMediaTransportControlsSession>();
        GlobalSystemMediaTransportControlsSession picked;
        readonly TypedEventHandler<GlobalSystemMediaTransportControlsSession, MediaPropertiesChangedEventArgs> onProps;
        readonly TypedEventHandler<GlobalSystemMediaTransportControlsSession, PlaybackInfoChangedEventArgs> onPlayback;
        readonly TypedEventHandler<GlobalSystemMediaTransportControlsSessionManager, SessionsChangedEventArgs> onSessions;
        readonly TypedEventHandler<GlobalSystemMediaTransportControlsSessionManager, CurrentSessionChangedEventArgs> onCurrent;
        bool running, again, disposed, started, faked;
        int epoch;                          // counts up with every Stop, so a Start that was overtaken does nothing
        string coverKey = "";

        public MediaInfo Current { get; private set; }
        public event Action Changed;

        public MediaWatcher(Action<Action> post)
        {
            this.post = post;
            onProps = (s, e) => Queue();
            onPlayback = (s, e) => Queue();
            onSessions = (s, e) => Queue();
            onCurrent = (s, e) => Queue();
        }

        public async void Start()
        {
            if (started || disposed) return;
            started = true;
            int mine = ++epoch;
            try
            {
                var m = await Await(GlobalSystemMediaTransportControlsSessionManager.RequestAsync());
                if (disposed || mine != epoch) return;
                manager = m;
                manager.SessionsChanged += onSessions;
                manager.CurrentSessionChanged += onCurrent;
                Queue();
            }
            catch (Exception ex) { Log.Write("Media controls are not available: " + ex.GetType().Name); if (mine == epoch) started = false; }
        }

        /// <summary>Switches off: no handlers stay behind.</summary>
        public void Stop()
        {
            epoch++;
            if (manager != null)
            {
                try { manager.SessionsChanged -= onSessions; manager.CurrentSessionChanged -= onCurrent; } catch (Exception) { }
                manager = null;
            }
            Unhook();
            picked = null;
            started = false;
            var old = Current;
            Current = null;
            if (old != null && old.Cover != null && !faked) old.Cover.Dispose();
            coverKey = "";
        }

        public void Dispose() { disposed = true; Stop(); }

        /// <summary>Developer tool: pretends this is what plays.</summary>
        public void Fake(MediaInfo info) { Current = info; faked = true; }

        void Unhook()
        {
            foreach (var s in hooked)
                try { s.MediaPropertiesChanged -= onProps; s.PlaybackInfoChanged -= onPlayback; } catch (Exception) { }
            hooked.Clear();
        }

        /// <summary>WinRT operations are awaited by hand: the helper that does it for us is not part of the references.</summary>
        static Task<T> Await<T>(IAsyncOperation<T> op)
        {
            var tcs = new TaskCompletionSource<T>();
            op.Completed = (o, status) =>
            {
                try
                {
                    if (status == AsyncStatus.Completed) tcs.TrySetResult(o.GetResults());
                    else if (status == AsyncStatus.Canceled) tcs.TrySetCanceled();
                    else tcs.TrySetException(o.ErrorCode ?? new Exception("WinRT error"));
                }
                catch (Exception ex) { tcs.TrySetException(ex); }
            };
            return tcs.Task;
        }

        /// <summary>Events come from other threads and in bursts: they are joined into one reading.</summary>
        void Queue() { post(Refresh); }

        async void Refresh()
        {
            if (running) { again = true; return; }
            running = true;
            try
            {
                do { again = false; await Read(); } while (again && !disposed && manager != null);
            }
            catch (Exception ex) { Log.Write("Media could not be read: " + ex.GetType().Name); }
            finally { running = false; }
        }

        async Task Read()
        {
            var m = manager;
            if (m == null || disposed) return;
            IReadOnlyList<GlobalSystemMediaTransportControlsSession> all = m.GetSessions();
            // New sessions are listened to; the ones that are gone are let go
            var now = new List<GlobalSystemMediaTransportControlsSession>(all);
            foreach (var s in hooked.ToArray())
                if (!now.Contains(s)) { try { s.MediaPropertiesChanged -= onProps; s.PlaybackInfoChanged -= onPlayback; } catch (Exception) { } hooked.Remove(s); }
            foreach (var s in now)
                if (!hooked.Contains(s)) { s.MediaPropertiesChanged += onProps; s.PlaybackInfoChanged += onPlayback; hooked.Add(s); }

            var cur = m.GetCurrentSession();
            picked = Pick(now, cur);
            if (picked == null) { Set(null); return; }

            var info = new MediaInfo { AppId = picked.SourceAppUserModelId ?? "" };
            var pb = picked.GetPlaybackInfo();
            info.Playing = pb.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            var c = pb.Controls;
            info.CanToggle = c.IsPlayPauseToggleEnabled || (info.Playing ? c.IsPauseEnabled : c.IsPlayEnabled);
            info.CanPrev = c.IsPreviousEnabled;
            info.CanNext = c.IsNextEnabled;
            var p = await Await(picked.TryGetMediaPropertiesAsync());
            if (disposed || manager == null) return;
            info.Title = p.Title ?? "";
            info.Artist = !string.IsNullOrEmpty(p.Artist) ? p.Artist : (p.AlbumArtist ?? "");
            if (info.Title.Length == 0 && info.Artist.Length == 0) { Set(null); return; }
            // The picture is only fetched again when the song changes
            var old = Current;
            if (old != null && old.Cover != null && coverKey == info.Key) info.Cover = old.Cover;
            else
            {
                info.Cover = await LoadCover(p);
                coverKey = info.Key;
            }
            if (disposed || manager == null) { if (info.Cover != null && (old == null || old.Cover != info.Cover)) info.Cover.Dispose(); return; }
            Set(info);
        }

        /// <summary>The one that is playing; if several are, the one Windows calls current; if none, the current one.</summary>
        static GlobalSystemMediaTransportControlsSession Pick(List<GlobalSystemMediaTransportControlsSession> all, GlobalSystemMediaTransportControlsSession cur)
        {
            Func<GlobalSystemMediaTransportControlsSession, bool> playing = s =>
            {
                try { return s.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing; } catch (Exception) { return false; }
            };
            if (cur != null && all.Contains(cur) && playing(cur)) return cur;
            foreach (var s in all) if (playing(s)) return s;
            if (cur != null && all.Contains(cur)) return cur;
            return all.Count > 0 ? all[0] : null;
        }

        static async Task<Bitmap> LoadCover(GlobalSystemMediaTransportControlsSessionMediaProperties p)
        {
            try
            {
                if (p.Thumbnail == null) return null;
                var random = await Await(p.Thumbnail.OpenReadAsync());
                using (random)
                {
                    if (random.Size == 0 || random.Size > (8 << 20)) return null;
                    var reader = new Windows.Storage.Streams.DataReader(random.GetInputStreamAt(0));
                    await Await(reader.LoadAsync((uint)random.Size));
                    var bytes = new byte[random.Size];
                    reader.ReadBytes(bytes);
                    reader.DetachStream();
                    using (var stream = new MemoryStream(bytes))
                    using (var img = Image.FromStream(stream)) return Square(img, 96);
                }
            }
            catch (Exception) { return null; }
        }

        /// <summary>The middle square of a picture, scaled to size.</summary>
        public static Bitmap Square(Image img, int size)
        {
            var b = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            int side = Math.Min(img.Width, img.Height);
            using (var g = Graphics.FromImage(b))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(img, new Rectangle(0, 0, size, size), (img.Width - side) / 2, (img.Height - side) / 2, side, side, GraphicsUnit.Pixel);
            }
            return b;
        }

        void Set(MediaInfo info)
        {
            var old = Current;
            Current = info;
            if (old != null && old.Cover != null && (info == null || info.Cover != old.Cover)) old.Cover.Dispose();
            var h = Changed; if (h != null) h();
        }

        // ------------------------------------------------------------------ keys

        public void Toggle() { Run(s => s.TryTogglePlayPauseAsync()); }
        public void Next() { Run(s => s.TrySkipNextAsync()); }
        public void Previous() { Run(s => s.TrySkipPreviousAsync()); }

        void Run(Func<GlobalSystemMediaTransportControlsSession, IAsyncOperation<bool>> what)
        {
            var s = picked;
            if (s == null) return;
            try { Await(what(s)).ContinueWith(t => { var e = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted); }
            catch (Exception ex) { Log.Write("Media key failed: " + ex.GetType().Name); }
        }
    }
}
