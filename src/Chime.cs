using System;
using System.IO;
using System.Media;

namespace BetterNotifications
{
    /// <summary>Alert sounds, generated in code so there are no sound files to ship. Custom WAV files also work.</summary>
    static class Chime
    {
        const int Rate = 44100;
        static SoundPlayer player;

        /// <param name="twice">play it twice, for games where nothing can be drawn on top</param>
        public static void Play(Settings s, bool twice)
        {
            if (s.Sound == SoundKind.Off || s.Volume <= 0) return;
            try
            {
                byte[] wav = null;
                if (s.Sound == SoundKind.Custom && File.Exists(s.SoundFile) && new FileInfo(s.SoundFile).Length < 20 * 1024 * 1024)
                    wav = Scale(File.ReadAllBytes(s.SoundFile), s.Volume / 100.0);
                if (wav == null) wav = ToWav(Make(s.Sound), s.Volume / 100.0, twice);
                if (player != null) { player.Stop(); player.Dispose(); }
                player = new SoundPlayer(new MemoryStream(wav));
                player.Play();
            }
            catch (Exception ex) { Log.Write("Sound could not be played: " + ex.GetType().Name); }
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

        /// <summary>Applies the volume to a 16-bit PCM WAV; other formats are played as they are.</summary>
        public static byte[] Scale(byte[] wav, double volume)
        {
            int p = 12; bool pcm16 = false;
            while (p + 8 <= wav.Length)
            {
                int id = BitConverter.ToInt32(wav, p), size = BitConverter.ToInt32(wav, p + 4);
                if (size < 0) break;
                if (id == 0x20746D66 && p + 24 <= wav.Length) pcm16 = BitConverter.ToInt16(wav, p + 8) == 1 && BitConverter.ToInt16(wav, p + 22) == 16;
                if (id == 0x61746164)
                {
                    if (!pcm16) break;
                    long end = Math.Min(wav.Length, (long)p + 8 + size);
                    for (long i = p + 8; i + 1 < end; i += 2)
                    {
                        short v = (short)((short)(wav[i] | wav[i + 1] << 8) * volume);
                        wav[i] = (byte)v; wav[i + 1] = (byte)(v >> 8);
                    }
                    break;
                }
                long next = (long)p + 8 + size + (size & 1);
                if (next > wav.Length) break;
                p = (int)next;
            }
            return wav;
        }
    }
}
