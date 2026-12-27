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
        public string AppId = "", Title = "", Artist = "", Album = "";
        public bool Video;           // Windows was told it is a video
        public bool Playing, CanToggle, CanPrev, CanNext, CanSeek;
        public TimeSpan Position, Length, StartTime;
        public DateTime PositionAt;
        public double PlaybackRate = 1;
        public long? Stamp;          // when the position held, on Clock; null: only PositionAt is known
        internal static Func<long> Clock = Recent.Ticks;      // counts through sleep and cannot be set, unlike the time of day
        public Bitmap Cover;        // 160 px square; owned by the watcher, which may dispose it when the next one comes

        public string Key { get { return AppId + "\u0001" + Title + "\u0001" + Artist; } }
        public bool HasTimeline { get { return Length >= TimeSpan.FromSeconds(1); } }
        /// <summary>The age of a report, taken when it arrives, becomes a moment on Clock.</summary>
        public static long StampFor(DateTime positionAt, DateTime utcNow) { return Clock() - Math.Max(0, (long)(utcNow - positionAt).TotalMilliseconds); }

        public TimeSpan PositionNow()
        {
            if (Stamp == null || PositionAt == DateTime.MinValue) return PositionNow(DateTime.UtcNow);
            return PositionNow(PositionAt.AddMilliseconds(Clock() - Stamp.Value));
        }

        public TimeSpan PositionNow(DateTime utcNow) { return PositionNow(Position, Length, PositionAt, Playing, PlaybackRate, utcNow); }

        /// <summary>Where the track is now: while playing it moves forward from PositionAt at the playback rate, kept within 0..Length.</summary>
        public static TimeSpan PositionNow(TimeSpan position, TimeSpan length, DateTime positionAt, bool playing, double rate, DateTime utcNow)
        {
            if (length <= TimeSpan.Zero) return TimeSpan.Zero;
            double ticks = position.Ticks;
            if (playing && positionAt != DateTime.MinValue)
            {
                double speed = rate > 0 && !double.IsInfinity(rate) ? rate : 1;
                double elapsed = (utcNow - positionAt).Ticks;
                if (elapsed > 0) ticks += elapsed * speed;
            }
            if (ticks <= 0) return TimeSpan.Zero;
            if (ticks >= length.Ticks) return length;
            return TimeSpan.FromTicks((long)Math.Round(ticks));
        }
    }

    /// <summary>
    /// Decides which picture belongs to the song that is shown. Windows reports a new title first and the new picture a
    /// little later, so a picture that has not changed along with the title is only kept for now and read again.
    /// Pure, so it can be tested with made-up pictures (hashes).
    /// </summary>
    sealed class CoverTracker
    {
        public enum Outcome { Stale, Same, Replaced }
        public const int Retries = 2;
        public static readonly int[] RetryMs = { 700, 2500 };

        int seq, tries;
        bool provisional;
        public string Key = "", Hash;           // of the shown song and its picture (null: none, the placeholder is drawn)

        /// <summary>Call before reading the picture; only the newest reading may change anything.</summary>
        public int Begin() { return ++seq; }

        public Outcome Apply(int ticket, string key, string hash)
        {
            if (ticket != seq) return Outcome.Stale;
            if (key != Key)
            {
                string before = Hash;
                Key = key; Hash = hash; tries = 0;
                provisional = hash == null || (before != null && before == hash);       // the same picture as the song before, or none: it may not have arrived yet
                return before != null && before == hash ? Outcome.Same : Outcome.Replaced;
            }
            if (hash == Hash) return Outcome.Same;
            Hash = hash;
            provisional = hash == null;
            return Outcome.Replaced;
        }

        /// <summary>The picture is read again a moment later, twice at most; the same album really does share one picture.</summary>
        public bool WantRetry { get { return provisional && tries < Retries; } }
        public int RetryDelay { get { return RetryMs[Math.Min(tries, RetryMs.Length - 1)]; } }
        public void Retried() { tries++; if (tries >= Retries) provisional = false; }
        public void Reset() { seq++; Key = ""; Hash = null; provisional = false; tries = 0; }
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
        readonly TypedEventHandler<GlobalSystemMediaTransportControlsSession, TimelinePropertiesChangedEventArgs> onTimeline;
        readonly TypedEventHandler<GlobalSystemMediaTransportControlsSessionManager, SessionsChangedEventArgs> onSessions;
        readonly TypedEventHandler<GlobalSystemMediaTransportControlsSessionManager, CurrentSessionChangedEventArgs> onCurrent;
        bool running, again, disposed, started, faked;
        int epoch;                          // counts up with every Stop, so a Start that was overtaken does nothing
        readonly CoverTracker covers = new CoverTracker();
        bool retrying;

        public MediaInfo Current { get; private set; }
        public event Action Changed;
        public event Action TimelineChanged;

        public MediaWatcher(Action<Action> post)
        {
            this.post = post;
            onProps = (s, e) => Queue();
            onPlayback = (s, e) => Queue();
            onTimeline = (s, e) => post(delegate { if (s == picked) RefreshTimeline(); });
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
            covers.Reset();
        }

        public void Dispose() { disposed = true; Stop(); }

        /// <summary>Developer tool: pretends this is what plays.</summary>
        public void Fake(MediaInfo info) { Current = info; faked = true; }

        void Unhook()
        {
            foreach (var s in hooked)
                try { s.MediaPropertiesChanged -= onProps; s.PlaybackInfoChanged -= onPlayback; s.TimelinePropertiesChanged -= onTimeline; } catch (Exception) { }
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
                if (!now.Contains(s)) { try { s.MediaPropertiesChanged -= onProps; s.PlaybackInfoChanged -= onPlayback; s.TimelinePropertiesChanged -= onTimeline; } catch (Exception) { } hooked.Remove(s); }
            foreach (var s in now)
                if (!hooked.Contains(s)) { s.MediaPropertiesChanged += onProps; s.PlaybackInfoChanged += onPlayback; s.TimelinePropertiesChanged += onTimeline; hooked.Add(s); }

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
            info.CanSeek = c.IsPlaybackPositionEnabled;
            info.PlaybackRate = pb.PlaybackRate.HasValue && pb.PlaybackRate.Value > 0 ? pb.PlaybackRate.Value : 1;
            info.Video = pb.PlaybackType == Windows.Media.MediaPlaybackType.Video;
            var p = await Await(picked.TryGetMediaPropertiesAsync());
            if (disposed || manager == null) return;
            info.Title = p.Title ?? "";
            info.Album = p.AlbumTitle ?? "";
            info.Artist = !string.IsNullOrEmpty(p.Artist) ? p.Artist : (p.AlbumArtist ?? "");
            if (info.Title.Length == 0 && info.Artist.Length == 0) { Set(null); return; }
            // The picture is read on every change and compared with the one shown: Windows may deliver it after the title
            int ticket = covers.Begin();
            byte[] bytes = await LoadBytes(p);
            if (disposed || manager == null) return;
            var outcome = covers.Apply(ticket, info.Key, bytes == null ? null : Hash(bytes));
            if (outcome == CoverTracker.Outcome.Stale) return;
            var old = Current;
            if (outcome == CoverTracker.Outcome.Same && old != null && old.Cover != null) info.Cover = old.Cover;
            else info.Cover = bytes == null ? null : Picture(bytes);
            ReadTimeline(picked, info, old, false);
            Set(info);
            if (covers.WantRetry && !retrying) Retry();
        }

        /// <summary>Updates position and length alone when Windows reports a timeline change, without reading the cover again.</summary>
        void RefreshTimeline()
        {
            if (disposed || manager == null || picked == null) return;
            var old = Current;
            if (old == null) return;
            var info = new MediaInfo
            {
                AppId = old.AppId, Title = old.Title, Artist = old.Artist, Album = old.Album, Video = old.Video,
                Playing = old.Playing, CanToggle = old.CanToggle, CanPrev = old.CanPrev, CanNext = old.CanNext,
                CanSeek = old.CanSeek, PlaybackRate = old.PlaybackRate,
                Cover = old.Cover,
            };
            try
            {
                var pb = picked.GetPlaybackInfo();
                if (pb != null)
                {
                    if (pb.Controls != null) info.CanSeek = pb.Controls.IsPlaybackPositionEnabled;
                    info.PlaybackRate = pb.PlaybackRate.HasValue && pb.PlaybackRate.Value > 0 ? pb.PlaybackRate.Value : 1;
                }
                if (!ReadTimeline(picked, info, old, true)) return;
            }
            catch (Exception) { return; }
            Set(info, true);
        }

        static bool ReadTimeline(GlobalSystemMediaTransportControlsSession s, MediaInfo info, MediaInfo old, bool fromEvent)
        {
            GlobalSystemMediaTransportControlsSessionTimelineProperties tl;
            try { tl = s.GetTimelineProperties(); } catch (Exception) { return false; }
            if (tl == null) return false;
            TimeSpan start = tl.StartTime, len = tl.EndTime - start;
            if (len <= TimeSpan.Zero) return true;
            TimeSpan pos = tl.Position - start;
            if (pos < TimeSpan.Zero) pos = TimeSpan.Zero;
            if (pos > len) pos = len;
            info.StartTime = start;
            info.Length = len;
            info.Position = pos;
            DateTime at = tl.LastUpdatedTime.UtcDateTime;
            // Players that leave LastUpdatedTime unset produce year 1601 (or 0001); keep the previous clock mark while nothing moved
            if (at.Year >= 2000) info.PositionAt = at;
            else if (!fromEvent && old != null && old.Key == info.Key && old.Position == pos && old.Playing == info.Playing && old.PositionAt != DateTime.MinValue) info.PositionAt = old.PositionAt;
            else info.PositionAt = DateTime.UtcNow;
            // The same report read again keeps the moment it was first given
            info.Stamp = old != null && old.Stamp != null && old.Key == info.Key && old.Position == pos && old.PositionAt == info.PositionAt ? old.Stamp : MediaInfo.StampFor(info.PositionAt, DateTime.UtcNow);
            return true;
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

        void Retry()
        {
            retrying = true;
            int ms = covers.RetryDelay;
            covers.Retried();
            Task.Delay(ms).ContinueWith(t => post(delegate { retrying = false; if (!disposed && manager != null) Queue(); }));
        }

        static string Hash(byte[] b) { using (var sha = System.Security.Cryptography.SHA1.Create()) return Convert.ToBase64String(sha.ComputeHash(b)); }

        static Bitmap Picture(byte[] bytes)
        {
            try { using (var stream = new MemoryStream(bytes)) using (var img = Image.FromStream(stream)) return Square(img, 160); }
            catch (Exception) { return null; }
        }

        static async Task<byte[]> LoadBytes(GlobalSystemMediaTransportControlsSessionMediaProperties p)
        {
            try
            {
                if (p.Thumbnail == null) return null;
                var random = await Await(p.Thumbnail.OpenReadAsync());
                using (random)
                {
                    if (random.Size == 0 || random.Size > (8 << 20)) return null;
                    using (var input = random.GetInputStreamAt(0))
                    using (var reader = new Windows.Storage.Streams.DataReader(input))
                    {
                        await Await(reader.LoadAsync((uint)random.Size));
                        var bytes = new byte[random.Size];
                        reader.ReadBytes(bytes);
                        reader.DetachStream();
                        return bytes;
                    }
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

        void Set(MediaInfo info, bool timelineOnly = false)
        {
            var old = Current;
            Current = info;
            if (old != null && old.Cover != null && (info == null || info.Cover != old.Cover)) old.Cover.Dispose();
            var h = timelineOnly ? TimelineChanged : Changed; if (h != null) h();
        }

        // ------------------------------------------------------------------ keys

        public void Toggle() { Run(s => s.TryTogglePlayPauseAsync()); }
        public void Next() { Run(s => s.TrySkipNextAsync()); }
        public void Previous() { Run(s => s.TrySkipPreviousAsync()); }
        public void Seek(long ticks) { Run(s => s.TryChangePlaybackPositionAsync(ticks)); }

        void Run(Func<GlobalSystemMediaTransportControlsSession, IAsyncOperation<bool>> what)
        {
            var s = picked;
            if (s == null) return;
            try { Await(what(s)).ContinueWith(t => { var e = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted); }
            catch (Exception ex) { Log.Write("Media key failed: " + ex.GetType().Name); }
        }
    }
}
