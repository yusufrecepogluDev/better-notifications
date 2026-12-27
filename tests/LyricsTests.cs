using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;

namespace BetterNotifications
{
    /// <summary>The page "lyrics", with a made-up web, clock and player: nothing here goes online. Every song, name and line is invented.</summary>
    static partial class Tests
    {
        static void LyricsTests()
        {
            string lang = Lang.Code;
            var log = Log.Folder;
            try
            {
                foreach (var test in new Action[] { LyricsLrc, LyricsClean, LyricsAnswers, LyricsSending, LyricsLate, LyricsFailures, LyricsOffline, LyricsOff, LyricsFollows, LyricsClicks, LyricsPlain, LyricsTroubles, LyricsMany, LyricsInIsland, LyricsFits })
                {
                    Lang.Use("en");
                    try { test(); }
                    catch (Exception e) { Eq("", e.GetType().Name + " " + e.StackTrace, test.Method.Name); }      // the others still run
                }
            }
            finally { Lang.Use(lang); }
        }

        static string Lines(LyricLine[] l) { return l == null ? "null" : string.Join(" / ", l.Select(x => x.At.TotalMilliseconds + ":" + x.Text)); }

        static void LyricsLrc()
        {
            Eq("1000:one / 2000:two", Lines(Lrc.Parse("\uFEFF[00:01]one\r[00:02]two")), "bare CR line ends and a byte order mark");
            Eq("2000:b", Lines(Lrc.Parse("[\u0660\u0660:\u0660\u0661]a\n[offset:\u0661]\n[00:02]b")), "only plain digits make a stamp");
            Eq("1000:one / 2500:two", Lines(Lrc.Parse("[00:01.00]one\n[00:02.50]two")), "plain stamps");
            Eq("1000:la / 2000:mid / 3000:la", Lines(Lrc.Parse("[00:01.00][00:03.00]la\n[00:02.00]mid")), "several stamps on a line, put in order");
            Eq("500:a / 61000:b", Lines(Lrc.Parse("[offset:+500]\r\n[00:01]a\r\n[01:01.5]b")), "a positive offset shows the words sooner");
            Eq("1500:a", Lines(Lrc.Parse("[00:01.000]a\n[offset:-500]")), "a negative one later, wherever it stands");
            Eq("0:a", Lines(Lrc.Parse("[offset:5000]\n[00:01.00]a")), "never before the start");
            Eq("1000:a / 3000: / 4000:b", Lines(Lrc.Parse("[ar:Someone]\n[00:01]a\nno stamp\n[00:03.00]\n[00:04:00]b\n[xx:yy]c\n[00:99.0]d")), "tags, lines without stamps and bad stamps are left out; an empty line is a pause");
            Eq("1000:one two", Lines(Lrc.Parse("[00:01.00] <00:01.00> one <00:01.50>two <00:02.00>")), "word stamps removed");
            Eq("null null null", Lines(Lrc.Parse("")) + " " + Lines(Lrc.Parse(null)) + " " + Lines(Lrc.Parse("just words\nmore")), "no stamps: not timed");
            Eq(true, Lrc.Parse("[00:01]" + new string('x', 5000))[0].Text.Length <= 300 && Lrc.Parse(string.Concat(Enumerable.Repeat("[00:01]a\n", 5000))).Length <= Lrc.MostLines, "kept within bounds");
        }

        static string Asked(string app, string artist, string title, string album = "", int seconds = 200, bool video = false)
        {
            var s = SongQuery.Of(app, artist, title, album, TimeSpan.FromSeconds(seconds), video);
            return s == null ? "-" : s.Artist + "|" + s.Title;
        }

        static void LyricsClean()
        {
            const string player = "Spotify.exe", web = "chrome.exe";
            Eq("Paper Kites|Glass Harbour", Asked(player, "Paper Kites", "Glass Harbour"), "a music player's fields as they are");
            Eq("Paper Kites|Glass - Harbour", Asked(player, "Paper Kites", "Glass - Harbour"), "a player's dash stays");
            foreach (var id in new[] { "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", "AppleInc.AppleMusicWin_nzyj5cx40ttqa!App", "iTunes.exe", "TIDAL.exe", "Deezer.exe", "Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic", "foobar2000.exe", "MusicBee.exe", "AIMP.exe", "winamp.exe" })
                Eq("A|B", Asked(id, "A", "B"), "a known player needs no album: " + id);
            Eq("- - A|B", Asked("vlc.exe", "A", "B") + " " + Asked("SpotifyDownloader.exe", "A", "B") + " " + Asked("vlc.exe", "A", "B", "North"), "others only with an album");
            Eq("Paper Kites|Glass Harbour", Asked(web, "Paper Kites - Topic", "Glass Harbour"), "the channel YouTube makes");
            var said = new[] { "-", ".", "null", "NULL", "undefined", "Unknown", "unknown album", "N/A", "\u200B", "example.com", "www.example.co.uk", "drive.google.com/x" }.Where(a => Asked(web, "Bob", "Holiday", a) != "-").ToList();
            Eq("", string.Join(" ", said), "an album that says nothing is no album");
            Eq("- - -", Asked(web, "YouTube", "Holiday", "YouTube") + " " + Asked(web, "Google Chrome", "Holiday", "Google Chrome") + " " + Asked("msedge.exe", "Microsoft Edge", "Holiday", "microsoft edge"), "nor the site's or browser's name given as the artist too");
            Eq("Paper Kites|Glass Harbour Paper Kites|Glass Harbour Bob|X", Asked(web, "Paper Kites", "Glass Harbour", "Glass Harbour") + " " + Asked(web, "Paper Kites", "Glass Harbour", "Paper Kites")
                + " " + Asked(web, "Bob", "X", "Vol. 2"), "a single, a self-titled album and a dot in a name are");
            Eq("- - - -", Asked(player, "Someone", "Advertisement") + " " + Asked(player, "Advertisement", "Buy now", "North") + " " + Asked(player, "Spotify", "Buy now") + " " + Asked("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", "Spotify", "advertisement"), "Spotify's advertisements");
            Eq("Spotify|Song", Asked(player, "Spotify", "Song", "North"), "an artist of that name with an album is one");
            Eq("A|B - -", Asked("Deezer.62021768415AF_q7m17pa7q8kj0!Deezer.Music", "A", "B") + " " + Asked("Deezer.SomethingElse_abc!App", "A", "B") + " " + Asked("Deezer.fake!Deezer.Music", "A", "B"), "Deezer's own package only");
            Eq("Paper Kites|Glass Harbour", Asked(web, "PaperKitesVEVO", "Paper Kites - Glass Harbour (Official Video)"), "VEVO");
            Eq("Paper Kites|Glass Harbour", Asked(web, "Paper Kites", "Paper Kites - Glass Harbour [Official Music Video]", "North"), "artist in the title");
            Eq("Paper Kites|Glass Harbour", Asked(web, "Paper Kites", "Glass Harbour - Paper Kites (Lyrics)", "North"), "the other way round, known by the artist");
            Eq("Paper Kites|Glass Harbour (Live)", Asked(web, "Paper Kites", "Paper Kites - Glass Harbour (Live) | Official Audio", "North"), "another version keeps its name");
            Eq("Paper Kites|Glass Harbour - Part 2", Asked(web, "Paper Kites", "Glass Harbour - Part 2", "North"), "a dash is only a cut where the artist stands beside it");
            Eq("Paper Kites|Glass Harbour", Asked(web, "Paper Kites", "Glass Harbour", "North"), "a web player with an album");
            // everyday things that play, as browsers and other programs tell them: none has an album
            string[,] everyday =
            {
                { "Bob Builds", "Private video of two people [HD]" }, { "Acme", "Salaries review - Google Drive" }, { "Zoom", "Zoom Meeting" }, { "Acme", "Weekly stand-up - Microsoft Teams" },
                { "drive.google.com", "board_meeting_2030.mp4 - Google Drive" }, { "Bob Builds", "How I fixed the sink (Official Video)" }, { "Bob Builds", "Kitchen - before and after" }, { "Bob Builds", "Holiday 2030 - day 3 [4K]" },
                { "Acme", "Onboarding - part 1 | Full video" }, { "Dr. Sample", "Your results - explained" }, { "Clinic", "Therapy session - 12 March" }, { "Ann", "Ann - birthday message" },
                { "Ann", "Message for Bob - Ann" }, { "Home Cam", "Front door - motion detected" }, { "School", "Parents evening recording (HD)" }, { "Prof. Sample", "Lecture 4 - Linear algebra [Audio]" },
                { "Bank", "How to read your statement" }, { "Law Firm", "Client call - case 112" }, { "HR", "Interview recording - candidate B" }, { "Streamer", "LIVE - ranked games all night" },
                { "News 24", "Evening news - full programme" }, { "Chef Sample", "Soup in ten minutes (with lyrics)" }, { "Gym", "Morning workout - 10 min" }, { "Kids TV", "The counting song (Official Music Video)" },
                { "Gamer", "Speedrun - world record attempt" }, { "Cars", "Test drive - full review 1080p" }, { "Ann", "IMG_2031 - Photos" }, { "Acme", "Demo - do not share" },
                { "Acme", "Roadmap | Confidential" }, { "Acme", "Sprint review - Loom" }, { "Bob", "Voice memo - ideas" }, { "Bob", "Recording (3).m4a - Media" },
                { "Vimeo", "Wedding - Ann and Bob [Official]" }, { "Shop", "Unboxing - headphones (Audio)" }, { "Coach", "Mindset - episode 7" }, { "Podcast Co", "Money talk - episode 12" },
                { "Church", "Sunday service - 5 May" }, { "City", "Council meeting - agenda item 4" }, { "Agent", "House tour - 3 bedrooms [HD]" }, { "Vet", "After surgery care - video" },
                { "Ann", "Ann - Bob - Carl" }, { "Records Shop", "Paper Kites – Glass Harbour [Official Music Video]" },
            };
            var apps = new[] { web, "msedge.exe", "firefox.exe", "arc.exe", "Zoom.exe", "com.squirrel.slack.slack", "electron.app.Some App", "Some.Player", "vlc.exe", "" };
            var sent = new List<string>();
            for (int i = 0; i < everyday.GetLength(0); i++)
                foreach (var app in apps)
                    if (Asked(app, everyday[i, 0], everyday[i, 1]) != "-") sent.Add(app + ": " + everyday[i, 1]);
            Eq(true, everyday.GetLength(0) >= 40 && sent.Count == 0, "none of the everyday titles is sent: " + string.Join("; ", sent));
            Eq("- - - -", Asked(player, "A", "B", "", 0) + " " + Asked(player, "A", "B", "", 20) + " " + Asked(player, "A", "B", "", 901) + " " + Asked(player, "A", "B", "", 200, true), "no length, too short, too long, a video");
            Eq("- - -", Asked(player, "", "B") + " " + Asked(player, "A", "  ") + " " + Asked("Discord.exe", "A", "B", "North"), "no artist, no title, a chat app");
            Eq("A|B", Asked(player, " A\r\n", "B\u0000 "), "one line");
            Eq("A|B C D", Asked(player, "A\uD800", "B\uFFFFC\uDC00D"), "what is no character is replaced");
            Eq(true, SongQuery.Norm("x\uD800y\uFFFF") == "x y", "also when comparing");
            Eq(true, SongQuery.Norm("The Kités & Co. (feat. Someone)") == SongQuery.Norm("kites and co"), "compared without case, accents, punctuation and guests");
            Eq(true, SongQuery.Norm("İSTANBUL ışık") == SongQuery.Norm("istanbul isik") && SongQuery.Norm("が") != SongQuery.Norm("か") && SongQuery.Norm("Song (Live)") != SongQuery.Norm("Song")
                && SongQuery.Norm("C#") != SongQuery.Norm("C") && SongQuery.Norm("C++") != SongQuery.Norm("C"), "but not without what makes it another");
        }

        static Song Tune(string title = "Glass Harbour", int seconds = 200) { return new Song("Paper Kites", title, "North", seconds); }

        static string GetJson(string synced = "[00:01.00]the tin boats hum\\n[00:05.00]a lantern counts to nine", string plain = "the tin boats hum\\na lantern counts to nine", double seconds = 200, bool instrumental = false)
        {
            return "{\"id\":1,\"trackName\":\"Glass Harbour\",\"artistName\":\"Paper Kites\",\"duration\":" + seconds.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + ",\"instrumental\":" + (instrumental ? "true" : "false") + ",\"plainLyrics\":" + (plain == null ? "null" : "\"" + plain + "\"") + ",\"syncedLyrics\":" + (synced == null ? "null" : "\"" + synced + "\"") + "}";
        }

        static string Result(string title, string artist, double seconds, string synced)
        {
            return GetJson(synced, "words", seconds).Replace("Glass Harbour", title).Replace("Paper Kites", artist);
        }

        static byte[] Utf(string s) { return System.Text.Encoding.UTF8.GetBytes(s); }

        static void LyricsAnswers()
        {
            Eq("https://lrclib.net/api/get?artist_name=Paper%20Kites&track_name=Glass%20Harbour%26x%3D1&album_name=North&duration=200", LyricsData.GetUrl(Tune("Glass Harbour&x=1")), "nothing can add parameters");
            Eq("https://lrclib.net/api/search?track_name=Glass%20Harbour&artist_name=Paper%20Kites", LyricsData.SearchUrl(Tune()), "search: title and artist only");
            var got = LyricsData.ParseGet(Utf(GetJson()), Tune());
            Eq("2 False", got.Timed.Length + " " + got.Instrumental, "timed");
            got = LyricsData.ParseGet(Utf(GetJson(null, "one\\r\\n\\r\\ntwo")), Tune());
            Eq("one//two True", string.Join("/", got.Plain) + " " + (got.Timed == null), "plain only");
            Eq(true, LyricsData.ParseGet(Utf(GetJson(null, null, 200, true)), Tune()).Instrumental, "instrumental");
            Eq(true, LyricsData.ParseGet(Utf(GetJson(null, null)), Tune()).Empty, "an entry without words is none");
            Eq(true, LyricsData.ParseGet(Utf(GetJson(seconds: 210)), Tune()).Empty, "of another length: none");
            Eq(true, LyricsData.ParseGet(Utf(GetJson().Replace("Glass Harbour", "Tin Orchard")), Tune()).Empty && LyricsData.ParseGet(Utf(GetJson().Replace("Paper Kites", "Other")), Tune()).Empty, "of another title or artist: none");
            foreach (var bad in new[] { "", "{}", "[]", "<html>", GetJson().Replace("\"instrumental\":false", "\"instrumental\":1"), GetJson().Replace("\"duration\":200", "\"duration\":\"200\""), GetJson().Substring(0, 60), GetJson().Replace("\"plainLyrics\":\"", "\"plainLyrics\":5,\"x\":\"") })
                Eq(true, LyricsData.ParseGet(Utf(bad), Tune()) == null, "no answer: " + bad);
            var list = "[" + string.Join(",", Result("Glass Harbour", "Other Band", 200, "[00:01]wrong artist"), Result("Glass Harbour 2", "Paper Kites", 200, "[00:01]wrong title"),
                Result("Glass Harbour", "Paper Kites", 204, "[00:01]too long"), Result("glass harbour", "The Paper Kites", 202.5, "[00:01]near"), Result("Glass Harbour", "Paper Kites", 201, "[00:01]nearest")) + "]";
            var found = LyricsData.ParseSearch(Utf(list), Tune());
            Eq("nearest", found.Timed[0].Text, "title, artist and length must match; the nearest length wins");
            Eq(true, LyricsData.ParseSearch(Utf("[" + Result("Glass Harbour", "Other", 200, "[00:01]x") + "]"), Tune()).Empty && LyricsData.ParseSearch(Utf("[]"), Tune()).Empty, "nothing that matches");
            Eq(true, LyricsData.ParseSearch(Utf("{}"), Tune()) == null && LyricsData.ParseSearch(Utf("oops"), Tune()) == null, "not an answer");
        }

        /// <summary>A service and its page, with a clock, a web and a player of our own.</summary>
        sealed class Stage : IDisposable
        {
            public readonly FakeWeb Web = new FakeWeb();
            public TimeSpan Time = TimeSpan.FromDays(3);
            readonly Func<int> doubleClick = IslandPanel.DoubleClickTime;
            public readonly LyricsService Service;
            public readonly LyricsPanel Page;
            public readonly Player Island = new Player();
            public readonly List<string> Opened = new List<string>();
            readonly Queue<Action> ui = new Queue<Action>();
            void Post(Action a) { lock (ui) ui.Enqueue(a); }
            public void Pump()
            {
                Until(() => { lock (ui) return ui.Count > 0; }, 2000);
                while (true)
                {
                    Action a;
                    lock (ui) { if (ui.Count == 0) return; a = ui.Dequeue(); }
                    a();
                }
            }
            public Stage()
            {
                IslandPanel.DoubleClickTime = () => 500;
                Service = new LyricsService(Post, () => Time);
                Page = new LyricsPanel(Service, Opened.Add);
                Page.Host = Island;
                Island.Song();
            }
            public void Open() { Page.IsOpen = true; Page.Opened(); Lay(); }
            public void Close() { Page.IsOpen = false; Page.Closed(); }
            public PanelLayout Lay() { var l = new PanelLayout(1f, false); Eq(LyricsPanel.Height, Page.Build(l), "the height never changes"); return l; }
            /// <summary>Time passes; the page ticks and is laid out, as the island would.</summary>
            public PanelLayout Wait(double seconds) { Time += TimeSpan.FromSeconds(seconds); Page.Tick(); return Lay(); }
            public void Reply(string body, int status = 200) { Web.Open[Web.Count - 1].SetResult(FakeWeb.Ok(body, status)); Pump(); }
            public void Drop() { Web.Open[Web.Count - 1].SetException(new System.Net.WebException("x https://lrclib.net/api/get?track_name=Glass")); Pump(); }
            /// <summary>Opened, settled and answered with these words.</summary>
            public PanelLayout Sing(string json = null) { Open(); Wait(1.1); Reply(json ?? GetJson()); return Lay(); }
            public void Dispose() { Page.Dispose(); Service.Dispose(); Web.Dispose(); IslandPanel.DoubleClickTime = doubleClick; }
        }

        sealed class Player : IIslandHost, IMediaSource
        {
            public readonly List<string> Did = new List<string>();
            public readonly List<TimeSpan> Sought = new List<TimeSpan>();
            public MediaInfo Media { get; set; }
            public TimeSpan MediaPosition { get; set; }
            public bool MediaMotion { get; set; }
            public void SeekTo(TimeSpan t) { Sought.Add(t); MediaPosition = t; }
            public void Song(string title = "Glass Harbour", int seconds = 200, bool playing = true)
            {
                Media = new MediaInfo { AppId = "Spotify.exe", Title = title, Artist = "Paper Kites", Album = "North", Length = TimeSpan.FromSeconds(seconds), Playing = playing, CanSeek = true };
                MediaPosition = TimeSpan.Zero;
            }
            public Settings Settings { get { return new Settings(); } }
            public void Rebuild(IslandPanel panel) { }
            public void Redraw(IslandPanel panel) { }
            public void CloseIsland() { Did.Add("close"); }
            public void OpenSettings(string page) { Did.Add("settings " + page); }
            public void EndTyping() { }
            public void Post(Action action) { action(); }
            public bool CaptureProtected { get { return true; } }
        }

        static void LyricsSending()
        {
            var info = IslandPanels.Find("lyrics");
            Eq("media lyrics False", IslandPanels.All[0].Key + " " + IslandPanels.All[1].Key + " " + new Settings().PageOn(info), "after media, off until asked for");
            using (var s = new Stage())
            {
                Eq(0, s.Web.Count, "closed: nothing");
                s.Page.SettingsChanged(new Settings());
                Eq(0, s.Web.Count, "nor for a change of the settings");
                s.Open();
                Eq(true, s.Web.Count == 0 && s.Page.TickMs > 0 && s.Page.TickMs <= 1000, "not before the song has stayed a moment");
                Eq(Lang.T("lyr.loading"), s.Page.Said(), "loading, not 'none'");
                for (int i = 0; i < 6; i++) { s.Island.Song("Skipped " + i); s.Wait(0.4); }
                Eq(0, s.Web.Count, "skipping through: nothing");
                s.Island.Song(); s.Lay(); s.Wait(1.1);
                Eq(1, s.Web.Count, "the one that stays");
                var r = s.Web.Asked[0];
                Eq(LyricsData.GetUrl(Tune()) + "|BetterNotifications|10000|1048576|null", r.Url + "|" + r.Agent + "|" + r.TotalMs + "|" + r.MaxBytes + "|" + (r.Body ?? "null"), "the request");
                s.Lay(); s.Wait(2); s.Close(); s.Open(); s.Wait(2);
                Eq(1, s.Web.Count, "not again while it is on its way");
                s.Reply("{}", 404);
                Eq(true, s.Web.Count == 2 && s.Web.Asked[1].Url == LyricsData.SearchUrl(Tune()), "not found: searched");
                s.Reply("[]");
                Eq(Lang.T("lyr.none"), s.Page.Said(), "none");
                s.Island.Song("Another"); s.Lay(); s.Island.Song(); s.Lay(); s.Wait(2); s.Close(); s.Open(); s.Wait(2);
                Eq(2, s.Web.Count, "'not found' is remembered");
                Eq(0, s.Page.TickMs, "and nothing ticks then");
                s.Island.Song("Glass Harbour", 201); s.Lay(); s.Wait(2);
                Eq(2, s.Web.Count, "a second more or less is the same song");
                s.Island.Media = null; s.Wait(2);
                Eq(true, s.Web.Count == 2 && s.Page.Said() == Lang.T("lyr.nothing") && s.Page.NothingToShow, "nothing playing");
                s.Island.Song("Long talk", 4000); s.Lay(); s.Wait(2);
                Eq(true, s.Web.Count == 2 && s.Page.Said() == Lang.T("lyr.unknown"), "not taken for a song: not sent, and said so");
                s.Island.Song("Quiet", 200, false); s.Lay(); s.Wait(5);
                Eq(true, s.Web.Count == 2 && s.Page.Said() == Lang.T("lyr.paused") && s.Page.TickMs == 0, "a paused song is not fetched");
                s.Island.Media.Playing = true; s.Lay(); s.Wait(1.1);
                Eq(3, s.Web.Count, "until it plays");
                s.Island.Media.Playing = false; s.Lay(); s.Reply("{}", 404);
                Eq(3, s.Web.Count, "paused meanwhile: the search waits too");
                s.Island.Media.Playing = true; s.Lay(); s.Wait(1.1);
                Eq(true, s.Web.Count == 4 && s.Web.Asked[3].Url.Contains("/api/search?"), "and goes then");
            }
        }

        static void LyricsLate()
        {
            using (var s = new Stage())
            {
                s.Open(); s.Wait(1.1);
                s.Island.Song("Tin Orchard"); s.Lay();
                s.Reply(GetJson());
                Eq(true, s.Lay().Find(LyricsPanel.Line) == null && s.Page.Said() == Lang.T("lyr.loading"), "a late answer shows nothing on another song");
                s.Island.Song(); var l = s.Lay();
                Eq(true, l.Find(LyricsPanel.Line, 0) != null && s.Web.Count == 1, "but is kept for its own");
                s.Island.Song("Tin Orchard"); s.Lay(); s.Wait(1.1);
                s.Close();
                s.Reply("{}", 404);
                Eq(2, s.Web.Count, "closed in between: the search waits");
                s.Open(); s.Wait(1.1);
                Eq(true, s.Web.Count == 3 && s.Web.Asked[2].Url.Contains("/api/search?"), "and the first question is not asked again");
                s.Island.Song("Third"); s.Lay(); s.Reply("[]");
                Eq(Lang.T("lyr.loading"), s.Page.Said(), "a late 'none' is not said of the next song");
            }
        }

        static void LyricsFailures()
        {
            using (var s = new Stage())
            {
                s.Open(); s.Wait(1.1); s.Reply("", 503);
                Eq(Lang.T("lyr.failed"), s.Page.Said(), "failed, not 'none'");
                var again = s.Lay().Find(LyricsPanel.Again);
                Eq(false, again.Enabled, "not at once");
                s.Page.Click(again);
                Eq(true, s.Web.Count == 1 && s.Page.TickMs > 0, "nothing sent; drawn again later");
                s.Wait(6); s.Page.Click(s.Lay().Find(LyricsPanel.Again));
                Eq(2, s.Web.Count, "try again");
                s.Reply("", 503);
                s.Wait(61);
                Eq(2, s.Web.Count, "a failed song is not asked again by itself");
                s.Island.Song("Next"); s.Lay(); s.Wait(1.1);
                Eq(2, s.Web.Count, "the wait has grown to two minutes, for the next song too");
                Eq(Lang.T("lyr.failed"), s.Page.Said(), "said so");
                s.Wait(60);
                Eq(3, s.Web.Count, "then it goes");
                s.Reply("oops");
                Eq(Lang.T("lyr.failed"), s.Page.Said(), "a damaged answer is a failure");
                s.Wait(600); s.Page.Click(s.Lay().Find(LyricsPanel.Again));
                s.Reply("", 429);
                s.Wait(30);
                Eq(false, s.Lay().Find(LyricsPanel.Again).Enabled, "too many: a minute");
                s.Island.Song("Big"); s.Lay(); s.Wait(1000);
                s.Web.Open[s.Web.Count - 1].SetException(new InvalidDataException("answer too large")); s.Pump();
                Eq(Lang.T("lyr.failed"), s.Page.Said(), "too large");
                Eq(false, File.Exists(Log.FilePath) && new[] { "Glass", "Paper", "Next", "Big" }.Any(x => File.ReadAllText(Log.FilePath).Contains(x)), "names never go to the log");
            }
        }

        static void LyricsTroubles()
        {
            using (var s = new Stage())
            {
                s.Open(); s.Wait(1.1); s.Reply("", 429);
                s.Page.SettingsChanged(new Settings()); s.Lay(); s.Wait(2);
                s.Page.SettingsChanged(new Settings { Internet = false }); s.Page.SettingsChanged(new Settings()); s.Lay(); s.Wait(2);
                Eq(1, s.Web.Count, "'too many' is not forgotten by a change of the settings");
                s.Wait(60);
                Eq(2, s.Web.Count, "but ends");
                s.Service.Read = (body, song, search) => { throw new ArgumentException(); };
                s.Reply(GetJson());
                Eq(Lang.T("lyr.failed"), s.Page.Said(), "an answer that cannot be read is a failure, not loading for ever");
            }
            using (var s = new Stage())
            {
                s.Island.Media.Length = TimeSpan.FromSeconds(200);
                s.Sing(GetJson("[00:01]a\\n[09:00]past the end"));
                s.Time += TimeSpan.FromSeconds(1);
                s.Page.Click(s.Lay().Find(LyricsPanel.Line, 1));
                Eq(0, s.Island.Sought.Count, "a line past the end of the song does nothing");
                Eq("True False", s.Lay().Find(LyricsPanel.Line, 0).Enabled + " " + s.Lay().Find(LyricsPanel.Line, 1).Enabled, "and does not light up");
            }
        }

        /// <summary>Many lines of pictures: only those near the view are wrapped, and nothing is drawn to measure.</summary>
        static void LyricsMany()
        {
            using (var s = new Stage())
            {
                string one = string.Concat(Enumerable.Repeat("\u266A \U0001F3B5 la ", 20));
                s.Open(); s.Wait(1.1);
                var words = string.Join("\\n", Enumerable.Range(0, 600).Select(i => "[" + (i / 30).ToString("00") + ":" + (i % 30 * 2).ToString("00") + "]" + i + " " + one));
                s.Web.Open[0].SetResult(FakeWeb.Ok(GetJson(words))); s.Pump();
                LyricsPanel.Wrap("\u266A warm up", 260, 1f);
                var clock = System.Diagnostics.Stopwatch.StartNew();
                s.Lay();
                long first = clock.ElapsedMilliseconds;
                s.Island.MediaPosition = TimeSpan.FromSeconds(601); clock.Restart(); var l = s.Lay();
                long jump = clock.ElapsedMilliseconds;
                Eq(true, first < 50 && jump < 50, "600 lines of pictures: " + first + " and " + jump + " ms");
                var mid = l.Find(LyricsPanel.Line, s.Page.Sung);
                Eq(true, mid != null && Math.Abs(mid.Rect.Y + mid.Rect.Height / 2 - (IslandLayout.Margin + (LyricsPanel.Top + LyricsPanel.Bottom) / 2)) <= 1, "the sung line is in the middle");
            }
        }

        static void LyricsOffline()
        {
            using (var s = new Stage())
            {
                s.Open(); s.Wait(1.1);
                for (int i = 0; i < 8; i++)
                {
                    s.Drop();
                    Eq(Lang.T("lyr.offline"), s.Page.Said(), "offline, not 'none'");
                    s.Wait(61); s.Page.Click(s.Lay().Find(LyricsPanel.Again));
                }
                Eq(9, s.Web.Count, "offline: a minute at most, however long it lasts");
            }
        }

        static void LyricsOff()
        {
            using (var s = new Stage())
            {
                Net.Switch(false);
                s.Open(); s.Wait(5);
                Eq(true, s.Web.Count == 0 && s.Page.Said() == Lang.T("lyr.off") && s.Page.TickMs == 0, "internet off: nothing, said so");
                s.Page.Click(s.Lay().Find(LyricsPanel.Setup));
                Eq("settings general", string.Join(",", s.Island.Did), "the way to the switch");
                var off = new Settings { Internet = false };
                s.Page.SettingsChanged(off);
                Net.Switch(true); s.Page.SettingsChanged(new Settings()); s.Lay(); s.Wait(1.1);
                Eq(1, s.Web.Count, "on: asked");
                Net.Switch(false); s.Page.SettingsChanged(off); s.Pump();
                Eq(true, s.Web.Tokens[0].IsCancellationRequested && s.Page.Said() == Lang.T("lyr.off"), "off on the way: cancelled");
                Net.Switch(true); s.Page.SettingsChanged(new Settings()); s.Lay(); s.Wait(1.1);
                s.Reply(GetJson());
                Eq(true, s.Lay().Find(LyricsPanel.Line, 0) != null, "and asked anew");
                s.Page.Click(s.Lay().Find(LyricsPanel.Credit));
                Eq("https://lrclib.net/ close", s.Opened.Single() + " " + s.Island.Did.Last(), "the credit");
                s.Page.Dispose();
                Eq(0, s.Service.Kept, "switched off: nothing is kept");
            }
        }

        static void LyricsFollows()
        {
            string lrc = string.Join("\\n", Enumerable.Range(1, 29).Select(i => "[00:" + (i * 2).ToString("00") + ".00]row " + i));
            using (var s = new Stage())
            {
                s.Island.MediaMotion = true;
                s.Sing(GetJson(lrc));
                Eq(-1, s.Page.Sung, "before the first line: none is marked");
                Eq(2000, s.Page.TickMs, "next frame when the first line comes");
                s.Island.MediaPosition = TimeSpan.FromSeconds(11);
                s.Wait(1);
                Eq(4, s.Page.Sung, "the line being sung");
                var l = s.Lay();
                var mid = l.Find(LyricsPanel.Line, 4).Rect;
                Eq(true, Math.Abs(mid.Y + mid.Height / 2 - (IslandLayout.Margin + (LyricsPanel.Top + LyricsPanel.Bottom) / 2)) <= 1, "in the middle");
                Eq(1000, s.Page.TickMs, "until the next one");
                s.Island.Media.PlaybackRate = 2;
                Eq(500, s.Page.TickMs, "twice as fast");
                s.Island.Media.PlaybackRate = 1;
                s.Island.Media.Playing = false; s.Wait(2);
                Eq(0, s.Page.TickMs, "paused: nothing runs");
                s.Island.Media.Playing = true;
                s.Island.MediaPosition = TimeSpan.FromSeconds(31); s.Lay();
                Eq(14, s.Page.Sung, "after a jump");
                Eq(true, s.Page.Gliding, "it glides");
                s.Time += TimeSpan.FromSeconds(1);
                Eq(false, s.Page.Gliding, "and stops");
                s.Island.MediaMotion = false; s.Island.MediaPosition = TimeSpan.FromSeconds(11); s.Lay();
                Eq(false, s.Page.Gliding, "no animations: at once");
                s.Island.MediaPosition = TimeSpan.FromSeconds(61); s.Lay();
                Eq(0, s.Page.TickMs, "after the last line nothing runs");
                s.Island.MediaPosition = TimeSpan.FromSeconds(11); s.Lay();
                Eq(true, s.Page.Wheel(null, 5), "the wheel looks around");
                l = s.Lay();
                Eq(true, l.Find(LyricsPanel.Line, 9) != null && s.Page.TickMs > 0 && s.Page.TickMs <= 1000, "other lines, the mark goes on");
                s.Island.MediaPosition = TimeSpan.FromSeconds(13); s.Wait(1);
                Eq(mid, s.Lay().Find(LyricsPanel.Line, 9).Rect, "the rows stay while looking");
                s.Wait(5);
                Eq(true, s.Lay().Find(LyricsPanel.Line, 5) != null && s.Lay().Find(LyricsPanel.Line, 9) == null, "back to the song");
                s.Page.Wheel(null, 1000); s.Lay();
                Eq(true, s.Lay().Find(LyricsPanel.Line, 28) != null, "no further than the end");
                Eq(false, s.Page.Wheel(null, 1), "which changes nothing");
            }
        }

        static void LyricsClicks()
        {
            string lrc = string.Join("\\n", Enumerable.Range(1, 29).Select(i => "[00:" + (i * 2).ToString("00") + ".00]row " + i));
            using (var s = new Stage())
            {
                s.Sing(GetJson(lrc));
                s.Island.MediaPosition = TimeSpan.FromSeconds(11); s.Wait(1);
                var row = s.Lay().Find(LyricsPanel.Line, 6);
                s.Time += TimeSpan.FromSeconds(1);
                s.Page.Click(row);
                Eq("14", string.Join(",", s.Island.Sought.Select(x => x.TotalSeconds)), "a click jumps there");
                var other = s.Lay().Find(LyricsPanel.Line, 8);
                s.Page.Click(other);
                Eq(1, s.Island.Sought.Count, "the second of a double click lands on moved rows: nothing");
                s.Time += TimeSpan.FromMilliseconds(501);
                s.Page.Click(s.Lay().Find(LyricsPanel.Line, 8));
                Eq(2, s.Island.Sought.Count, "a moment later it does");
                s.Time += TimeSpan.FromSeconds(1);
                var old = s.Lay().Find(LyricsPanel.Line, 8);
                s.Island.Song("Tin Orchard"); s.Lay(); s.Time += TimeSpan.FromSeconds(1); s.Page.Click(old);
                Eq(2, s.Island.Sought.Count, "a row of another song does nothing");
                s.Island.Song(); s.Island.Media.CanSeek = false; s.Lay(); s.Time += TimeSpan.FromSeconds(1);
                Eq(false, s.Lay().Find(LyricsPanel.Line, 0).Enabled, "a player that cannot seek: rows are not buttons");
            }
        }

        static void LyricsPlain()
        {
            using (var s = new Stage())
            {
                s.Sing(GetJson(null, string.Join("\\n", Enumerable.Range(1, 30).Select(i => "row " + i))));
                var l = s.Lay();
                Eq(true, l.Find(LyricsPanel.Line, 0) != null && !l.Find(LyricsPanel.Line, 0).Enabled && l.Find(LyricsPanel.Line, 29) == null, "plain words from the top, not buttons");
                Eq(0, s.Page.TickMs, "nothing runs");
                Eq(true, s.Page.Wheel(null, 3), "scrolled");
                s.Wait(60);
                Eq(true, s.Lay().Find(LyricsPanel.Line, 0) == null && s.Lay().Find(LyricsPanel.Line, 3) != null, "and stays there");
                s.Page.Wheel(null, 1000);
                Eq(true, s.Lay().Find(LyricsPanel.Line, 29) != null, "to the end");
                Eq(false, s.Page.Wheel(null, 1), "no further");
                s.Island.Song("Tin Orchard"); s.Lay(); s.Wait(1.1); s.Reply(GetJson(null, null, 200, true).Replace("Glass Harbour", "Tin Orchard"));
                Eq(Lang.T("lyr.instrumental"), s.Page.Said(), "instrumental");
            }
        }

        static void LyricsInIsland()
        {
            string dir = Path.Combine(Path.GetTempPath(), "bn-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                using (var s = new Stage())
                using (var f = new IslandForm(new Settings { Island = IslandMode.Compact, IslandMedia = false, IslandDiscord = false, IslandHub = false }, x => x(), Path.Combine(dir, "i.ini"), Path.Combine(dir, "d.dat"), new FakeWorld()))
                {
                    var page = new LyricsPanel(s.Service, s.Opened.Add);
                    f.Registry = new[] { new PanelInfo("lyrics", true, () => page) };
                    f.RunHeadless(true);
                    var m = new MediaInfo { AppId = "Spotify.exe", Title = "Glass Harbour", Artist = "Paper Kites", Album = "North", Length = TimeSpan.FromSeconds(200), Playing = true, CanSeek = true, Position = TimeSpan.FromSeconds(2), PositionAt = DateTime.UtcNow };
                    f.Music_(m);
                    s.Time += TimeSpan.FromMinutes(1);
                    Eq(0, s.Web.Count, "the island closed: nothing");
                    f.Open_();
                    Eq(true, f.Ticking, "opened on a song: the island waits for it to settle");
                    s.Time += TimeSpan.FromSeconds(1.1); page.Tick();
                    Eq(1, s.Web.Count, "opened on the page: asked");
                    var size = f.CurrentLayout.Size;
                    s.Reply(GetJson());
                    f.PreviewAgain();
                    Eq(size, f.CurrentLayout.Size, "the answer does not change the island's size");
                    Eq(true, f.CurrentLayout.Panel.Find(LyricsPanel.Line, 0) != null, "shown");
                    using (var b = f.Snapshot()) Eq(true, b.Width > 100, "drawn");
                    Eq(true, f.Ticking, "playing: until the next line");
                    Func<bool, double, MediaInfo> report = (playing, at) => new MediaInfo { AppId = m.AppId, Title = m.Title, Artist = m.Artist, Album = m.Album, Length = m.Length, Playing = playing, CanSeek = true, Position = TimeSpan.FromSeconds(at), PositionAt = DateTime.UtcNow };
                    f.Music_(report(false, 2));
                    Eq(false, f.Ticking, "paused: nothing ticks");
                    int paints = 0;
                    f.FailPaint = () => paints++;
                    f.Timeline_(report(false, 2)); f.Timeline_(report(false, 2.05));
                    Eq(0, paints, "a report that changes nothing to see does not repaint");
                    f.Timeline_(report(false, 30));
                    Eq(true, paints > 0, "one that does, does");
                    f.FailPaint = null;
                    f.Collapse();
                    Eq(false, f.Ticking, "closed: nothing ticks");
                }
            }
            finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
        }

        /// <summary>Every text of the page fits where it is drawn, in every language; long lines take two rows.</summary>
        static void LyricsFits()
        {
            const float k = 1.5f;
            var cut = new List<string>();
            foreach (var code in Lang.Available.Select(x => x.Key))
            {
                Lang.Use(code);
                using (var page = new LyricsPanel(null, x => { }))
                    foreach (var scene in page.Scenes)
                    {
                        page.Fake(scene);
                        var l = new PanelLayout(k, Lang.RightToLeft);
                        page.Build(l);
                        using (var bmp = new Bitmap(600, 340))
                        using (var g = Graphics.FromImage(bmp)) page.Draw(new IslandCanvas { G = g, K = k, Cut = t => { if (!t.Contains("Paper") && !t.Contains("forever")) cut.Add(code + ": " + scene + ": " + t); } }, l);
                    }
            }
            Lang.Use("en");
            foreach (var t in cut.Distinct()) Console.WriteLine("  cut " + t);
            Eq(0, cut.Distinct().Count(), "no text of the lyrics page is cut");
            var two = LyricsPanel.Wrap("the lighthouse keeper folds his paper maps and sends them out to sea", 260, 1f);
            Eq(true, two.Length == 2 && two.All(x => IslandCanvas.TextWidth(x, LyricsPanel.Size, true, 1f) <= 260) && string.Join(" ", two) == "the lighthouse keeper folds his paper maps and sends them out to sea", "wrapped at a space");
            Eq(2, LyricsPanel.Wrap(string.Concat(Enumerable.Repeat("灯台守は地図を折る", 20)), 260, 1f).Length, "without spaces too, and never more than two");
            Eq(1, LyricsPanel.Wrap("short", 260, 1f).Length, "a short one stays");
            Func<string, float> across = x => IslandCanvas.TextWidth(x, LyricsPanel.Size, true, 1f);
            string head = "the lighthouse keeper", tail = head + " Donaudampfschifffahrtsgesellschaftskapitaensmuetze and more";
            Eq(head, LyricsPanel.Wrap(tail, across(head) * 1.5f, 1f)[0], "too long for two rows: still at a space past half of the row");
            string joined = "في المستشفيااااااااااااااااااااااااااااااااااااااااااتتتتتتتتتتتتتتتتتتتتتتتت";
            Eq("في", LyricsPanel.Wrap(joined, across("في") * 6, 1f)[0], "joined letters are not broken while there is a space, however early");
            foreach (var long_ in new[] { "aa Donaudampfschifffahrtsgesellschaftskapitaen", "ねえ きみはあしたもここでうたをうたってくれるのかな" })
            {
                float wide = IslandCanvas.TextWidth(long_, LyricsPanel.Size, true, 1f) * .6f;
                var p = LyricsPanel.Wrap(long_, wide, 1f);
                Eq(true, p.Length == 2 && p.All(x => !x.EndsWith("…")) && p[0].Length > 8, "no break at a space after which the rest does not fit: " + p[0]);
            }
        }
    }
}
