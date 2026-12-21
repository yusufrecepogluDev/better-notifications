using System;
using System.IO;
using System.Media;
using System.Threading;
using Windows.Foundation;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;
using Windows.Storage.Streams;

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

        static readonly object gate = new object(), decoding = new object();
        static SoundPlayer player;
        static int turn;                    // counts up with every sound, so a slow file cannot start after a newer one
        static string loaded = "";          // the decoded file below
        static byte[] loadedWav;
        static string broken = "";          // the last file that failed, not tried again for a minute
        static DateTime brokenAt;

        /// <summary>The user's file could not be played. Comes from another thread.</summary>
        public static event Action FileFailed;

        /// <param name="twice">play it twice, for games where nothing can be drawn on top (built-in sounds only)</param>
        public static void Play(Settings s, bool twice) { Play(s, s.Sound, twice); }

        /// <param name="sound">the one to play: an app can have its own</param>
        public static void Play(Settings s, SoundKind sound, bool twice)
        {
            if (sound == SoundKind.Off || s.Volume <= 0) return;
            try
            {
                int me = Interlocked.Increment(ref turn);
                double volume = s.Volume / 100.0;
                string file = s.SoundFile;
                if (sound == SoundKind.Custom && file.Length > 0) ThreadPool.QueueUserWorkItem(delegate { PlayFile(file, volume, twice, me); });
                else Start(ToWav(Make(sound), volume, twice), me);
            }
            catch (Exception ex) { Log.Write("Sound could not be played: " + ex.GetType().Name); }
        }

        /// <summary>Every sound leaves through here, so a custom file works wherever the bell works.</summary>
        static void Start(byte[] wav, int me)
        {
            lock (gate)
            {
                if (me != turn) return;
                if (player != null) { player.Stop(); player.Dispose(); }
                player = new SoundPlayer(new MemoryStream(wav));
                player.Play();
            }
        }

        static void PlayFile(string path, double volume, bool twice, int me)
        {
            try
            {
                byte[] wav;
                lock (decoding)       // one at a time: in a burst of messages the others find it ready, or are outdated by then
                {
                    if (me != Volatile.Read(ref turn)) return;
                    string key = path + "|" + File.GetLastWriteTimeUtc(path).Ticks;
                    if (key == broken && (DateTime.UtcNow - brokenAt).TotalSeconds < 60) throw new InvalidDataException();
                    if (key != loaded)
                    {
                        try { loadedWav = Decode(path); loaded = key; }
                        catch { broken = key; brokenAt = DateTime.UtcNow; throw; }
                    }
                    wav = loadedWav;
                }
                Start(WithVolume(wav, volume), me);
            }
            catch (Exception ex)
            {
                // A notification should never be silent because of a broken or missing file
                Log.Write("The sound file could not be played (" + ex.GetType().Name + "), playing the bell instead.");
                try
                {
                    Start(ToWav(Make(SoundKind.Bell), volume, twice), me);
                    var h = FileFailed;
                    if (h != null) h();
                }
                catch (Exception ex2) { Log.Write("Sound could not be played: " + ex2.GetType().Name); }
            }
        }

        // ------------------------------------------------------------------ the user's file

        /// <summary>Lets Windows turn the first seconds of any sound or video file into a 16-bit stereo WAV.</summary>
        static byte[] Decode(string path)
        {
            if (!File.Exists(path)) throw new FileNotFoundException();
            var profile = MediaEncodingProfile.CreateWav(AudioEncodingQuality.High);
            profile.Audio = AudioEncodingProperties.CreatePcm(Rate, 2, 16);
            using (var to = new InMemoryRandomAccessStream())
            {
                var file = Wait(StorageFile.GetFileFromPathAsync(Path.GetFullPath(path)));
                using (var from = Wait(file.OpenAsync(FileAccessMode.Read)))
                {
                    var job = Wait(new MediaTranscoder().PrepareStreamTranscodeAsync(from, to, profile));
                    if (!job.CanTranscode) throw new InvalidDataException(job.FailureReason.ToString());
                    var run = job.TranscodeAsync();
                    // No need to go through a whole film for ten seconds of sound
                    ulong enough = (ulong)(44 + Rate * 4 * (MaxSeconds + 1));
                    for (int i = 0; run.Status == AsyncStatus.Started; i++)
                    {
                        if (to.Size > enough || i > 3000) { run.Cancel(); break; }
                        Thread.Sleep(5);
                    }
                    // Cancelling takes a moment, and the streams must stay open until then
                    for (int i = 0; run.Status == AsyncStatus.Started && i < 400; i++) Thread.Sleep(5);
                    if (run.Status == AsyncStatus.Error) throw run.ErrorCode;
                }
                var all = new byte[to.Size];
                using (var r = new DataReader(to.GetInputStreamAt(0))) { Wait(r.LoadAsync((uint)all.Length)); r.ReadBytes(all); }
                return Trim(all);
            }
        }

        static T Wait<T>(IAsyncOperation<T> op)
        {
            for (int i = 0; op.Status == AsyncStatus.Started; i++) { if (i > 2000) { op.Cancel(); throw new TimeoutException(); } Thread.Sleep(5); }
            return op.GetResults();
        }

        /// <summary>Only the samples, with a plain header, at most MaxSeconds long and faded out if cut.</summary>
        static byte[] Trim(byte[] wav)
        {
            long pos = 12;
            while (pos + 8 <= wav.Length && System.Text.Encoding.ASCII.GetString(wav, (int)pos, 4) != "data")
            {
                long size = BitConverter.ToUInt32(wav, (int)pos + 4);
                pos += 8 + size + (size & 1);
            }
            int at = (int)Math.Min(wav.Length, pos + 8);
            int have = (wav.Length - at) / 4, frames = Math.Min(have, (int)(Rate * MaxSeconds));
            if (frames < Rate / 100) throw new InvalidDataException();
            int fade = have > frames ? (int)(Rate * FadeSeconds) : 0;
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                Header(w, frames * 4, 2);
                for (int i = 0; i < frames; i++)
                {
                    double k = fade > 0 && i > frames - fade ? (frames - i) / (double)fade : 1;
                    for (int c = 0; c < 2; c++) w.Write((short)(BitConverter.ToInt16(wav, at + i * 4 + c * 2) * k));
                }
                w.Flush();
                return ms.ToArray();
            }
        }

        static byte[] WithVolume(byte[] wav, double volume)
        {
            var b = (byte[])wav.Clone();
            for (int i = 44; i + 1 < b.Length; i += 2)
            {
                short v = (short)(BitConverter.ToInt16(b, i) * volume);
                b[i] = (byte)v; b[i + 1] = (byte)(v >> 8);
            }
            return b;
        }

        static void Header(BinaryWriter w, int bytes, short channels)
        {
            w.Write(new[] { 'R', 'I', 'F', 'F' }); w.Write(36 + bytes); w.Write(new[] { 'W', 'A', 'V', 'E', 'f', 'm', 't', ' ' });
            w.Write(16); w.Write((short)1); w.Write(channels); w.Write(Rate); w.Write(Rate * 2 * channels); w.Write((short)(2 * channels)); w.Write((short)16);
            w.Write(new[] { 'd', 'a', 't', 'a' }); w.Write(bytes);
        }

        // ------------------------------------------------------------------ built-in sounds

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
                Header(w, len, 1);
                for (int n = 0; n < times; n++)
                    foreach (var v in x) w.Write((short)(Math.Max(-1, Math.Min(1, v * volume * 1.4)) * 32000));
                w.Flush();
                return ms.ToArray();
            }
        }
    }
}
