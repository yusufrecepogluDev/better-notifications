using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace BetterNotifications
{
    sealed class LyricLine
    {
        public readonly TimeSpan At;
        public readonly string Text;        // empty: a pause
        public LyricLine(TimeSpan at, string text) { At = at; Text = text; }
    }

    /// <summary>What LRCLIB has for a song. Never written to disk or to the log.</summary>
    sealed class Lyrics
    {
        public LyricLine[] Timed;           // in order; null: the words have no times
        public string[] Plain;              // only if Timed is null
        public bool Instrumental;
        public bool Empty { get { return !Instrumental && Timed == null && Plain == null; } }
    }

    /// <summary>The LRC format: "[mm:ss.xx]words", several stamps on one line, [offset:ms], word stamps in angle brackets.</summary>
    static class Lrc
    {
        public const int MostLines = 600, MostChars = 300;
        static readonly Regex Stamp = new Regex(@"\G\s*\[([0-9]{1,3}):([0-5]?[0-9])(?:[.:]([0-9]{1,3}))?\]");
        static readonly Regex Offset = new Regex(@"^\s*\[offset:\s*([+-]?[0-9]{1,7})\s*\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex Word = new Regex(@"<[0-9]{1,3}:[0-9]{1,2}(?:[.:][0-9]{1,3})?>");

        /// <summary>One line of words: no control characters, nothing that is not a character, one space between words, not endless.</summary>
        public static string Clean(string s)
        {
            var sb = new StringBuilder();
            s = s ?? "";
            for (int i = 0; i < s.Length && sb.Length < MostChars; i++)
            {
                char c = s[i];
                int code = c;
                if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) code = char.ConvertToUtf32(c, s[++i]);
                // half a pair, U+FFFF and the like make addresses and comparing fail
                bool broken = code >= 0xD800 && code <= 0xDFFF || (code & 0xFFFF) >= 0xFFFE || code >= 0xFDD0 && code <= 0xFDEF;
                if (broken || code <= 0xFFFF && char.IsWhiteSpace(c)) { if (sb.Length > 0 && sb[sb.Length - 1] != ' ') sb.Append(' '); }
                else if (code > 0xFFFF) sb.Append(char.ConvertFromUtf32(code));
                else if (c != '\uFEFF' && !char.IsControl(c)) sb.Append(c);
            }
            return sb.ToString().Trim();
        }

        static readonly string[] Ends = { "\r\n", "\n", "\r" };
        public static string[] SplitLines(string s) { return s.Replace("\uFEFF", "").Split(Ends, StringSplitOptions.None); }

        /// <returns>the lines in the order they are sung; null if none has a time</returns>
        public static LyricLine[] Parse(string lrc)
        {
            if (lrc == null) return null;
            var lines = SplitLines(lrc);
            int offset = 0;
            foreach (var line in lines) { var m = Offset.Match(line); if (m.Success) offset = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture); }
            var found = new List<LyricLine>();
            foreach (var line in lines)
            {
                var times = new List<double>();
                int end = 0;
                for (var m = Stamp.Match(line, 0); m.Success; m = Stamp.Match(line, end))
                {
                    string part = m.Groups[3].Value;
                    double ms = int.Parse(m.Groups[1].Value) * 60000.0 + int.Parse(m.Groups[2].Value) * 1000 + (part.Length == 0 ? 0 : int.Parse(part.PadRight(3, '0')));
                    times.Add(Math.Max(0, ms - offset));        // a positive offset shows the words sooner
                    end = m.Index + m.Length;
                }
                if (times.Count == 0) continue;
                string text = Clean(Word.Replace(line.Substring(end), " "));
                foreach (var t in times) if (found.Count < MostLines) found.Add(new LyricLine(TimeSpan.FromMilliseconds(t), text));
            }
            return found.Count == 0 ? null : found.OrderBy(x => x.At).ToArray();       // OrderBy keeps the order of equal times
        }
    }

    /// <summary>A song as it is asked for.</summary>
    sealed class Song
    {
        public readonly string Artist, Title, Album;
        public readonly int Seconds;
        internal readonly string Key;       // what makes it the same song, with a length within LyricsData.Close
        public Song(string artist, string title, string album, int seconds)
        {
            Artist = artist; Title = title; Album = album; Seconds = seconds;
            Key = SongQuery.Norm(artist) + "\u0001" + SongQuery.Norm(title);
        }
        public bool Same(Song o) { return o != null && Key == o.Key && Math.Abs(Seconds - o.Seconds) <= LyricsData.Close; }
    }

    /// <summary>
    /// What Windows says is playing, made into a song to ask for. Browsers put odd things into the fields. When in doubt it
    /// is not a song: nothing is sent, which is better than sending a video's title or showing the words of another song.
    /// </summary>
    static class SongQuery
    {
        public const int Shortest = 30, Longest = 15 * 60;
        // Words that say nothing about which song it is; a bracket or a tail made only of these is dropped
        static readonly HashSet<string> Noise = new HashSet<string>(("official officiel oficial resmi offizielles video videoclip clip klip music musik musique müzik "
            + "lyric lyrics letra paroles sözleri audio hd hq 4k 1080p 720p visualizer visualiser mv full with").Split(' '));
        static readonly Regex Bracket = new Regex(@"[\(\[\{【][^\(\)\[\]\{\}【】]*[\)\]\}】]");
        static readonly Regex Dash = new Regex(@"\s+[-–—]\s+");
        // Programs that play music and nothing else worth hiding: their title and artist are enough
        static readonly Regex Players = new Regex(@"^(spotify(\.exe)?|spotifyab\.spotifymusic_.*|appleinc\.applemusicwin_.*|appleinc\.itunes_.*|itunes(\.exe)?|tidal(\.exe)?|com\.squirrel\.tidal\.tidal"
            + @"|deezer(\.exe)?|com\.deezer\.deezer-desktop|deezer\.62021768415af_q7m17pa7q8kj0!deezer\.music|microsoft\.zunemusic_.*|wmplayer\.exe|foobar2000(\.exe)?|musicbee(\.exe)?|aimp(\.exe)?|winamp(\.exe)?)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex Guests = new Regex(@"[\(\[]\s*(feat|ft|featuring)\b[^\)\]]*[\)\]]|\s(feat\.|ft\.|featuring)\s.*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // What stands where an album should when there is none
        static readonly HashSet<string> NoAlbum = new HashSet<string> { "null", "undefined", "unknown", "unknown album", "n a" };
        // Browsers and sites that give their own name as artist and album alike
        static readonly HashSet<string> Places = new HashSet<string> { "chrome", "google chrome", "edge", "microsoft edge", "firefox", "mozilla firefox", "brave", "opera", "opera gx", "vivaldi",
            "youtube", "youtube music", "google drive", "vimeo", "twitch", "facebook", "instagram", "tiktok", "twitter", "x", "reddit", "netflix", "soundcloud", "loom", "zoom", "dailymotion" };
        static readonly Regex Host = new Regex(@"^([\p{L}0-9-]+\.)+[a-z]{2,}(/\S*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>Does it name an album: it is what lets a program that is not a music player send anything.</summary>
        static bool IsAlbum(string album, string artist)
        {
            string a = Norm(album);
            return a.Length > 0 && !NoAlbum.Contains(a) && !Host.IsMatch(album) && !(a == Norm(artist) && Places.Contains(a));
        }

        static bool IsNoise(string s)
        {
            var words = s.ToLowerInvariant().Split(new[] { ' ', '/', '-', '.', '(', ')', '[', ']', '{', '}', '【', '】' }, StringSplitOptions.RemoveEmptyEntries);
            return words.Length > 0 && words.All(Noise.Contains);
        }

        /// <summary>For comparing: no case, Latin accents, punctuation, guests or leading "the".</summary>
        public static string Norm(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in Guests.Replace(Lrc.Clean(s), "").Replace("&", " and ").Normalize(NormalizationForm.FormD))
            {
                if (c >= '\u0300' && c <= '\u036F') continue;       // only these: marks of other scripts change the word
                if (char.IsLetterOrDigit(c) || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.SpacingCombiningMark)
                    sb.Append(c == 'ı' ? 'i' : char.ToLowerInvariant(c));
                else if ((c == '#' || c == '+' || c == '♯') && sb.Length > 0 && sb[sb.Length - 1] != ' ') sb.Append(c == '+' ? '+' : '#');     // "C#" is not "C"
                else if (sb.Length > 0 && sb[sb.Length - 1] != ' ') sb.Append(' ');
            }
            string r = sb.ToString().Trim().Normalize(NormalizationForm.FormC);
            return r.StartsWith("the ", StringComparison.Ordinal) ? r.Substring(4) : r;
        }

        /// <returns>null: not something to ask for</returns>
        public static Song Of(string appId, string artist, string title, string album, TimeSpan length, bool video)
        {
            if (length.TotalSeconds < Shortest || length.TotalSeconds > Longest) return null;
            var kind = AppCatalog.KindOf(appId);
            if (kind == AppKind.Chat) return null;
            if (video && kind != AppKind.Browser) return null;
            artist = Lrc.Clean(artist); title = Lrc.Clean(title); album = Lrc.Clean(album);
            // Spotify names its advertisements like songs
            if ((appId ?? "").StartsWith("spotify", StringComparison.OrdinalIgnoreCase) && (title.Equals("Advertisement", StringComparison.OrdinalIgnoreCase)
                || artist.Equals("Advertisement", StringComparison.OrdinalIgnoreCase) || album.Length == 0 && artist.Equals("Spotify", StringComparison.OrdinalIgnoreCase))) return null;
            if (!Players.IsMatch(appId ?? ""))
            {
                // Anything else plays meetings, messages and private videos too: it has to name an album, or be a channel only
                // music has. What the title looks like never counts
                bool topic = artist.EndsWith(" - Topic", StringComparison.OrdinalIgnoreCase), vevo = artist.Length > 4 && artist.EndsWith("VEVO", StringComparison.Ordinal);
                if (!topic && !vevo && !IsAlbum(album, artist)) return null;
                if (topic) artist = artist.Substring(0, artist.Length - 8).Trim();
                if (vevo) artist = artist.Substring(0, artist.Length - 4).Trim();
                string bare = Lrc.Clean(Bracket.Replace(title, m => IsNoise(m.Value) ? " " : m.Value));
                var tail = bare.Split('|');
                if (tail.Length > 1 && tail.Skip(1).All(IsNoise)) bare = tail[0].Trim();
                var parts = Dash.Split(bare).ToList();
                while (parts.Count > 1 && IsNoise(parts[parts.Count - 1])) parts.RemoveAt(parts.Count - 1);
                title = string.Join(" - ", parts);
                var cut = Dash.Match(title);
                if (cut.Success)
                {
                    string left = title.Substring(0, cut.Index).Trim(), right = title.Substring(cut.Index + cut.Length).Trim(), who = Norm(artist).Replace(" ", "");
                    if (Norm(left).Replace(" ", "") == who) { artist = left; title = right; }
                    else if (Norm(right).Replace(" ", "") == who) { artist = right; title = left; }
                }
            }
            return Norm(artist).Length == 0 || Norm(title).Length == 0 ? null : new Song(artist, title, album, (int)Math.Round(length.TotalSeconds));
        }
    }

    /// <summary>What goes to LRCLIB and what comes back. An answer that is not exactly as expected is no answer.</summary>
    static class LyricsData
    {
        public const string Base = "https://lrclib.net/api/";
        public const int Close = 3;     // seconds by which lengths may differ

        public static string GetUrl(Song s)
        {
            return Base + "get?artist_name=" + Uri.EscapeDataString(s.Artist) + "&track_name=" + Uri.EscapeDataString(s.Title)
                + "&album_name=" + Uri.EscapeDataString(s.Album) + "&duration=" + s.Seconds.ToString(CultureInfo.InvariantCulture);
        }

        public static string SearchUrl(Song s) { return Base + "search?track_name=" + Uri.EscapeDataString(s.Title) + "&artist_name=" + Uri.EscapeDataString(s.Artist); }

        sealed class Entry { public string Title, Artist; public double Seconds; public Lyrics Words; }

        static Entry Read(object o)
        {
            var d = o as Dictionary<string, object>;
            object instrumental, seconds, plain, synced;
            if (d == null || !d.TryGetValue("instrumental", out instrumental) || !(instrumental is bool) || !d.TryGetValue("duration", out seconds)
                || !(seconds is int || seconds is long || seconds is decimal || seconds is double)) return null;
            d.TryGetValue("plainLyrics", out plain);
            d.TryGetValue("syncedLyrics", out synced);
            if (plain != null && !(plain is string) || synced != null && !(synced is string)) return null;
            var w = new Lyrics { Instrumental = (bool)instrumental };
            if (!w.Instrumental)
            {
                w.Timed = Lrc.Parse((string)synced);
                if (w.Timed != null && w.Timed.All(x => x.Text.Length == 0)) w.Timed = null;
                if (w.Timed == null && plain != null)
                {
                    var lines = Lrc.SplitLines((string)plain).Take(Lrc.MostLines).Select(Lrc.Clean).ToArray();
                    if (lines.Any(x => x.Length > 0)) w.Plain = lines;
                }
            }
            return new Entry { Title = Json.At(d, "trackName") as string, Artist = Json.At(d, "artistName") as string, Seconds = Convert.ToDouble(seconds, CultureInfo.InvariantCulture), Words = w };
        }

        static object Parse(byte[] bytes) { return bytes == null ? null : Json.Parse(Encoding.UTF8.GetString(bytes)); }

        static bool Matches(Entry e, Song s) { return SongQuery.Norm(e.Artist) + "\u0001" + SongQuery.Norm(e.Title) == s.Key && Math.Abs(e.Seconds - s.Seconds) <= Close; }

        /// <returns>the words (Empty: none for this song), or null if this is not an answer</returns>
        public static Lyrics ParseGet(byte[] bytes, Song s)
        {
            var e = Read(Parse(bytes));
            return e == null ? null : Matches(e, s) ? e.Words : new Lyrics();
        }

        /// <summary>Only a result with the same title and artist and about the same length is taken.</summary>
        public static Lyrics ParseSearch(byte[] bytes, Song s)
        {
            var list = Parse(bytes) as System.Collections.IList;
            if (list == null) return null;
            var best = list.Cast<object>().Select(Read).Where(e => e != null && !e.Words.Empty && Matches(e, s))
                .OrderBy(e => e.Words.Timed != null ? 0 : e.Words.Plain != null ? 1 : 2).ThenBy(e => Math.Abs(e.Seconds - s.Seconds)).FirstOrDefault();
            return best == null ? new Lyrics() : best.Words;
        }
    }

    enum LyricsState { Nothing, NotMusic, Paused, Loading, Found, None, Failed, Offline, Off }

    /// <summary>
    /// The words of the song the open page asks about, and of the last few, in memory only. It has no timer of its own: the
    /// page calls Poll while it is open, and nothing is sent after Leave. UI thread only; answers are brought there by "post".
    /// </summary>
    sealed class LyricsService : IDisposable
    {
        public const int TimeoutMs = 10000, MaxBytes = 1024 * 1024, MostKept = 24;
        /// <summary>A song is asked for once it has stayed this long, so skipping through songs sends nothing.</summary>
        public static readonly TimeSpan Settle = TimeSpan.FromSeconds(1), FirstWait = TimeSpan.FromMinutes(1), LongestWait = TimeSpan.FromMinutes(60);
        public static readonly TimeSpan AgainWait = TimeSpan.FromSeconds(5), TooManyWait = TimeSpan.FromSeconds(60);

        sealed class Known { public Song Song; public Lyrics Words; }       // Words null: "get" had nothing, "search" is still to be asked

        readonly Action<Action> post;
        readonly Func<TimeSpan> uptime;
        readonly List<Known> kept = new List<Known>();                     // newest last
        readonly Dictionary<Song, CancellationTokenSource> asking = new Dictionary<Song, CancellationTokenSource>();
        Song wanted;
        TimeSpan? due;                  // when the wanted song is to be sent
        TimeSpan retryAt, againAt, tooManyUntil;
        bool playing = true, sent, off;     // sent: the wanted song has had its turn
        /// <summary>Reads an answer (get or search). Tests make it fail.</summary>
        internal Func<byte[], Song, bool, Lyrics> Read = (body, song, search) => search ? LyricsData.ParseSearch(body, song) : LyricsData.ParseGet(body, song);
        int failures;
        LyricsState? failed;            // of the wanted song
        bool notMusic;
        public event Action Changed;

        public LyricsService(Action<Action> post, Func<TimeSpan> uptime = null)
        {
            this.post = post;
            this.uptime = uptime ?? (() => TimeSpan.FromMilliseconds(Recent.Ticks()));
        }

        public TimeSpan Uptime { get { return uptime(); } }
        internal int Kept { get { return kept.Count; } }
        Known Find(Song s) { return kept.Find(k => k.Song.Same(s)); }
        public Lyrics Words { get { var k = wanted == null ? null : Find(wanted); return k == null || k.Words == null || k.Words.Empty ? null : k.Words; } }

        public LyricsState State
        {
            get
            {
                if (wanted == null) return notMusic ? LyricsState.NotMusic : LyricsState.Nothing;
                var k = Find(wanted);
                if (k != null && k.Words != null) return k.Words.Empty ? LyricsState.None : LyricsState.Found;
                if (!Net.Enabled) return LyricsState.Off;
                if (failed != null) return failed.Value;
                return !playing && !sent && !asking.Keys.Any(wanted.Same) ? LyricsState.Paused : LyricsState.Loading;
            }
        }

        /// <summary>The page is open and this is on. null: nothing, or (other) something not taken for a song. A paused one is not asked for.</summary>
        public void Want(Song s, bool other = false, bool plays = true)
        {
            notMusic = s == null && other;
            if (s == null) { wanted = null; due = null; failed = null; return; }
            playing = plays;
            if (!s.Same(wanted)) { wanted = s; failed = null; due = null; sent = false; }
            if (!plays) { if (due != null) { due = null; sent = false; } return; }
            if (sent || due != null) return;
            var k = Find(s);
            if (k != null && k.Words != null) return;
            TimeSpan at = uptime() + Settle;
            if (retryAt > at) { at = retryAt; failed = LyricsState.Failed; }       // after failures the wait holds for every song
            due = at;
        }

        /// <summary>The page is not on screen any more. What is on its way is let in, nothing more is sent.</summary>
        public void Leave() { wanted = null; due = null; failed = null; notMusic = false; }

        /// <summary>
        /// Call when the settings change. Only the internet coming back on starts afresh: failures are forgotten, but not a
        /// server's "too many".
        /// </summary>
        public void Internet(bool on)
        {
            if (!on) { off = true; return; }
            if (!off) return;
            off = false;
            Leave();
            failures = 0;
            retryAt = againAt = tooManyUntil > uptime() ? tooManyUntil : TimeSpan.Zero;
        }

        /// <summary>How long until Poll has something to do; zero: nothing.</summary>
        public TimeSpan DueIn
        {
            get
            {
                if (due == null || !Net.Enabled) return TimeSpan.Zero;
                var left = due.Value - uptime();
                return left > TimeSpan.Zero ? left : TimeSpan.FromMilliseconds(1);
            }
        }

        public void Poll()
        {
            if (due == null || !Net.Enabled || uptime() < due.Value) return;
            due = null;
            Send();
        }

        /// <summary>How long until the user may try again.</summary>
        public TimeSpan RetryIn { get { var left = againAt - uptime(); return left > TimeSpan.Zero ? left : TimeSpan.Zero; } }

        public void Retry()
        {
            if (wanted == null || failed == null || RetryIn > TimeSpan.Zero) return;
            retryAt = TimeSpan.Zero;
            due = null;
            Send();
        }

        void Send()
        {
            var song = wanted;
            if (song == null || !Net.Enabled) return;
            sent = true;
            if (asking.Keys.Any(song.Same)) return;
            var known = Find(song);
            if (known != null && known.Words != null) return;
            bool search = known != null;
            var mine = asking[song] = new CancellationTokenSource();
            failed = null;
            againAt = uptime() + AgainWait;
            var rq = new NetRequest { Url = search ? LyricsData.SearchUrl(song) : LyricsData.GetUrl(song), Agent = "BetterNotifications", StepMs = TimeoutMs, TotalMs = TimeoutMs, MaxBytes = MaxBytes };
            Net.Send(rq, mine.Token).ContinueWith(t =>
            {
                byte[] body = null;
                int status = 0;
                if (t.Status == TaskStatus.RanToCompletion) { if (t.Result != null) { status = t.Result.Status; body = t.Result.Body; } }
                else if (t.Exception != null)
                {
                    var ex = t.Exception.InnerException;
                    var web = ex as System.Net.WebException;
                    status = web != null ? Net.StatusOf(web) : ex is TimeoutException || ex is System.IO.IOException ? 0 : -1;
                    // the type only: the address has the song in it
                    if (status != 404) Log.Write("Lyrics could not be fetched: " + ex.GetType().Name + (web != null ? " " + web.Status : ""));
                    if (web != null && web.Response != null) web.Response.Dispose();
                }
                bool cancelled = t.IsCanceled;
                post(() => Took(song, mine, search, cancelled, status, body));
            }, TaskContinuationOptions.ExecuteSynchronously);
            Raise();
        }

        void Took(Song song, CancellationTokenSource mine, bool search, bool cancelled, int status, byte[] body)
        {
            CancellationTokenSource now;
            if (!asking.TryGetValue(song, out now) || now != mine) return;
            asking.Remove(song);
            bool current = song.Same(wanted);
            if (cancelled) { if (current) due = uptime(); Raise(); return; }       // switched off: it goes once that is on again
            Lyrics words = null;
            try { if (status == 200) words = Read(body, song, search); }
            catch (Exception ex) { Log.Write("Lyrics could not be read: " + ex.GetType().Name); }     // a failure like any other, never loading for ever
            if (!search && (status == 404 || words != null && words.Empty)) { Keep(song, null); failures = 0; retryAt = TimeSpan.Zero; if (current) { if (playing) Send(); else sent = false; } }
            else if (words != null) { Keep(song, words); failures = 0; retryAt = TimeSpan.Zero; }
            else
            {
                if (status == 429) againAt = tooManyUntil = uptime() + TooManyWait;
                // without a connection nothing reaches them, so there is no reason to wait longer each time
                var wait = status == 0 ? FirstWait : TimeSpan.FromTicks(FirstWait.Ticks << Math.Min(failures++, 6));
                retryAt = uptime() + (wait < LongestWait ? wait : LongestWait);
                if (retryAt < tooManyUntil) retryAt = tooManyUntil;
                if (current) failed = status == 0 ? LyricsState.Offline : LyricsState.Failed;
                else if (wanted != null && due != null && retryAt > due.Value) { due = retryAt; failed = LyricsState.Failed; }
            }
            Raise();
        }

        void Keep(Song song, Lyrics words)
        {
            kept.RemoveAll(k => k.Song.Same(song));
            kept.Add(new Known { Song = song, Words = words });
            if (kept.Count > MostKept) kept.RemoveAt(0);
        }

        void Raise() { if (Changed != null) Changed(); }

        public void Dispose()
        {
            Changed = null;
            foreach (var c in asking.Values.ToArray()) c.Cancel();
            asking.Clear(); kept.Clear(); Leave();
        }
    }
}
