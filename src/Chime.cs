using System;
using System.IO;
using System.Media;
using System.Threading;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace BetterNotifications
{
    /// <summary>
    /// Alert sounds. The built-in ones are generated in code, so there are no sound files to ship. The user's own
    /// file can be anything Windows can play: MP3, WAV, M4A, or the sound of a video.
    /// </summary>
    static class Chime
    {
        public static readonly string[] FileTypes = { "mp3", "wav", "m4a", "mp4", "aac", "wma", "flac", "ogg", "opus", "oga", "webm", "mkv", "mov", "avi", "wmv", "m4v", "3gp", "aif", "aiff" };
        const int Rate = 44100;
        const double MaxSeconds = 10, FadeSeconds = 1.5;      // someone may pick a whole song

        static readonly object gate = new object();
        static SoundPlayer player;
        static MediaPlayer media;
        static MediaSource source;
        static Timer limit;

        /// <summary>The user's file could not be played. Comes from another thread.</summary>
        public static event Action FileFailed;

        /// <param name="twice">play it twice, for games where nothing can be drawn on top (built-in sounds only)</param>
        public static void Play(Settings s, bool twice)
        {
            if (s.Sound == SoundKind.Off || s.Volume <= 0) return;
            try
            {
                Stop();
                if (s.Sound == SoundKind.Custom && s.SoundFile.Length > 0) PlayFile(s.SoundFile, s.Volume / 100.0, twice);
                else PlayBuiltIn(s.Sound, s.Volume / 100.0, twice);
            }
            catch (Exception ex) { Log.Write("Sound could not be played: " + ex.GetType().Name); }
        }

        static void PlayBuiltIn(SoundKind kind, double volume, bool twice)
        {
            lock (gate)
            {
                player = new SoundPlayer(new MemoryStream(ToWav(Make(kind), volume, twice)));
                player.Play();
            }
        }

        static void PlayFile(string path, double volume, bool twice)
        {
            MediaPlayer m = null;
            try
            {
                if (!File.Exists(path)) throw new FileNotFoundException();
                m = new MediaPlayer { AudioCategory = MediaPlayerAudioCategory.SoundEffects, Volume = volume };
                var me = m;
                m.CommandManager.IsEnabled = false;       // no entry in the Windows volume flyout, no media keys
                long started = DateTime.UtcNow.Ticks;
                bool opened = false;
                m.MediaFailed += (p, e) => Later(() => { if (Stop(me)) Failed(e.Error.ToString(), volume, twice); });
                m.MediaEnded += (p, e) => Later(() => Stop(me));
                var tick = new Timer(delegate
                {
                    Guarded(() =>
                    {
                        // MediaOpened does not come for every file, so look at the player itself
                        if (!Volatile.Read(ref opened) && (me.PlaybackSession.Position > TimeSpan.Zero || me.PlaybackSession.NaturalDuration > TimeSpan.Zero))
                        {
                            Interlocked.Exchange(ref started, DateTime.UtcNow.Ticks);
                            Volatile.Write(ref opened, true);
                        }
                        double at = (DateTime.UtcNow.Ticks - Interlocked.Read(ref started)) / (double)TimeSpan.TicksPerSecond;
                        // Some broken files never report an error, they just never open
                        if (!Volatile.Read(ref opened)) { if (at > 6 && Stop(me)) Failed("does not open", volume, twice); }
                        else if (at >= MaxSeconds) Stop(me);
                        else if (at > MaxSeconds - FadeSeconds) me.Volume = volume * (MaxSeconds - at) / FadeSeconds;
                    });
                }, null, 100, 50);
                // Nothing that talks to the player runs inside the lock: it can stall, and the card must not wait for it
                var file = MediaSource.CreateFromUri(new Uri(path));
                lock (gate) { media = m; limit = tick; source = file; }
                m.Source = file;
                m.Play();
            }
            catch (Exception ex) { if (m == null || Stop(m)) Failed(ex.GetType().Name, volume, twice); }
        }

        static void Later(Action a) { ThreadPool.QueueUserWorkItem(delegate { Guarded(a); }); }

        static void Guarded(Action a)
        {
            try { a(); } catch (Exception ex) { Log.Write("Sound: " + ex.GetType().Name); }
        }

        /// <summary>A notification should never be silent because of a broken or missing file.</summary>
        static void Failed(string why, double volume, bool twice)
        {
            Log.Write("The sound file could not be played (" + why + "), playing the bell instead.");
            PlayBuiltIn(SoundKind.Bell, volume, twice);
            var h = FileFailed;
            if (h != null) h();
        }

        static void Stop()
        {
            MediaPlayer m;
            lock (gate)
            {
                if (player != null) { player.Stop(); player.Dispose(); player = null; }
                m = media;
            }
            if (m != null) Stop(m);
        }

        /// <returns>false if something else is playing by now</returns>
        static bool Stop(MediaPlayer m)
        {
            MediaSource file;
            lock (gate)
            {
                if (media != m) return false;
                media = null;
                limit.Dispose();
                file = source; source = null;
            }
            // Closing can take seconds after a broken file, so nobody waits for it
            Later(() => { try { m.Volume = 0; m.Dispose(); } finally { if (file != null) file.Dispose(); } });
            return true;
        }

        static double[] Make(SoundKind kind)
        {
            switch (kind)
            {
                case SoundKind.Drop: return Notes(0.5, 11, 0.25, new[] { 880.0, 1318.5 }, new[] { 0.0, 0.09 });
                case SoundKind.Knock: return Notes(0.35, 34, 0.6, new[] { 230.0, 230.0 }, new[] { 0.0, 0.13 });
                default: return Notes(0.75, 7.5, 0.25, new[] { 1318.5, 1661.2, 1975.5 }, new[] { 0.0, 0.11, 0.22 });
            }
        }

        static double[] Notes(double seconds, double decay, double overtone, double[] freq, double[] start)
        {
            var buf = new double[(int)(Rate * seconds)];
            for (int i = 0; i < freq.Length; i++)
            {
                int s0 = (int)(start[i] * Rate);
                for (int j = s0; j < buf.Length; j++)
                {
                    double t = (j - s0) / (double)Rate, w = 2 * Math.PI * freq[i] * t;
                    buf[j] += 0.32 * Math.Exp(-t * decay) * Math.Min(1, t / 0.004) * (Math.Sin(w) + overtone * Math.Sin(2 * w));
                }
            }
            return buf;
        }

        static byte[] ToWav(double[] x, double volume, bool twice)
        {
            int times = twice ? 2 : 1, len = x.Length * 2 * times;
            using (var ms = new MemoryStream(44 + len))
            using (var w = new BinaryWriter(ms))
            {
                w.Write(0x46464952); w.Write(36 + len); w.Write(0x45564157);            // RIFF, WAVE
                w.Write(0x20746D66); w.Write(16); w.Write((short)1); w.Write((short)1); // fmt: PCM, mono
                w.Write(Rate); w.Write(Rate * 2); w.Write((short)2); w.Write((short)16);
                w.Write(0x61746164); w.Write(len);                                      // data
                for (int n = 0; n < times; n++)
                    foreach (var v in x) w.Write((short)(Math.Max(-1, Math.Min(1, v * volume * 1.4)) * 32000));
                w.Flush();
                return ms.ToArray();
            }
        }
    }
}
