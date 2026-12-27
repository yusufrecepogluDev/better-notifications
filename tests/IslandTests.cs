using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Threading;

namespace BetterNotifications
{
    /// <summary>Tests of the island, the media keys, the volume mapping and the Discord connection. Nothing real is touched: Discord is a fake server on a pipe of its own.</summary>
    static partial class Tests
    {
        static bool Until(Func<bool> done, int ms)
        {
            for (int waited = 0; waited < ms; waited += 20) { if (done()) return true; Thread.Sleep(20); }
            return done();
        }

        static Dictionary<string, object> Dict(params object[] kv)
        {
            var d = new Dictionary<string, object>();
            for (int i = 0; i + 1 < kv.Length; i += 2) d[(string)kv[i]] = kv[i + 1];
            return d;
        }

        sealed class Err { public int Code; public string Message = ""; }

        /// <summary>Stands in for the Discord app: a named pipe with the same frames, and answers we choose.</summary>
        sealed class FakeDiscord : IDisposable
        {
            public readonly string Prefix;
            public readonly List<string> Commands = new List<string>();
            public readonly List<object> Args = new List<object>();
            public Func<string, object, object> Answer = (c, a) => null;
            public string ClientId = "";
            public bool Refuse, PongSeen, ClientGone;
            readonly NamedPipeServerStream pipe;
            readonly object write = new object();

            public FakeDiscord(string prefix)
            {
                Prefix = prefix ?? ("bn-test-" + Guid.NewGuid().ToString("N").Substring(0, 10) + "-");
                pipe = new NamedPipeServerStream(Prefix + "0", PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);      // a pipe that is read in the background can only be closed from outside if it is asynchronous
                new Thread(Run) { IsBackground = true }.Start();
            }

            bool Fill(byte[] b, int n)
            {
                try { for (int got = 0; got < n; ) { int r = pipe.ReadAsync(b, got, n - got).GetAwaiter().GetResult(); if (r <= 0) return false; got += r; } }
                catch (Exception) { return false; }
                return true;
            }

            Ipc.Packet Next()
            {
                var h = new byte[8];
                int op, len;
                if (!Fill(h, 8) || !Ipc.Header(h, out op, out len)) return null;
                var body = new byte[len];
                return Fill(body, len) ? new Ipc.Packet { Op = op, Text = Encoding.UTF8.GetString(body) } : null;
            }

            public void Send(int op, object message)
            {
                var bytes = Ipc.Encode(op, Json.Write(message));
                lock (write) { try { pipe.Write(bytes, 0, bytes.Length); pipe.Flush(); } catch (Exception) { } }
            }

            public void Push(string evt, object data) { Send(Ipc.Frame, Dict("cmd", "DISPATCH", "data", data, "evt", evt, "nonce", null)); }
            public void Ping() { Send(Ipc.Ping, Dict("x", 1)); }
            public void Drop() { try { pipe.Dispose(); } catch (Exception) { } }
            public void Dispose() { Drop(); }

            void Reply(string cmd, string nonce, object data)
            {
                var err = data as Err;
                if (err != null) Send(Ipc.Frame, Dict("cmd", cmd, "evt", "ERROR", "data", Dict("code", err.Code, "message", err.Message), "nonce", nonce));
                else Send(Ipc.Frame, Dict("cmd", cmd, "data", data, "evt", null, "nonce", nonce));
            }

            void Run()
            {
                try
                {
                    pipe.WaitForConnection();
                    var hs = Next();
                    if (hs == null) { ClientGone = true; return; }
                    ClientId = Json.Str(Json.Parse(hs.Text), "client_id") ?? "";
                    if (Refuse) { Send(Ipc.Close, Dict("code", 4000, "message", "Invalid Client ID")); return; }
                    Send(Ipc.Frame, Dict("cmd", "DISPATCH", "data", Dict("v", 1), "evt", "READY", "nonce", null));
                    while (true)
                    {
                        var p = Next();
                        if (p == null) break;
                        if (p.Op == Ipc.Pong) { PongSeen = true; continue; }
                        var d = Json.Parse(p.Text);
                        string cmd = Json.Str(d, "cmd"), nonce = Json.Str(d, "nonce");
                        object args = Json.At(d, "args");
                        lock (Commands) { Commands.Add(cmd + (Json.Str(d, "evt") != null ? ":" + Json.Str(d, "evt") : "")); Args.Add(args); }
                        object data = Answer(cmd, args);
                        var hold = data as Action<Action<object>>;
                        if (hold != null) hold(r => Reply(cmd, nonce, r));
                        else Reply(cmd, nonce, data);
                    }
                }
                catch (Exception ex) { Console.WriteLine("fake Discord stopped: " + ex); }
                ClientGone = true;
            }

            public bool Saw(string cmd) { lock (Commands) return Commands.Any(c => c == cmd || c.StartsWith(cmd + ":")); }
            public object ArgsOf(string cmd) { lock (Commands) { int i = Commands.FindIndex(c => c == cmd || c.StartsWith(cmd + ":")); return i < 0 ? null : Args[i]; } }
        }

        /// <summary>A stream that hands out one byte per read, like a slow pipe.</summary>
        sealed class Trickle : Stream
        {
            readonly Stream inner;
            public Trickle(byte[] data) { inner = new MemoryStream(data); }
            public override int Read(byte[] b, int o, int c) { return inner.Read(b, o, Math.Min(1, c)); }
            public override bool CanRead { get { return true; } }
            public override bool CanSeek { get { return false; } }
            public override bool CanWrite { get { return false; } }
            public override long Length { get { return inner.Length; } }
            public override long Position { get { return inner.Position; } set { } }
            public override void Flush() { }
            public override long Seek(long o, SeekOrigin s) { return 0; }
            public override void SetLength(long v) { }
            public override void Write(byte[] b, int o, int c) { }
        }

        static void Island()
        {
            Step("frames", IpcFraming); Step("messages", DiscordMessages); Step("sign-in", DiscordSignIn); Step("vault", DiscordVaultFile); Step("island settings", IslandSettings); Step("audio mapping", AudioMapping);
            Step("places", IslandPlaces); Step("seek bar", SeekBar); Step("title scroll", TitleScroll); Step("pictures", IslandPictures); Step("sound outputs", AudioOutputChoice); Step("hub", HubList); Step("cover tracking", CoverTracking); Step("app windows", AppWindows); Step("channel memory", ChannelMemory);
        }

        // Mostly waiting for a fake Discord with a pipe and a folder of its own, so each can run beside the others: part "link0", "link1"...
        static readonly KeyValuePair<string, Action>[] Links =
        {
            new KeyValuePair<string, Action>("fake Discord", DiscordWithFakeApp),
            new KeyValuePair<string, Action>("channels", DiscordChannelsWithFakeApp),
            new KeyValuePair<string, Action>("channel states", DiscordChannelStates),
            new KeyValuePair<string, Action>("Discord buttons", DiscordButtons),
            new KeyValuePair<string, Action>("Hub app icons", HubOwnApps),
            new KeyValuePair<string, Action>("join and read races", DiscordJoinAndReadRaces),
            new KeyValuePair<string, Action>("no token", DiscordWithoutToken),
            new KeyValuePair<string, Action>("no Discord", DiscordNotThere),
            new KeyValuePair<string, Action>("ping while Discord writes", DiscordPingWhileWriting),
        };

        static void IslandLink(int only)
        {
            for (int i = 0; i < Links.Length; i++) if (only < 0 || only == i) Step(Links[i].Key, Links[i].Value);
        }

        /// <summary>A test that waits for something that never comes must fail, not hang the whole run.</summary>
        static void Step(string name, Action test)
        {
            Exception error = null;
            var t = new Thread(() => { try { test(); } catch (Exception ex) { error = ex; } }) { IsBackground = true };
            t.Start();
            if (!t.Join(120000)) { failed++; Console.WriteLine("FAIL " + name + ": stuck"); return; }
            if (error != null) { failed++; Console.WriteLine("FAIL " + name + ": " + error); }
        }

        // ------------------------------------------------------------------ Discord's frames

        static void IpcFraming()
        {
            string json = "{\"cmd\":\"x\",\"data\":\"é🔥\"}";
            var bytes = Ipc.Encode(Ipc.Frame, json);
            Eq(8 + Encoding.UTF8.GetByteCount(json), bytes.Length, "frame length counts bytes, not letters");
            Eq(1, BitConverter.ToInt32(bytes, 0), "frame operation comes first");
            Eq(Encoding.UTF8.GetByteCount(json), BitConverter.ToInt32(bytes, 4), "frame size comes second");
            int op, len;
            Eq(true, Ipc.Header(bytes, out op, out len), "good header");
            Eq(false, Ipc.Header(new byte[] { 9, 0, 0, 0, 1, 0, 0, 0 }, out op, out len), "unknown operation refused");
            Eq(false, Ipc.Header(new byte[] { 1, 0, 0, 0, 255, 255, 255, 127 }, out op, out len), "huge size refused");
            Eq(false, Ipc.Header(new byte[] { 1, 0, 0, 0, 255, 255, 255, 255 }, out op, out len), "negative size refused");

            var p = Ipc.Read(new Trickle(bytes)).Result;
            Eq(json, p.Text, "frame read one byte at a time");
            Eq(Ipc.Frame, p.Op, "frame operation read back");
            Eq(null, Ipc.Read(new Trickle(bytes.Take(bytes.Length - 3).ToArray())).Result, "a frame cut short is not a frame");
            Eq(null, Ipc.Read(new Trickle(new byte[] { 1, 0, 0, 0, 255, 255, 255, 127 })).Result, "a frame with a huge size is dropped before anything is allocated");
            Eq(null, Ipc.Read(new Trickle(new byte[0])).Result, "an empty pipe");
        }

        static void DiscordMessages()
        {
            var sounds = DiscordLink.ReadSounds(Json.Parse("[{\"guild_id\":\"0\",\"sound_id\":\"7\",\"name\":\"Quack\",\"emoji_name\":\"🦆\"},{\"sound_id\":8},{\"name\":\"no id\"}]"));
            Eq(2, sounds.Length, "sounds without an id are left out");
            Eq("0:7", sounds[0].Key, "sound key");
            Eq("🦆 Quack", sounds[0].Name, "sound name with its emoji");
            Eq("0:8", sounds[1].Key, "a number as sound id, no guild means the default sounds");
            Eq(0, DiscordLink.ReadSounds(null).Length, "no sounds");
            Eq(0, DiscordLink.ReadSounds(Json.Parse("{\"x\":1}")).Length, "an object is not a list of sounds");
            Eq("a", Json.Str(Json.Parse("{\"a\":{\"b\":\"a\"}}"), "a", "b"), "nested value");
            Eq(null, Json.Str(Json.Parse("{\"a\":1}"), "a", "b", "c"), "missing path");
            Eq(null, Json.Parse("{broken"), "broken JSON");
            Eq(true, DiscordLink.ValidId("123456789012345678"), "application id");
            foreach (var bad in new[] { "", "12345", "12345678901234567890123", "1234567890123456a", " 123456789012345678", "client" }) Eq(false, DiscordLink.ValidId(bad), "not an application id: " + bad);
        }

        // ------------------------------------------------------------------ signing in

        static void DiscordSignIn()
        {
            // The example from RFC 7636
            Eq("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", DiscordAuth.Challenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"), "PKCE challenge");
            string v = DiscordAuth.NewVerifier(), w = DiscordAuth.NewVerifier();
            Eq(true, v.Length >= 43 && v.Length <= 128 && v.All(c => char.IsLetterOrDigit(c) || c == '-' || c == '_'), "verifier is long enough and url safe");
            Eq(true, v != w, "verifiers differ");

            string body = DiscordAuth.ExchangeBody("111", "c o/d+e", "ver", "");
            Eq(true, body.Contains("grant_type=authorization_code") && body.Contains("code=c%20o%2Fd%2Be") && body.Contains("code_verifier=ver") && body.Contains("client_id=111"), "exchange body");
            Eq(true, body.Contains("redirect_uri=http%3A%2F%2F127.0.0.1") && !body.Contains("client_secret"), "no secret is sent when there is none");
            Eq(true, DiscordAuth.ExchangeBody("111", "c", "ver", "s3").Contains("client_secret=s3"), "secret is sent when there is one");
            Eq(false, DiscordAuth.RefreshBody("111", "r", "").Contains("client_secret"), "refresh without a secret");
            Eq(true, DiscordAuth.RefreshBody("111", "r", "s").Contains("grant_type=refresh_token&refresh_token=r"), "refresh body");

            var vault = new DiscordVault { Refresh = "old" };
            var now = new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            Eq(true, DiscordAuth.ReadTokens("{\"access_token\":\"a\",\"refresh_token\":\"r\",\"expires_in\":604800}", vault, now), "tokens read");
            Eq("a r " + now.AddDays(7).Ticks, vault.Access + " " + vault.Refresh + " " + vault.Expires.Ticks, "tokens stored with their expiry");
            Eq(false, DiscordAuth.ReadTokens("{\"error\":\"invalid_grant\"}", vault, now), "an error is not a token");
            Eq(false, DiscordAuth.ReadTokens("", vault, now), "no answer");
            Eq("https://discord.com/api/oauth2/token", DiscordAuth.TokenUrl, "the one address the app signs in at");
        }

        static void DiscordVaultFile()
        {
            string dir = Path.Combine(Path.GetTempPath(), "bn-test-" + Guid.NewGuid().ToString("N")), path = Path.Combine(dir, "d.dat");
            try
            {
                Eq("", DiscordVault.Load(path).Access, "nothing stored yet");
                Eq("", new DiscordVault { Secret = "s", SecretFor = "1" }.SecretOf("2"), "a secret does not follow to another application");
                Eq("s", new DiscordVault { Secret = "s", SecretFor = "1" }.SecretOf("1"), "but works for its own");
                DiscordVault.Update(path, v => { v.Secret = "x"; v.SecretFor = "1"; });
                Eq("1", DiscordVault.Load(path).SecretFor, "the application of a secret is kept");
                DiscordVault.Delete(path);
                new DiscordVault { ClientId = "111", Access = "tok-A-123", Refresh = "tok-R-456", Secret = "sec-S-789", Expires = new DateTime(2031, 5, 5, 0, 0, 0, DateTimeKind.Utc) }.Save(path);
                var back = DiscordVault.Load(path);
                Eq("111 tok-A-123 tok-R-456 sec-S-789 " + new DateTime(2031, 5, 5, 0, 0, 0, DateTimeKind.Utc).Ticks, back.ClientId + " " + back.Access + " " + back.Refresh + " " + back.Secret + " " + back.Expires.Ticks, "tokens and secret survive");
                string raw = Encoding.UTF8.GetString(File.ReadAllBytes(path)) + Encoding.Unicode.GetString(File.ReadAllBytes(path));
                Eq(false, raw.Contains("tok-A") || raw.Contains("sec-S") || raw.Contains("tok-R"), "the file does not hold them in the clear");
                File.WriteAllBytes(path, new byte[] { 1, 2, 3, 4 });
                Eq("", DiscordVault.Load(path).Access, "a damaged file is no sign-in");
                DiscordVault.Delete(path);
                Eq(false, File.Exists(path), "sign out removes the file");
            }
            finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
        }

        static void IslandSettings()
        {
            var s = new Settings { Island = IslandMode.Title, IslandMedia = false, IslandDiscord = true, IslandHub = false, IslandGame = IslandInGame.Playing, DiscordId = "123456789012345678" };
            var back = Settings.Parse(s.Serialize());
            Eq("Title False True False 123456789012345678", back.Island + " " + back.IslandMedia + " " + back.IslandDiscord + " " + back.IslandHub + " " + back.DiscordId, "island settings survive save and load");
            Eq(IslandInGame.Playing, back.IslandGame, "the choice for games survives save and load");
            Eq(IslandInGame.Hide, new Settings().IslandGame, "by default the island hides over games");
            Eq("910 1210 0 2260 910", string.Join(" ", new[] { IslandForm.PlaceX(0, 2560, 740, 0), IslandForm.PlaceX(0, 2560, 140, 0) + 0 * 1 + 0, IslandForm.PlaceX(0, 2560, 300, -5000), IslandForm.PlaceX(0, 2560, 300, 5000), IslandForm.PlaceX(0, 2560, 740, 0) }.Select(x => x.ToString())), "the island starts in the middle and is never pushed past an edge");
            Eq(-1920 + 810, IslandForm.PlaceX(-1920, 1920, 300, 0), "the middle of a screen left of the main one");
            Eq("False True False True", string.Join(" ", new[] { IslandForm.IsMove(100, 103, 1f), IslandForm.IsMove(100, 105, 1f), IslandForm.IsMove(100, 106, 1.5f), IslandForm.IsMove(100, 92, 1.5f) }.Select(b => b.ToString())), "a small slip is still a click; a real move is not");
            Eq("False True False True", string.Join(" ", new[] { IslandForm.ShowOverGame(IslandInGame.Hide, true), IslandForm.ShowOverGame(IslandInGame.Show, false), IslandForm.ShowOverGame(IslandInGame.Playing, false), IslandForm.ShowOverGame(IslandInGame.Playing, true) }.Select(b => b.ToString())), "over a game: hidden, always, or only while something plays");
            Eq(s.Serialize(), back.Serialize(), "island settings round trip");
            Eq("Notch True True True ", new Settings().Island + " " + new Settings().IslandMedia + " " + new Settings().IslandDiscord + " " + new Settings().IslandHub + " " + new Settings().DiscordId, "island defaults: notch, all three pages, no Discord application");
            Eq(IslandMode.Notch, Settings.Parse("Island=Sideways").Island, "unknown island mode keeps the default");
            Eq("", Settings.Parse("DiscordId=not-a-number").DiscordId, "an application id that is not one is dropped");
            Eq(false, s.Serialize().ToLowerInvariant().Contains("secret") || s.Serialize().ToLowerInvariant().Contains("token"), "the settings file has no place for a secret or token");

            string dir = Path.Combine(Path.GetTempPath(), "bn-test-" + Guid.NewGuid().ToString("N")), path = Path.Combine(dir, "i.ini");
            try
            {
                var m = new IslandMemory { Page = IslandPage.Discord };
                m.Sounds.AddRange(new[] { "0:1", "55:66" });
                m.Save(path);
                var b = IslandMemory.Load(path);
                Eq("Discord 0:1,55:66", b.Page + " " + string.Join(",", b.Sounds), "open page and favourites are remembered");
                new IslandMemory { Page = IslandPage.Hub }.Save(path);
                Eq(IslandPage.Hub, IslandMemory.Load(path).Page, "hub page can be remembered");
                File.WriteAllText(path, "Sounds=" + string.Join("|", Enumerable.Range(1, 20).Select(i => "0:" + i)) + "\r\nPage=Nonsense");
                var many = IslandMemory.Load(path);
                Eq("8 Media", many.Sounds.Count + " " + many.Page, "no more than eight favourites; a bad page is the media page");
            }
            finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
        }

        // ------------------------------------------------------------------ which app is making the sound

        static void AudioMapping()
        {
            Eq("opera", string.Join(",", AppSound.Programs("OperaSoftware.OperaGXWebBrowser.1792134948")), "Opera GX plays through opera.exe");
            Eq("chrome", string.Join(",", AppSound.Programs("Chrome._crx_nngceckbapebfimnlniiiahkandclblb")), "a Chrome web app belongs to chrome.exe");
            Eq("chrome", string.Join(",", AppSound.Programs("Chrome")), "Chrome");
            Eq("msedge", string.Join(",", AppSound.Programs("MSEdge")), "Edge");
            Eq("firefox", string.Join(",", AppSound.Programs("308046B0AF4A39CB")), "Firefox");
            Eq("spotify", string.Join(",", AppSound.Programs("Spotify.exe")), "a classic program by its file name");
            Eq("Discord".ToLowerInvariant(), string.Join(",", AppSound.Programs("com.squirrel.Discord.Discord")), "a Squirrel app");
            foreach (var unknown in new[] { "", null, "SomeVendor.SomeApp", "Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic", "App", "com.example.thing.other.more" })
                Eq(0, AppSound.Programs(unknown).Length, "no guess for " + (unknown ?? "null"));
            Eq("Microsoft.ZuneMusic_8wekyb3d8bbwe", AppSound.Family("Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic"), "a Store app is found by its package family");
            Eq(null, AppSound.Family("Chrome"), "no family for a classic app");
            Eq(null, AppSound.Family("OperaSoftware.OperaGXWebBrowser.1"), "no family without an exclamation mark");
            Eq(null, AppSound.Family("a!b_c"), "underscore must come before the exclamation mark");
        }

        // ------------------------------------------------------------------ places on the island

        static IslandView View(IslandPage page, int pages = 3, bool rtl = false, bool media = true, DiscordStatus discord = DiscordStatus.Ready, bool voice = true, IslandMenu menu = IslandMenu.None, int favs = 0, int sounds = 0, int windows = 0, int scroll = 0, bool streaming = false, int channels = 0, bool openApp = false, bool seek = false, bool canSeek = true, int outputs = 0, int hub = 0)
        {
            bool sm = pages == 3 || (pages == 2 ? (page == IslandPage.Media || page == IslandPage.Discord || page == IslandPage.Hub) : page == IslandPage.Media);
            bool sd = pages == 3 || (pages == 2 ? (page == IslandPage.Media || page == IslandPage.Discord) : page == IslandPage.Discord);
            bool sh = pages == 3 || (pages == 2 ? page == IslandPage.Hub : page == IslandPage.Hub);
            return new IslandView { Page = page, ShowMedia = sm, ShowDiscord = sd, ShowHub = sh, Rtl = rtl, HasMedia = media, CanPrev = true, CanNext = true, CanToggle = true, HasSeek = seek, CanSeek = seek && canSeek, AppVolume = true, Discord = discord, InVoice = voice, ShareOk = true, StopKnown = true, ChannelCount = channels, OutputCount = outputs, HubCount = hub, CanOpenApp = openApp, Menu = menu, FavCount = favs, SoundCount = sounds, WindowCount = windows, Scroll = scroll, Streaming = streaming };
        }

        static void IslandPlaces()
        {
            Eq(new Size(46, 13), IslandLayout.RestSize(IslandMode.Notch, false, 1f, false), "notch size at 100 %");
            Eq(new Size(46, 13), IslandLayout.RestSize(IslandMode.Notch, true, 1f, false), "the notch does not grow when something plays");
            Eq(new Size(46, 13), IslandLayout.RestSize(IslandMode.Compact, false, 1f, false), "compact bar is the notch while nothing plays");
            Eq(new Size(120, 26), IslandLayout.RestSize(IslandMode.Compact, true, 1f, false), "compact bar size at 100 %");
            Eq(true, IslandLayout.RestSize(IslandMode.Title, true, 1f, false).Width > 120, "the bar with the title is a little larger");
            Eq(new Size(180, 39), IslandLayout.RestSize(IslandMode.Compact, true, 1.5f, false), "compact bar at 150 %");
            Eq(true, IslandLayout.RestSize(IslandMode.Compact, true, 1f, true).Width > 120, "hovering grows it a little");
            Eq(true, IslandLayout.RestSize(IslandMode.Compact, true, 1f, true).Width < 140, "but only a little");

            var rest = IslandLayout.RestSize(IslandMode.Title, true, 1f, false);
            var cover = IslandLayout.RestCover(rest, 1f);
            var text = IslandLayout.RestText(rest, 1f);
            Eq(true, cover.Right < text.Left && text.Right <= rest.Width && cover.Left >= 0 && cover.Bottom <= rest.Height, "cover and title sit inside the small bar, side by side");

            var kinds = new List<IslandView>();
            foreach (var rtl in new[] { false, true })
                foreach (var pages in new[] { 1, 2, 3 })
                {
                    kinds.Add(View(IslandPage.Media, pages, rtl));
                    kinds.Add(View(IslandPage.Media, pages, rtl, outputs: 1));
                    kinds.Add(View(IslandPage.Media, pages, rtl, outputs: 3));
                    kinds.Add(View(IslandPage.Media, pages, rtl, seek: true, canSeek: true));
                    kinds.Add(View(IslandPage.Media, pages, rtl, seek: true, canSeek: false));
                    kinds.Add(View(IslandPage.Media, pages, rtl, media: false));
                    kinds.Add(View(IslandPage.Media, pages, rtl, media: false, outputs: 3));
                    kinds.Add(View(IslandPage.Media, pages, rtl, menu: IslandMenu.Outputs, outputs: 0));
                    kinds.Add(View(IslandPage.Media, pages, rtl, menu: IslandMenu.Outputs, outputs: 3));
                    kinds.Add(View(IslandPage.Media, pages, rtl, menu: IslandMenu.Outputs, outputs: 12, scroll: 4));
                    kinds.Add(View(IslandPage.Media, pages, rtl, menu: IslandMenu.Outputs, outputs: 12, scroll: 99));
                    kinds.Add(View(IslandPage.Discord, pages, rtl));
                    kinds.Add(View(IslandPage.Discord, pages, rtl, voice: false));
                    foreach (var st in new[] { DiscordStatus.NoSetup, DiscordStatus.SignIn, DiscordStatus.Waiting, DiscordStatus.Connecting, DiscordStatus.Denied }) kinds.Add(View(IslandPage.Discord, pages, rtl, discord: st));
                    kinds.Add(View(IslandPage.Discord, pages, rtl, menu: IslandMenu.Sounds, favs: 0));
                    kinds.Add(View(IslandPage.Discord, pages, rtl, menu: IslandMenu.Sounds, favs: 5, sounds: 9));
                    kinds.Add(View(IslandPage.Discord, pages, rtl, menu: IslandMenu.Sounds, favs: 8, sounds: 30));
                    kinds.Add(View(IslandPage.Discord, pages, rtl, menu: IslandMenu.Edit, sounds: 30, scroll: 7));
                    kinds.Add(View(IslandPage.Discord, pages, rtl, menu: IslandMenu.Edit, sounds: 0));
                    kinds.Add(View(IslandPage.Discord, pages, rtl, menu: IslandMenu.Windows, windows: 2));
                    kinds.Add(View(IslandPage.Media, pages, rtl, openApp: true));
                    kinds.Add(View(IslandPage.Discord, pages, rtl, menu: IslandMenu.Channels, channels: 0));
                    kinds.Add(View(IslandPage.Discord, pages, rtl, menu: IslandMenu.Channels, channels: 3));
                    kinds.Add(View(IslandPage.Discord, pages, rtl, menu: IslandMenu.Channels, channels: 40, scroll: 9));
                    kinds.Add(View(IslandPage.Discord, pages, rtl, menu: IslandMenu.Windows, windows: 24, scroll: 99));
                    kinds.Add(View(IslandPage.Hub, pages, rtl, hub: 0));
                    kinds.Add(View(IslandPage.Hub, pages, rtl, hub: 3));
                    kinds.Add(View(IslandPage.Hub, pages, rtl, hub: 12, scroll: 3));
                    kinds.Add(View(IslandPage.Hub, pages, rtl, hub: 12, scroll: 99));
                }
            // Also Discord + Hub without Media
            foreach (var rtl in new[] { false, true })
            {
                var dh = View(IslandPage.Hub, 2, rtl, hub: 5); dh.ShowMedia = false; dh.ShowDiscord = true; dh.ShowHub = true;
                kinds.Add(dh);
            }
            foreach (float k in new[] { 1f, 1.25f, 2f })
                foreach (var v in kinds)
                {
                    var l = IslandLayout.Expanded(v, k);
                    string what = v.Page + "/" + v.Menu + "/" + v.Discord + " rtl=" + v.Rtl + " pages=" + v.PageCount + " k=" + k;
                    var all = new Rectangle(Point.Empty, l.Size);
                    Eq(true, l.Items.All(i => all.Contains(i.Rect)), "everything is inside the island: " + what);
                    Eq(300 * k, (float)l.Size.Width, "island is 300 wide: " + what);
                    Eq(true, l.Size.Height <= 200 * k, "island stays small: " + what);
                    bool overlap = false;
                    for (int a = 0; a < l.Items.Count; a++) for (int b = a + 1; b < l.Items.Count; b++) if (l.Items[a].Rect.IntersectsWith(l.Items[b].Rect)) overlap = true;
                    Eq(false, overlap, "nothing lies on something else: " + what);
                    bool wantSwitch = v.PageCount >= 2;
                    Eq(wantSwitch && v.ShowMedia, l.Find(Kind.PageMedia) != null, "media switch matches: " + what);
                    Eq(wantSwitch && v.ShowDiscord, l.Find(Kind.PageDiscord) != null, "discord switch matches: " + what);
                    Eq(wantSwitch && v.ShowHub, l.Find(Kind.PageHub) != null, "hub switch matches: " + what);
                }

            var m = IslandLayout.Expanded(View(IslandPage.Media), 1f);
            Eq(300, m.Size.Width, "media page width");
            Eq(true, m.Size.Height >= 80 && m.Size.Height <= 100, "media page is about 90 high");
            var play = m.Find(Kind.Play);
            Eq(Kind.Play, m.At(new Point(play.Rect.X + 3, play.Rect.Y + 3)).Kind, "a click on the play key lands on it");
            Eq(null, m.At(new Point(2, m.Size.Height - 2)), "no key in the corner");
            Eq(null, m.At(new Point(m.Find(Kind.Title).Rect.X + 4, m.Find(Kind.Title).Rect.Y + 4)), "text is not a key");
            Eq(true, m.Find(Kind.VolApp).Rect.Right < m.Find(Kind.MutePc).Rect.Left, "app volume left of computer volume");
            var noKeys = IslandLayout.Expanded(new IslandView { Page = IslandPage.Media, HasMedia = true, CanToggle = true }, 1f);
            Eq("False True False", noKeys.Find(Kind.Prev).Enabled + " " + noKeys.Find(Kind.Play).Enabled + " " + noKeys.Find(Kind.Next).Enabled, "keys the player does not support are off");
            Eq(false, noKeys.Find(Kind.VolApp).Enabled || noKeys.Find(Kind.MuteApp).Enabled, "app volume is off when the app cannot be told");
            Eq(true, noKeys.Find(Kind.VolPc).Enabled, "computer volume is always there");

            var rtlMedia = IslandLayout.Expanded(View(IslandPage.Media, rtl: true), 1f);
            Eq(true, rtlMedia.Find(Kind.Cover).Rect.X > 150, "cover on the right in a right-to-left language");
            Eq(true, rtlMedia.Find(Kind.Prev).Rect.X < rtlMedia.Find(Kind.Play).Rect.X && rtlMedia.Find(Kind.Play).Rect.X < rtlMedia.Find(Kind.Next).Rect.X, "keys keep their order in a right-to-left language");
            Eq(true, rtlMedia.Find(Kind.Prev).Rect.X < rtlMedia.Find(Kind.Cover).Rect.X, "keys sit under the title, beside the cover");
            Eq(true, rtlMedia.Find(Kind.PageMedia).Rect.X < 100, "page switch on the left in a right-to-left language");

            var d = IslandLayout.Expanded(View(IslandPage.Discord), 1f);
            Eq("Mic Deaf Sounds Share", string.Join(" ", new[] { Kind.Mic, Kind.Deaf, Kind.Sounds, Kind.Share }.OrderBy(x => d.Find(x).Rect.X)), "buttons in a row: mute, deafen, soundboard, share");
            Eq("True True True True", string.Join(" ", new[] { Kind.Mic, Kind.Deaf, Kind.Sounds, Kind.Share }.Select(x => d.Find(x).Enabled.ToString())), "in a voice channel everything works");
            var out_ = IslandLayout.Expanded(View(IslandPage.Discord, voice: false), 1f);
            Eq("True True False False", string.Join(" ", new[] { Kind.Mic, Kind.Deaf, Kind.Sounds, Kind.Share }.Select(x => out_.Find(x).Enabled.ToString())), "outside a voice channel, soundboard and sharing are off");
            Eq(true, IslandLayout.Expanded(View(IslandPage.Discord, voice: false, streaming: true), 1f).Find(Kind.Share).Enabled, "a stream can be stopped when we know which program it is");
            var unknownStream = View(IslandPage.Discord, voice: true, streaming: true); unknownStream.StopKnown = false;
            Eq(false, IslandLayout.Expanded(unknownStream, 1f).Find(Kind.Share).Enabled, "a stream we cannot name is not stopped by guessing");
            var noScope = View(IslandPage.Discord); noScope.ShareOk = false;
            Eq(false, IslandLayout.Expanded(noScope, 1f).Find(Kind.Share).Enabled, "sharing is off while Discord does not tell us about it");
            Eq(true, IslandLayout.Expanded(noScope, 1f).Find(Kind.Sounds).Enabled, "the soundboard does not depend on that");
            var tight = IslandLayout.Expanded(View(IslandPage.Media), 1f);
            Eq(true, tight.Find(Kind.Play).Rect.Top - tight.Find(Kind.Artist).Rect.Bottom >= 2 && tight.Find(Kind.VolApp).Rect.Top - tight.Find(Kind.Play).Rect.Bottom >= 2, "the keys have room above and below");
            Eq(150, tight.Find(Kind.Play).Rect.X + tight.Find(Kind.Play).Rect.Width / 2, "and sit in the middle of the island");
            Eq(true, IslandForm.IsPlainMaximized(true, 0xC00000 | 0x10000000) && !IslandForm.IsPlainMaximized(true, unchecked((int)0x90000000)) && !IslandForm.IsPlainMaximized(false, 0xC00000), "a maximized window with a title bar is not a game; one without is");
            Eq(true, IslandForm.MatterMove(0, new IntPtr(5), new IntPtr(5)) && !IslandForm.MatterMove(0, new IntPtr(5), new IntPtr(6)) && !IslandForm.MatterMove(-4, new IntPtr(5), new IntPtr(5)) && !IslandForm.MatterMove(0, IntPtr.Zero, IntPtr.Zero), "only the move of the window in front counts");
            Eq(true, IslandLayout.Expanded(View(IslandPage.Discord, discord: DiscordStatus.NoSetup), 1f).Find(Kind.Setup) != null, "not set up: a button to the settings");
            Eq(null, IslandLayout.Expanded(View(IslandPage.Discord, discord: DiscordStatus.NoSetup), 1f).Find(Kind.Mic), "not set up: no controls");
            Eq(null, IslandLayout.Expanded(View(IslandPage.Discord, discord: DiscordStatus.Waiting), 1f).Find(Kind.Setup), "Discord not running: nothing to set up");

            var grid = IslandLayout.Expanded(View(IslandPage.Discord, menu: IslandMenu.Sounds, favs: 8, sounds: 30), 1f);
            Eq(8, grid.Items.Count(i => i.Kind == Kind.Sound), "at most eight sounds on the grid");
            Eq(2, grid.Items.Where(i => i.Kind == Kind.Sound).Select(i => i.Rect.Y).Distinct().Count(), "in two rows");
            Eq(1, IslandLayout.Expanded(View(IslandPage.Discord, menu: IslandMenu.Sounds, favs: 3, sounds: 30), 1f).Items.Where(i => i.Kind == Kind.Sound).Select(i => i.Rect.Y).Distinct().Count(), "a few sounds fit in one row");
            Eq(true, IslandLayout.Expanded(View(IslandPage.Discord, menu: IslandMenu.Sounds, favs: 0), 1f).Find(Kind.Empty) != null, "no favourites yet: a hint");
            var edit = IslandLayout.Expanded(View(IslandPage.Discord, menu: IslandMenu.Edit, sounds: 30, scroll: 7), 1f);
            Eq("7 8 9 10 11", string.Join(" ", edit.Items.Where(i => i.Kind == Kind.SoundRow).Select(i => i.Index.ToString())), "five sounds at a time, from where it is scrolled to");
            Eq("25 26 27 28 29", string.Join(" ", IslandLayout.Expanded(View(IslandPage.Discord, menu: IslandMenu.Windows, windows: 30, scroll: 500), 1f).Items.Where(i => i.Kind == Kind.WindowRow).Select(i => i.Index.ToString())), "scrolling stops at the end of the list");
            Eq(true, IslandLayout.Expanded(View(IslandPage.Discord, menu: IslandMenu.Windows, windows: 2), 1f).Size.Height < IslandLayout.Expanded(View(IslandPage.Discord, menu: IslandMenu.Windows, windows: 20), 1f).Size.Height, "a short list is a short island");
            Eq(true, grid.Find(Kind.EditToggle) != null && edit.Find(Kind.EditToggle) != null, "edit button on both sound pages");

            // the cover and the text open the app that plays, when it is known
            var known = IslandLayout.Expanded(View(IslandPage.Media, openApp: true), 1f);
            Eq("Cover Title Artist", string.Join(" ", new[] { Kind.Cover, Kind.Title, Kind.Artist }.Select(x => known.At(new Point(known.Find(x).Rect.X + 3, known.Find(x).Rect.Y + 3)).Kind.ToString())), "cover, title and artist can be clicked");
            Eq(null, m.At(new Point(m.Find(Kind.Cover).Rect.X + 3, m.Find(Kind.Cover).Rect.Y + 3)), "an app that is not known: the cover is no button");

            // the way into the list of channels, and out of a channel
            var inVoice = IslandLayout.Expanded(View(IslandPage.Discord), 1f);
            Eq(true, inVoice.Find(Kind.Leave) != null && inVoice.Find(Kind.Join) != null && inVoice.Find(Kind.Channels) == null, "in a channel: the line opens the list");
            Eq("0 1", string.Join(" ", inVoice.Items.Where(i => i.Kind == Kind.Leave && i.Enabled).Select(i => i.Index.ToString())), "in a channel: the door button leaves too, next to the word");
            var switching = IslandLayout.Expanded(View(IslandPage.Discord, menu: IslandMenu.Channels, channels: 4), 1f);
            Eq(true, switching.Find(Kind.Join) != null && switching.Find(Kind.Line) == null, "the line above the list closes it");
            Eq(true, out_.Find(Kind.Leave) == null && out_.Find(Kind.Join) != null && out_.Find(Kind.Channels).Enabled, "not in a channel: the page itself offers the list, and nothing to leave");
            Eq(true, IslandLayout.Expanded(View(IslandPage.Discord, discord: DiscordStatus.Waiting), 1f).Find(Kind.OpenDiscord) != null, "the Discord button is there even when Discord is not connected");
            Eq(true, IslandLayout.Expanded(View(IslandPage.Discord, discord: DiscordStatus.NoSetup), 1f).Find(Kind.OpenDiscord).Enabled, "and when it is not set up");
            var chans = IslandLayout.Expanded(View(IslandPage.Discord, menu: IslandMenu.Channels, channels: 40, scroll: 9), 1f);
            Eq("9 10 11 12 13", string.Join(" ", chans.Items.Where(i => i.Kind == Kind.ChannelRow).Select(i => i.Index.ToString())), "five channels at a time, scrolled");
            Eq(true, chans.Size.Width == 300 && chans.Size.Height <= 200, "the list keeps the width of the island");
            Eq(Kind.ChannelStar, chans.At(new Point(chans.Find(Kind.ChannelStar).Rect.X + 2, chans.Find(Kind.ChannelStar).Rect.Y + 2)).Kind, "the star is its own button, left of the name");
            Eq(true, IslandLayout.Expanded(View(IslandPage.Discord, menu: IslandMenu.Channels, channels: 0), 1f).Find(Kind.Empty) != null, "nothing to list: a line says so");

            // sound output button and list on the media page
            Eq(null, IslandLayout.Expanded(View(IslandPage.Media, outputs: 0), 1f).Find(Kind.Outputs), "no outputs: button hidden");
            Eq(null, IslandLayout.Expanded(View(IslandPage.Media, outputs: 1), 1f).Find(Kind.Outputs), "only one output: button hidden");
            var withOut = IslandLayout.Expanded(View(IslandPage.Media, outputs: 3), 1f);
            var outBtn = withOut.Find(Kind.Outputs);
            Eq(true, outBtn != null && withOut.Size.Width == 300, "two or more outputs: button shown without widening the page");
            Eq(150, withOut.Find(Kind.Play).Rect.X + withOut.Find(Kind.Play).Rect.Width / 2, "keys stay centred with the output button");
            Eq(true, outBtn.Rect.Y == withOut.Find(Kind.Next).Rect.Y && outBtn.Rect.Left > withOut.Find(Kind.Next).Rect.Right, "output button sits at the end of the key row");
            Eq(false, outBtn.Rect.IntersectsWith(withOut.Find(Kind.Cover).Rect), "output button does not touch the cover");
            Eq(Kind.Outputs, withOut.At(new Point(outBtn.Rect.X + 4, outBtn.Rect.Y + 4)).Kind, "output button hit test");
            var rtlOut = IslandLayout.Expanded(View(IslandPage.Media, rtl: true, outputs: 3), 1f);
            var rtlBtn = rtlOut.Find(Kind.Outputs);
            Eq(150, rtlOut.Find(Kind.Play).Rect.X + rtlOut.Find(Kind.Play).Rect.Width / 2, "keys stay centred in right-to-left with the output button");
            Eq(true, rtlBtn.Rect.Right < rtlOut.Find(Kind.Prev).Rect.Left && rtlBtn.Rect.Left < 50, "output button moves to the far end in right-to-left");
            Eq(false, rtlBtn.Rect.IntersectsWith(rtlOut.Find(Kind.Cover).Rect), "output button does not touch the cover in right-to-left");
            Eq(Kind.Outputs, rtlOut.At(new Point(rtlBtn.Rect.X + 4, rtlBtn.Rect.Y + 4)).Kind, "output button hit test in right-to-left");

            var outList = IslandLayout.Expanded(View(IslandPage.Media, menu: IslandMenu.Outputs, outputs: 12, scroll: 4), 1f);
            Eq("4 5 6 7 8", string.Join(" ", outList.Items.Where(i => i.Kind == Kind.OutputRow).Select(i => i.Index.ToString())), "five outputs at a time, scrolled");
            Eq("7 8 9 10 11", string.Join(" ", IslandLayout.Expanded(View(IslandPage.Media, menu: IslandMenu.Outputs, outputs: 12, scroll: 99), 1f).Items.Where(i => i.Kind == Kind.OutputRow).Select(i => i.Index.ToString())), "output scrolling stops at the end");
            var hitRow = outList.Find(Kind.OutputRow);
            var hitAt = outList.At(new Point(hitRow.Rect.X + 8, hitRow.Rect.Y + 6));
            Eq(true, hitAt != null && hitAt.Kind == Kind.OutputRow && hitAt.Index == 4, "output row hit test returns the scrolled index");
            Eq(null, outList.At(new Point(outList.Find(Kind.Line).Rect.X + 4, outList.Find(Kind.Line).Rect.Y + 4)), "output header line is not a button");
            Eq(true, IslandLayout.Expanded(View(IslandPage.Media, menu: IslandMenu.Outputs, outputs: 2), 1f).Size.Height < outList.Size.Height, "a short output list is a short island");
            Eq(true, IslandLayout.Expanded(View(IslandPage.Media, menu: IslandMenu.Outputs, outputs: 0), 1f).Find(Kind.Empty) != null, "no outputs in list: empty line");

            // hub page: up to 7 rows, scrolling, hit test, empty line and page switch
            var hubList = IslandLayout.Expanded(View(IslandPage.Hub, 3, hub: 12, scroll: 3), 1f);
            Eq("3 4 5 6 7 8 9", string.Join(" ", hubList.Items.Where(i => i.Kind == Kind.HubRow).Select(i => i.Index.ToString())), "seven hub rows at a time, scrolled");
            Eq("5 6 7 8 9 10 11", string.Join(" ", IslandLayout.Expanded(View(IslandPage.Hub, 3, hub: 12, scroll: 99), 1f).Items.Where(i => i.Kind == Kind.HubRow).Select(i => i.Index.ToString())), "hub scrolling stops at the end");
            var hubHitRow = hubList.Find(Kind.HubRow);
            var hubHitAt = hubList.At(new Point(hubHitRow.Rect.X + 8, hubHitRow.Rect.Y + 6));
            Eq(true, hubHitAt != null && hubHitAt.Kind == Kind.HubRow && hubHitAt.Index == 3, "hub row hit test returns the scrolled index");
            Eq(null, hubList.At(new Point(hubList.Find(Kind.Line).Rect.X + 4, hubList.Find(Kind.Line).Rect.Y + 4)), "hub header line is not a button");
            var hubBtn = hubList.Find(Kind.PageHub);
            Eq(Kind.PageHub, hubList.At(new Point(hubBtn.Rect.X + 4, hubBtn.Rect.Y + 4)).Kind, "hub switch hit test");
            var rtlHub = IslandLayout.Expanded(View(IslandPage.Hub, 3, rtl: true, hub: 5), 1f);
            Eq(Kind.PageHub, rtlHub.At(new Point(rtlHub.Find(Kind.PageHub).Rect.X + 4, rtlHub.Find(Kind.PageHub).Rect.Y + 4)).Kind, "hub switch hit test in right-to-left");
            Eq(true, IslandLayout.Expanded(View(IslandPage.Hub, 1, hub: 2), 1f).Size.Height < hubList.Size.Height, "a short hub list is a short island");
            var emptyHub = IslandLayout.Expanded(View(IslandPage.Hub, 1, hub: 0), 1f);
            Eq(true, emptyHub.Find(Kind.Empty) != null && emptyHub.Find(Kind.HubRow) == null && emptyHub.Find(Kind.PageHub) == null, "hub alone with no rows: empty line, no switch");
            Eq(null, emptyHub.At(new Point(emptyHub.Find(Kind.Empty).Rect.X + 4, emptyHub.Find(Kind.Empty).Rect.Y + 4)), "empty hub line is not a button");
        }

        static void SeekBar()
        {
            var t0 = new DateTime(2030, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            var len = TimeSpan.FromSeconds(120);

            // Position now: playing, playback rate, paused, clamped, past the end
            Eq(TimeSpan.FromSeconds(25), MediaInfo.PositionNow(TimeSpan.FromSeconds(10), len, t0, true, 1, t0.AddSeconds(15)), "playing advances from PositionAt");
            Eq(TimeSpan.FromSeconds(40), MediaInfo.PositionNow(TimeSpan.FromSeconds(10), len, t0, true, 2, t0.AddSeconds(15)), "playing takes the playback rate into account");
            Eq(TimeSpan.FromSeconds(25), MediaInfo.PositionNow(TimeSpan.FromSeconds(10), len, t0, true, 0, t0.AddSeconds(15)), "unknown playback rate falls back to normal speed");
            Eq(TimeSpan.FromSeconds(10), MediaInfo.PositionNow(TimeSpan.FromSeconds(10), len, t0, false, 1, t0.AddSeconds(50)), "paused stays where it was");
            Eq(TimeSpan.Zero, MediaInfo.PositionNow(TimeSpan.FromSeconds(-5), len, t0, false, 1, t0), "negative position clamps to zero");
            Eq(TimeSpan.FromSeconds(10), MediaInfo.PositionNow(TimeSpan.FromSeconds(10), len, t0, true, 1, t0.AddSeconds(-5)), "a clock slightly behind PositionAt does not step backwards");
            Eq(len, MediaInfo.PositionNow(TimeSpan.FromSeconds(100), len, t0, true, 1, t0.AddSeconds(50)), "playing past the end clamps to the length");
            Eq(len, MediaInfo.PositionNow(TimeSpan.FromSeconds(150), len, t0, false, 1, t0), "paused past the end clamps to the length");
            Eq(TimeSpan.Zero, MediaInfo.PositionNow(TimeSpan.FromSeconds(10), TimeSpan.Zero, t0, true, 1, t0.AddSeconds(5)), "unknown length stays at zero");
            Eq(false, new MediaInfo { Length = TimeSpan.Zero }.HasTimeline, "unknown length hides the seek bar");
            Eq(false, new MediaInfo { Length = TimeSpan.FromMilliseconds(999) }.HasTimeline, "under one second hides the seek bar");
            Eq(true, new MediaInfo { Length = TimeSpan.FromSeconds(1) }.HasTimeline, "one second or more shows the seek bar");
            var sample = new MediaInfo { Position = TimeSpan.FromSeconds(20), Length = len, PositionAt = t0, Playing = true, PlaybackRate = 1.5 };
            Eq(TimeSpan.FromSeconds(35), sample.PositionNow(t0.AddSeconds(10)), "MediaInfo helper uses its own fields");

            // Layout with and without the seek bar, hit testing and right-to-left
            var plain = IslandLayout.Expanded(View(IslandPage.Media, seek: false), 1f);
            var withSeek = IslandLayout.Expanded(View(IslandPage.Media, seek: true, canSeek: true), 1f);
            var readOnly = IslandLayout.Expanded(View(IslandPage.Media, seek: true, canSeek: false), 1f);
            Eq(null, plain.Find(Kind.Seek), "no seek bar without a length");
            Eq(true, withSeek.Size.Height > plain.Size.Height && withSeek.Size.Height - plain.Size.Height <= 12, "seek bar grows the media page by at most 12 px");
            var bar = withSeek.Find(Kind.Seek);
            Eq(true, bar != null && bar.Rect.Height >= 10, "seek bar has a bigger hit area than its thin line");
            Eq(true, bar.Rect.Top >= withSeek.Find(Kind.Play).Rect.Bottom && bar.Rect.Bottom <= withSeek.Find(Kind.VolApp).Rect.Top, "seek bar sits between the keys and the volume row");
            Eq(false, bar.Rect.IntersectsWith(withSeek.Find(Kind.Cover).Rect), "seek bar does not touch the cover");
            Eq(true, new Rectangle(Point.Empty, withSeek.Size).Contains(bar.Rect), "seek bar sits inside the page");
            Eq(Kind.Seek, withSeek.At(new Point(bar.Rect.X + bar.Rect.Width / 2, bar.Rect.Y + 1)).Kind, "hit test finds the seek bar near its top edge");
            Eq(Kind.Seek, withSeek.At(new Point(bar.Rect.X + bar.Rect.Width / 2, bar.Rect.Bottom - 1)).Kind, "and near its bottom edge");
            var roBar = readOnly.Find(Kind.Seek);
            Eq(true, roBar != null && !roBar.Enabled, "display-only seek bar is present but disabled");
            Eq(null, readOnly.At(new Point(roBar.Rect.X + roBar.Rect.Width / 2, roBar.Rect.Y + roBar.Rect.Height / 2)), "display-only seek bar is not clickable");

            // Right-to-left layout and seek value from a mouse x
            var rtl = IslandLayout.Expanded(View(IslandPage.Media, rtl: true, seek: true, canSeek: true), 1f);
            var rtlBar = rtl.Find(Kind.Seek);
            Eq(true, rtlBar != null && new Rectangle(Point.Empty, rtl.Size).Contains(rtlBar.Rect), "right-to-left seek bar stays inside the page");
            Eq(bar.Rect, rtlBar.Rect, "symmetric seek bar stays centered when mirrored");

            var trackLen = TimeSpan.FromSeconds(200);
            int leftEdge = bar.Rect.X + 6, rightEdge = bar.Rect.Right - 6, mid = (leftEdge + rightEdge) / 2;
            Eq(TimeSpan.Zero, IslandLayout.SeekValue(bar.Rect, leftEdge, trackLen, 1f, false), "left end is zero");
            Eq(TimeSpan.Zero, IslandLayout.SeekValue(bar.Rect, bar.Rect.X - 40, trackLen, 1f, false), "past the left clamps to zero");
            Eq(TimeSpan.FromSeconds(100), IslandLayout.SeekValue(bar.Rect, mid, trackLen, 1f, false), "middle is half the length");
            Eq(trackLen, IslandLayout.SeekValue(bar.Rect, rightEdge, trackLen, 1f, false), "right end is the full length");
            Eq(trackLen, IslandLayout.SeekValue(bar.Rect, bar.Rect.Right + 40, trackLen, 1f, false), "past the right clamps to the length");
            Eq(TimeSpan.Zero, IslandLayout.SeekValue(rtlBar.Rect, rightEdge, trackLen, 1f, true), "right-to-left starts at the right end");
            Eq(TimeSpan.FromSeconds(100), IslandLayout.SeekValue(rtlBar.Rect, mid, trackLen, 1f, true), "right-to-left middle is still half");
            Eq(trackLen, IslandLayout.SeekValue(rtlBar.Rect, leftEdge, trackLen, 1f, true), "right-to-left ends at the left end");
            Eq(trackLen, IslandLayout.SeekValue(bar.Rect, leftEdge + 67, trackLen, 1f, false) + IslandLayout.SeekValue(rtlBar.Rect, leftEdge + 67, trackLen, 1f, true), "right-to-left mirrors every point along the bar");
            Eq(TimeSpan.Zero, IslandLayout.SeekValue(bar.Rect, mid, TimeSpan.Zero, 1f, false), "zero length always maps to zero");
        }

        static void TitleScroll()
        {
            bool moving; double wait;
            Eq(0f, Marquee.Offset(5000, 80, 100, 1f, out moving, out wait), "a title that fits stays");
            Eq(false, moving, "a title that fits does not move");
            Eq(0f, Marquee.Offset(100, 300, 100, 1f, out moving, out wait), "a long title waits first");
            Eq("False 2400", moving + " " + (int)wait, "and says how long");
            float x = Marquee.Offset(Marquee.PauseMs + 1000, 300, 100, 1f, out moving, out wait);
            Eq(true, moving && x < 0 && x > -300, "then slides to the left");
            Eq(true, Math.Abs(x + (float)Marquee.Speed) < .01f, "at a steady speed");
            Eq(true, Math.Abs(Marquee.Offset(Marquee.PauseMs + 1000, 300, 100, 2f, out moving, out wait) + (float)Marquee.Speed * 2) < .01f, "faster on a bigger screen");
            double run = (300 + Marquee.Gap) / Marquee.Speed * 1000;
            float end = Marquee.Offset(Marquee.PauseMs + run - 1, 300, 100, 1f, out moving, out wait);
            Eq(true, Math.Abs(end + Marquee.Period(300, 1f)) < 1f, "one pass ends when the second copy is where the first began");
            Eq(0f, Marquee.Offset(Marquee.PauseMs + run + 10, 300, 100, 1f, out moving, out wait), "and then it pauses again");
            Eq(false, moving, "pausing between passes");
        }

        static void IslandPictures()
        {
            string dir = Path.Combine(Path.GetTempPath(), "bn-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                Eq(0, IslandForm.Reserved(new Rectangle(0, 0, 1920, 1080)), "nothing is reserved while the island is not on screen");
                var info = new MediaInfo { AppId = "Fake.Player", Title = "Song \U0001F338 name", Artist = "Band", Playing = true, CanToggle = true, CanNext = true, Cover = new Bitmap(96, 96) };
                var ready = new DiscordState { Status = DiscordStatus.Ready, InVoice = true, Channel = "Squad", Sounds = new[] { new DiscordSound { Id = "1", Name = "Quack" } } };
                var windows = new List<ShareWindow> { new ShareWindow { Pid = 1, Title = "Notes" } };
                using (var f = new IslandForm(new Settings { Island = IslandMode.Compact }, a => a(), Path.Combine(dir, "i.ini"), Path.Combine(dir, "d.dat")))
                {
                    foreach (float k in new[] { 1f, 1.5f, 2f })
                    {
                        using (var b = f.Preview(false, IslandPage.Media, IslandMenu.None, ready, info, windows, k, .5f, .5f, false))
                        {
                            Eq(IslandLayout.RestSize(IslandMode.Compact, true, k, false), b.Size, "compact picture has the size of the layout, k=" + k);
                            Eq(0, b.GetPixel(0, 0).A, "corner of the pill is see-through, so clicks go through, k=" + k);
                            Eq(true, b.GetPixel(b.Width / 2, b.Height / 2).A > 200, "middle of the pill is solid, k=" + k);
                        }
                        using (var b = f.Preview(true, IslandPage.Media, IslandMenu.None, ready, info, windows, k, .5f, .5f, false))
                        {
                            Eq(f.CurrentLayout.Size, b.Size, "opened picture has the size of the layout, k=" + k);
                            Eq(0, b.GetPixel(0, 0).A, "corner of the opened island is see-through, k=" + k);
                        }
                    }
                    foreach (var menu in new[] { IslandMenu.None, IslandMenu.Sounds, IslandMenu.Edit, IslandMenu.Windows })
                        using (var b = f.Preview(true, IslandPage.Discord, menu, ready, info, windows, 1f, 0, 0, false)) Eq(true, b.Width == 300, "Discord page " + menu + " draws");
                    using (var b = f.Preview(true, IslandPage.Discord, IslandMenu.None, new DiscordState { Status = DiscordStatus.NoSetup }, info, windows, 1f, 0, 0, false)) Eq(true, b.Height > 0, "not set up draws");
                    using (var b = f.Preview(true, IslandPage.Media, IslandMenu.None, ready, null, windows, 1f, 0, 0, false)) Eq(true, b.Height > 0, "nothing playing draws");
                    var seekInfo = new MediaInfo { AppId = "Fake.Player", Title = "Song", Artist = "Band", Playing = true, CanToggle = true, CanSeek = true, Position = TimeSpan.FromSeconds(40), Length = TimeSpan.FromSeconds(120), PositionAt = DateTime.UtcNow, Cover = info.Cover };
                    using (var b = f.Preview(true, IslandPage.Media, IslandMenu.None, ready, seekInfo, windows, 1f, .5f, .5f, false)) Eq(f.CurrentLayout.Size, b.Size, "media page with seek bar draws");

                    // sound output list: long name, empty name, check mark on the default row only, failure line, RTL
                    var longOut = new string('W', 180);
                    var outs = new[]
                    {
                        new AudioDevice { Id = "1", Name = "Speakers", Default = true },
                        new AudioDevice { Id = "2", Name = "Speakers", Default = false },
                        new AudioDevice { Id = "3", Name = longOut, Default = false },
                        new AudioDevice { Id = "4", Name = "", Default = false },
                    };
                    f.SetOutputs(outs, false);
                    using (var b = f.Preview(true, IslandPage.Media, IslandMenu.Outputs, ready, info, windows, 1f, .5f, .5f, false))
                    {
                        Eq(300, b.Width, "outputs list draws at island width");
                        var r0 = f.CurrentLayout.Items.First(i => i.Kind == Kind.OutputRow && i.Index == 0).Rect;
                        var r1 = f.CurrentLayout.Items.First(i => i.Kind == Kind.OutputRow && i.Index == 1).Rect;
                        Eq(true, MaxRed(b, new Rectangle(r0.X + 4, r0.Y + 4, 14, 14)) > 140, "check mark is drawn on the current output");
                        Eq(true, MaxRed(b, new Rectangle(r1.X + 4, r1.Y + 4, 14, 14)) < 40, "no check mark on other outputs");
                    }
                    f.SetOutputs(outs, true);
                    using (var b = f.Preview(true, IslandPage.Media, IslandMenu.Outputs, ready, info, windows, 1f, .5f, .5f, false)) Eq(300, b.Width, "outputs list with failure line draws");
                    f.SetOutputs(new AudioDevice[0], false);
                    using (var b = f.Preview(true, IslandPage.Media, IslandMenu.Outputs, ready, info, windows, 1f, .5f, .5f, false)) Eq(300, b.Width, "empty outputs list draws");
                    f.SetOutputs(outs, false);
                    Lang.Use("ar");
                    using (var b = f.Preview(true, IslandPage.Media, IslandMenu.Outputs, ready, info, windows, 1f, .5f, .5f, false))
                    {
                        Eq(300, b.Width, "outputs list right to left draws");
                        var r0 = f.CurrentLayout.Items.First(i => i.Kind == Kind.OutputRow && i.Index == 0).Rect;
                        var r1 = f.CurrentLayout.Items.First(i => i.Kind == Kind.OutputRow && i.Index == 1).Rect;
                        Eq(true, MaxRed(b, new Rectangle(r0.Right - 18, r0.Y + 4, 14, 14)) > 140, "check mark sits on the right in right-to-left");
                        Eq(true, MaxRed(b, new Rectangle(r1.Right - 18, r1.Y + 4, 14, 14)) < 40, "no check mark on other outputs in right-to-left");
                    }
                    using (var b = f.Preview(true, IslandPage.Media, IslandMenu.None, ready, info, windows, 1f, .3f, .9f, false)) Eq(true, b.Width == 300, "right to left draws");
                    using (var b = f.Preview(true, IslandPage.Media, IslandMenu.None, ready, seekInfo, windows, 1f, .3f, .9f, false)) Eq(true, b.Width == 300, "right to left draws");
                    using (var b = f.Preview(false, IslandPage.Media, IslandMenu.None, ready, info, windows, 1f, 0, 0, false)) Eq(true, b.Width == 120, "compact bar right to left draws");
                    f.SetHub(new[] { new HubRow { Handle = new IntPtr(1), Title = "Discord" }, new HubRow { Handle = new IntPtr(2), Title = new string('H', 160), IsTab = true } });
                    using (var b = f.Preview(true, IslandPage.Hub, IslandMenu.None, ready, info, windows, 1f, 0, 0, false)) Eq(300, b.Width, "hub page right to left draws");
                    Lang.Use("en");
                    using (var b = f.Preview(true, IslandPage.Hub, IslandMenu.None, ready, info, windows, 1f, 0, 0, false)) Eq(300, b.Width, "hub page draws");
                    f.SetHub(new HubRow[0]);
                    using (var b = f.Preview(true, IslandPage.Hub, IslandMenu.None, ready, info, windows, 1f, 0, 0, false)) Eq(300, b.Width, "empty hub page draws");

                    // Drawing again and again must not leave anything behind
                    GC.Collect(); GC.WaitForPendingFinalizers();
                    using (var me = System.Diagnostics.Process.GetCurrentProcess())
                    {
                        int start = GetGuiResources(me.Handle, 0);
                        for (int i = 0; i < 150; i++)
                        {
                            info.Title = "Song " + i;
                            using (var b = f.Preview(i % 2 == 0, i % 3 == 0 ? IslandPage.Discord : IslandPage.Media, IslandMenu.None, ready, info, windows, 1.25f, .4f, .6f, false)) { }
                        }
                        GC.Collect(); GC.WaitForPendingFinalizers();
                        Eq(true, GetGuiResources(me.Handle, 0) - start <= 5, "150 pictures of the island leave no graphics objects behind");
                    }
                }
            }
            finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
        }

        static int MaxRed(Bitmap b, Rectangle r)
        {
            int best = 0;
            for (int y = r.Top; y < r.Bottom; y++)
                for (int x = r.Left; x < r.Right; x++)
                    best = Math.Max(best, b.GetPixel(x, y).R);
            return best;
        }

        sealed class FakeAudioSource : IAudioOutputSource
        {
            public List<AudioDevice> Items = new List<AudioDevice>();
            public string Current = "";
            public int ListCalls, SetCalls, LastThread;
            public bool FailSet, IgnoreSet, ThrowOnList, ThrowOnSet;

            public AudioDevice[] List()
            {
                ListCalls++;
                LastThread = Thread.CurrentThread.ManagedThreadId;
                if (ThrowOnList) throw new InvalidOperationException("boom");
                return Items.Select(d => new AudioDevice { Id = d.Id, Name = d.Name, Default = d.Id == Current }).ToArray();
            }

            public string DefaultId() { return Current; }

            public bool SetDefault(string id)
            {
                SetCalls++;
                LastThread = Thread.CurrentThread.ManagedThreadId;
                if (ThrowOnSet) throw new InvalidOperationException("boom");
                if (FailSet) return false;
                if (!IgnoreSet) Current = id;
                return true;
            }
        }

        static void AudioOutputChoice()
        {
            const string secret = "ZzSecretHeadphonesName";
            Eq(Lang.T("island.output.unnamed"), AudioOutputs.DisplayName(""), "empty device name gets a fallback");
            Eq(Lang.T("island.output.unnamed"), AudioOutputs.DisplayName("   "), "blank device name gets a fallback");
            Eq(Lang.T("island.output.unnamed"), AudioOutputs.DisplayName(null), "null device name gets a fallback");
            Eq("Speakers", AudioOutputs.DisplayName("  Speakers  "), "device name is trimmed");

            var src = new FakeAudioSource
            {
                Current = "d1",
                Items = new List<AudioDevice>
                {
                    new AudioDevice { Id = "d1", Name = secret },
                    new AudioDevice { Id = "d2", Name = "Speakers (Desk)" },
                    new AudioDevice { Id = "d3", Name = "" },
                }
            };
            int caller = Thread.CurrentThread.ManagedThreadId;
            bool posted = false;
            var ao = new AudioOutputs(a => { posted = true; a(); }, src);
            Eq(0, src.ListCalls, "creating AudioOutputs does not read devices");
            Eq(0, src.SetCalls, "and never switches on its own");

            bool refreshed = false;
            ao.Changed += delegate { refreshed = true; };
            ao.Refresh();
            Eq(true, Until(() => refreshed, 4000), "Refresh posts devices back");
            Eq(true, posted && src.LastThread != caller, "COM work ran on a worker thread and posted back");
            Eq(3, ao.Devices.Length, "all three fake devices listed");
            Eq("d1", ao.Devices.Single(d => d.Default).Id, "default device is marked");
            Eq(0, src.SetCalls, "refresh never switches the output");

            // switching to another device succeeds only when DefaultId really changed
            bool? pickResult = null;
            ao.Pick("d2", ok => pickResult = ok);
            Eq(true, Until(() => pickResult.HasValue, 4000), "Pick finishes");
            Eq(true, pickResult.Value && !ao.Failed, "switch succeeded");
            Eq("d2", src.Current, "default changed to d2");
            Eq("d2", ao.Devices.Single(d => d.Default).Id, "device list reflects the new default");

            // clicking the already-default device succeeds without calling SetDefault
            int setsBefore = src.SetCalls;
            pickResult = null;
            ao.Pick("d2", ok => pickResult = ok);
            Eq(true, Until(() => pickResult.HasValue, 4000), "Pick on current device finishes");
            Eq(true, pickResult.Value && !ao.Failed && src.SetCalls == setsBefore, "already default: no SetDefault call");

            // SetDefault reports S_OK, but Windows did not actually switch -> failure
            src.IgnoreSet = true;
            pickResult = null;
            ao.Pick("d3", ok => pickResult = ok);
            Eq(true, Until(() => pickResult.HasValue, 4000), "silent failure finishes");
            Eq(true, !pickResult.Value && ao.Failed && src.Current == "d2", "unchanged default counts as failure");
            src.IgnoreSet = false;

            // SetDefault returns error HRESULT -> failure
            src.FailSet = true;
            pickResult = null;
            ao.Pick("d3", ok => pickResult = ok);
            Eq(true, Until(() => pickResult.HasValue, 4000), "error HRESULT finishes");
            Eq(true, !pickResult.Value && ao.Failed, "failed SetDefault counts as failure");
            src.FailSet = false;

            // empty id fails without calling SetDefault
            setsBefore = src.SetCalls;
            pickResult = null;
            ao.Pick("", ok => pickResult = ok);
            Eq(true, pickResult.HasValue && !pickResult.Value && ao.Failed && src.SetCalls == setsBefore, "empty id never calls SetDefault");

            // exceptions in the source never escape to the caller
            src.ThrowOnSet = true;
            pickResult = null;
            ao.Pick("d3", ok => pickResult = ok);
            Eq(true, Until(() => pickResult.HasValue, 4000) && !pickResult.Value && ao.Failed, "exception during switch is caught");
            src.ThrowOnSet = false;

            src.ThrowOnList = true;
            refreshed = false;
            ao.Refresh();
            Eq(true, Until(() => refreshed, 4000) && ao.Devices.Length == 0, "exception during list is caught");
            src.ThrowOnList = false;

            string log = File.Exists(Log.FilePath) ? File.ReadAllText(Log.FilePath) : "";
            Eq(false, log.Contains(secret), "device names never go to the log");
        }

        sealed class FakeHubSource : IHubSource
        {
            public List<TopWindow> OpenWindows = new List<TopWindow>();
            public Dictionary<IntPtr, List<HubTab>> Tabs = new Dictionary<IntPtr, List<HubTab>>();
            public HashSet<IntPtr> Alive = new HashSet<IntPtr>();
            public HashSet<IntPtr> ThrowOnTabs = new HashSet<IntPtr>();
            public readonly List<IntPtr> TabReads = new List<IntPtr>();
            public readonly List<string> Actions = new List<string>();
            public int WindowCalls, AllowCalls, LastReadThread, AllowThread, SelectThread;
            public bool SelectSucceeds = true;
            public object LastSelectedElement;
            public IntPtr LastRaised;
            public ManualResetEventSlim TabEntered, TabGate;

            public List<TopWindow> Windows()
            {
                Interlocked.Increment(ref WindowCalls);
                LastReadThread = Thread.CurrentThread.ManagedThreadId;
                return new List<TopWindow>(OpenWindows);
            }

            public List<HubTab> TabsOf(TopWindow window, Func<bool> stop)
            {
                lock (TabReads) TabReads.Add(window.Handle);
                if (TabEntered != null) TabEntered.Set();
                if (TabGate != null) TabGate.Wait(4000);
                if (ThrowOnTabs.Contains(window.Handle)) throw new InvalidOperationException("hung");
                List<HubTab> list;
                return Tabs.TryGetValue(window.Handle, out list) ? new List<HubTab>(list) : new List<HubTab>();
            }

            public bool WindowExists(IntPtr handle) { return Alive.Contains(handle); }

            public void AllowForeground()
            {
                Interlocked.Increment(ref AllowCalls);
                AllowThread = Thread.CurrentThread.ManagedThreadId;
                lock (Actions) Actions.Add("allow");
            }

            public bool SelectTab(HubRow row)
            {
                SelectThread = Thread.CurrentThread.ManagedThreadId;
                LastSelectedElement = row.Element;
                lock (Actions) Actions.Add("select");
                return SelectSucceeds;
            }

            public void RaiseWindow(IntPtr handle)
            {
                LastRaised = handle;
                lock (Actions) Actions.Add("raise:" + handle.ToInt64());
            }
        }

        static void HubList()
        {
            // memory usage suffix stripping across languages and edge cases
            Eq("GitHub", Hub.CleanTitle("GitHub - Memory usage - 16.6 MB"), "English memory suffix cut");
            Eq("Docs", Hub.CleanTitle("Docs - Bellek kullanımı - 142,3 MB"), "Turkish memory suffix with comma decimal cut");
            Eq("News", Hub.CleanTitle("News - メモリ使用量 - 512 KB"), "Japanese KB memory suffix cut");
            Eq("App", Hub.CleanTitle("App - Использование памяти - 1,2 GB"), "Russian GB memory suffix cut");
            Eq("Issue #1 - Repo - GitHub", Hub.CleanTitle("Issue #1 - Repo - GitHub - Memory usage - 48 MB"), "earlier dashes in tab title are kept");
            Eq("Release - 2026 - 16.6 MB", Hub.CleanTitle("Release - 2026 - 16.6 MB"), "digits in middle segment are not treated as memory usage");
            Eq("Download - 16.6 MB", Hub.CleanTitle("Download - 16.6 MB"), "single dash segment is not cut");
            Eq("Plain title", Hub.CleanTitle("Plain title"), "plain title stays unchanged");
            Eq("", Hub.CleanTitle(null), "null title becomes empty");

            // fake windows and tabs: order, web app stays, 0 tabs falls back, own process and shell desktop left out
            const int ownPid = 9999;
            const string secretTitle = "ZzSecretHubWindowTitle", secretTab = "ZzSecretHubTabTitle";
            var tabEl1 = new object();
            var src = new FakeHubSource
            {
                OpenWindows = new List<TopWindow>
                {
                    new TopWindow { Handle = new IntPtr(1), Pid = ownPid, Title = "Better Notifications", Program = "betternotifications" },
                    new TopWindow { Handle = new IntPtr(2), Pid = 200, Title = "Program Manager", Program = "explorer", ClassName = "Progman" },
                    new TopWindow { Handle = new IntPtr(3), Pid = 300, Title = "Discord", Program = "discord", Path = @"C:\apps\discord.exe" },
                    new TopWindow { Handle = new IntPtr(4), Pid = 400, Title = "Chrome window", Program = "chrome", Path = @"C:\apps\chrome.exe" },
                    new TopWindow { Handle = new IntPtr(5), Pid = 400, Title = "Music Web App", Program = "chrome", Path = @"C:\apps\chrome.exe", AppId = "Chrome._crx_music" },
                    new TopWindow { Handle = new IntPtr(6), Pid = 500, Title = "Minimized Edge", Program = "msedge", Path = @"C:\apps\msedge.exe" },
                    new TopWindow { Handle = new IntPtr(7), Pid = 600, Title = "Broken Firefox", Program = "firefox", Path = @"C:\apps\firefox.exe" },
                    new TopWindow { Handle = new IntPtr(8), Pid = 700, Title = secretTitle, Program = "claude", Path = @"C:\apps\claude.exe" },
                    new TopWindow { Handle = new IntPtr(9), Pid = 800, Title = "Brave window", Program = "brave", Path = @"C:\apps\brave.exe" },
                }
            };
            src.Tabs[new IntPtr(4)] = new List<HubTab>
            {
                new HubTab { Title = secretTab + " - Memory usage - 16.6 MB", Element = tabEl1 },
                new HubTab { Title = "Docs - Bellek kullanımı - 8,4 MB", Element = new object() },
            };
            src.Tabs[new IntPtr(6)] = new List<HubTab>();       // 0 tabs: falls back to window row
            src.ThrowOnTabs.Add(new IntPtr(7));                 // unreadable tabs: falls back to window row
            src.Tabs[new IntPtr(9)] = new List<HubTab> { new HubTab { Title = "Search", Element = new object() } };
            foreach (var h in new[] { 3, 4, 5, 6, 7, 8, 9 }) src.Alive.Add(new IntPtr(h));

            int caller = Thread.CurrentThread.ManagedThreadId;
            var hub = new Hub(a => a(), src, ownPid, 1500);
            Eq(0, src.WindowCalls, "creating Hub does not read windows");
            Eq(0, src.Actions.Count, "nothing is raised or selected without a click");

            hub.Refresh();
            Eq(true, Until(() => !hub.Busy && hub.Rows.Length == 8, 4000), "windows and tabs finish loading");
            Eq(true, src.LastReadThread != caller, "reading ran on a worker thread");
            Eq(string.Join("|", new[] { "Discord", "Music Web App", "Minimized Edge", "Broken Firefox", secretTitle, secretTab, "Docs", "Search" }),
                string.Join("|", hub.Rows.Select(r => r.Title)), "windows front to back, then browser tabs; web app and 0-tab/failed browsers stay windows");
            Eq("False False False False False True True True", string.Join(" ", hub.Rows.Select(r => r.IsTab.ToString())), "tabs are marked as tabs and placed below windows");
            Eq(@"C:\apps\chrome.exe", hub.Rows[5].Path, "tab keeps its browser icon path");
            Eq(new IntPtr(4), hub.Rows[5].Handle, "tab keeps its browser window handle");
            lock (src.TabReads)
            {
                Eq(false, src.TabReads.Contains(new IntPtr(5)), "web app tabs are never read");
                Eq(false, src.TabReads.Contains(new IntPtr(3)) || src.TabReads.Contains(new IntPtr(8)), "non-browser tabs are never read");
            }
            Eq(0, src.Actions.Count, "loading never raises or selects anything");

            // windows show at once while tabs load, and no second reading starts while one runs
            src.TabEntered = new ManualResetEventSlim(false);
            src.TabGate = new ManualResetEventSlim(false);
            int callsBefore = src.WindowCalls;
            hub.Clear();
            Eq(0, hub.Rows.Length, "Clear drops stored rows");
            hub.Refresh();
            Eq(true, src.TabEntered.Wait(4000), "worker entered browser tab reading");
            Eq(true, Until(() => hub.Rows.Length == 7, 4000), "windows appear at once before tabs finish");
            hub.Refresh();
            Eq(callsBefore + 1, src.WindowCalls, "no second reading starts while one runs");

            // stale result is dropped when cleared before the worker finishes
            hub.Clear();
            Eq(0, hub.Rows.Length, "cleared while reading is in flight");
            src.TabGate.Set();
            Eq(true, Until(() => !hub.Busy, 4000), "worker finished after clear");
            Eq(0, hub.Rows.Length, "stale result from cleared reading was dropped");

            Eq("True True True False False", string.Join(" ", new[] { "Tab", "EdgeTab", "TabViewGx", "", null }.Select(c => Hub.IsTabClass(c).ToString())), "tab classes of Chrome, Edge and Opera GX");

            // a browser that hangs does not keep the list empty: after a while a new reading takes over
            var stuck = src.TabGate = new ManualResetEventSlim(false);
            src.TabEntered = new ManualResetEventSlim(false);
            hub.GiveUpMs = 50;
            hub.Refresh();
            Eq(true, src.TabEntered.Wait(4000), "a reading is stuck in a browser");
            Thread.Sleep(80);
            src.TabGate = null;
            hub.Clear();
            hub.Refresh();
            Eq(true, Until(() => !hub.Busy && hub.Rows.Length == 8, 4000), "the next reading does not wait for the stuck one");
            stuck.Set();
            Thread.Sleep(100);
            Eq(8, hub.Rows.Length, "the stuck reading changes nothing when it comes back");
            hub.GiveUpMs = 3000;

            // clicking an existing window raises it and reports success
            src.TabEntered = src.TabGate = null;
            hub.Refresh();
            Eq(true, Until(() => !hub.Busy && hub.Rows.Length == 8, 4000), "reloaded for clicks");
            bool? clickOk = null;
            hub.Activate(hub.Rows[0], ok => clickOk = ok);
            Eq(true, clickOk.HasValue && clickOk.Value, "existing window click succeeds");
            Eq("raise:3", string.Join(" ", src.Actions), "window click raises that window without touching tabs");

            // clicking a vanished window stays open and reloads
            src.Actions.Clear();
            src.Alive.Remove(new IntPtr(3));
            src.OpenWindows.RemoveAll(w => w.Handle == new IntPtr(3));
            callsBefore = src.WindowCalls;
            clickOk = null;
            hub.Activate(hub.Rows[0], ok => clickOk = ok);
            Eq(true, clickOk.HasValue && !clickOk.Value, "vanished window click reports false");
            Eq(0, src.Actions.Count, "vanished window is not raised");
            Eq(true, Until(() => !hub.Busy && src.WindowCalls > callsBefore && hub.Rows.All(r => r.Handle != new IntPtr(3)), 4000), "vanished window reloads the list");

            // clicking an existing tab passes foreground right during click, then on worker selects element first and raises window second
            src.Actions.Clear();
            var tabRow = hub.Rows.First(r => r.IsTab && r.Handle == new IntPtr(4));
            clickOk = null;
            hub.Activate(tabRow, ok => clickOk = ok);
            Eq(true, Until(() => clickOk.HasValue, 4000), "tab click finishes");
            Eq(true, clickOk.Value, "tab click succeeds");
            Eq(caller, src.AllowThread, "foreground right passed during the click on the caller thread");
            Eq(true, src.SelectThread != caller, "tab Select() runs on a worker thread");
            Eq(true, ReferenceEquals(tabEl1, src.LastSelectedElement), "Select() called on that very element");
            Eq("allow select raise:4", string.Join(" ", src.Actions), "AllowForeground during click, then Select() first, then raise window");

            // clicking a vanished tab does not raise the window and reloads
            src.Actions.Clear();
            src.SelectSucceeds = false;
            callsBefore = src.WindowCalls;
            clickOk = null;
            hub.Activate(tabRow, ok => clickOk = ok);
            Eq(true, Until(() => clickOk.HasValue, 4000), "vanished tab click finishes");
            Eq(false, clickOk.Value, "vanished tab reports false");
            Eq("allow select", string.Join(" ", src.Actions), "vanished tab does not raise the window");
            Eq(true, Until(() => !hub.Busy && src.WindowCalls > callsBefore, 4000), "vanished tab reloads the list");

            // clicking a tab whose browser window vanished does not select or raise and reloads
            src.Actions.Clear();
            src.SelectSucceeds = true;
            src.Alive.Remove(new IntPtr(4));
            callsBefore = src.WindowCalls;
            clickOk = null;
            hub.Activate(tabRow, ok => clickOk = ok);
            Eq(true, Until(() => clickOk.HasValue, 4000), "vanished browser window click finishes");
            Eq(false, clickOk.Value, "vanished browser window reports false");
            Eq("allow", string.Join(" ", src.Actions), "vanished browser window neither selects nor raises");
            Eq(true, Until(() => !hub.Busy && src.WindowCalls > callsBefore, 4000), "vanished browser window reloads the list");

            string log = File.Exists(Log.FilePath) ? File.ReadAllText(Log.FilePath) : "";
            Eq(false, log.Contains(secretTitle) || log.Contains(secretTab), "hub window and tab titles never go to the log");
        }

        // ------------------------------------------------------------------ the connection to Discord, against a fake Discord

        static void DiscordWithFakeApp()
        {
            const string id = "123456789012345678";
            string dir = Path.Combine(Path.GetTempPath(), "bn-test-" + Guid.NewGuid().ToString("N")), vault = Path.Combine(dir, "d.dat");
            var server = new FakeDiscord(null);
            string prefix = server.Prefix;
            FakeDiscord second = null;
            try
            {
                new DiscordVault { ClientId = id, Access = "tok-access", Refresh = "tok-refresh", Expires = DateTime.UtcNow.AddDays(3) }.Save(vault);
                bool muted = true;
                server.Answer = (cmd, args) =>
                {
                    switch (cmd)
                    {
                        case "AUTHENTICATE": return Json.Str(args, "access_token") == "tok-access" ? (object)Dict("user", Dict("id", "1")) : new Err { Code = 4004, Message = "bad token" };
                        case "GET_VOICE_SETTINGS": return Dict("mute", muted, "deaf", false);
                        case "GET_SELECTED_VOICE_CHANNEL": return Dict("id", "5", "name", "General");
                        case "SET_VOICE_SETTINGS": if (args != null && Json.At(args, "mute") != null) muted = Json.Flag(args, false, "mute"); return Dict("mute", muted, "deaf", Json.Flag(args, false, "deaf"));
                        case "GET_SOUNDBOARD_SOUNDS": return new object[] { Dict("guild_id", "0", "sound_id", "9", "name", "Quack", "emoji_name", "\U0001F986") };
                        default: return null;
                    }
                };
                using (var link = new DiscordLink(a => a(), vault, prefix))
                {
                    Eq(DiscordStatus.Off, link.State.Status, "starts off");
                    link.Configure(true, id);
                    Eq(true, Until(() => link.State.Status == DiscordStatus.Ready && link.State.InVoice, 8000), "signs in with the stored token and is ready");
                    Eq(id, server.ClientId, "the handshake names the user's own application");
                    var st = link.State;
                    Eq("True False General", st.Muted + " " + st.Deafened + " " + st.Channel, "the real state is read when connecting");
                    Eq(true, server.Saw("SUBSCRIBE:VOICE_SETTINGS_UPDATE") && server.Saw("SUBSCRIBE:VOICE_CHANNEL_SELECT") && server.Saw("SUBSCRIBE:SCREENSHARE_STATE_UPDATE"), "it listens for changes instead of asking again and again");
                    Eq(false, server.Saw("AUTHORIZE"), "it never asks Discord for permission by itself");

                    link.SetMuted(false);
                    Eq(true, Until(() => !link.State.Muted && server.Saw("SET_VOICE_SETTINGS"), 4000), "unmuting goes through, and the state is what Discord answered");
                    Eq(false, Json.Flag(server.ArgsOf("SET_VOICE_SETTINGS"), true, "mute"), "the command carries the new value");
                    server.Push("VOICE_SETTINGS_UPDATE", Dict("mute", false, "deaf", true));
                    Eq(true, Until(() => link.State.Deafened, 4000), "a change made in Discord shows up");
                    server.Push("VOICE_CHANNEL_SELECT", Dict("channel_id", null, "guild_id", null));
                    Eq(true, Until(() => !link.State.InVoice, 4000), "leaving the voice channel shows up");
                    server.Push("VOICE_CHANNEL_SELECT", Dict("channel_id", "5", "guild_id", "6"));
                    Eq(true, Until(() => link.State.InVoice && link.State.Channel == "General", 4000), "joining one shows up, with its name");

                    link.LoadSounds();
                    Eq(true, Until(() => link.State.Sounds.Length == 1, 4000), "soundboard is read");
                    Eq("0:9 \U0001F986 Quack", link.State.Sounds[0].Key + " " + link.State.Sounds[0].Name, "sound id and name");
                    link.Play(link.State.Sounds[0]);
                    Eq(true, Until(() => server.Saw("PLAY_SOUNDBOARD_SOUND"), 4000), "a sound is played");
                    Eq("0 9", Json.Str(server.ArgsOf("PLAY_SOUNDBOARD_SOUND"), "guild_id") + " " + Json.Str(server.ArgsOf("PLAY_SOUNDBOARD_SOUND"), "sound_id"), "with its guild and id");

                    Eq(true, link.State.ShareKnown, "Discord accepted the request to tell us about sharing");
                    link.StartShare(4321);
                    Eq(true, Until(() => server.Saw("TOGGLE_SCREENSHARE"), 4000), "sharing a window is asked for");
                    Eq("4321", Json.Str(server.ArgsOf("TOGGLE_SCREENSHARE"), "pid"), "by program, so Discord does not show its own picker");
                    Eq(false, link.State.Streaming, "the island does not claim a stream that Discord has not confirmed");
                    server.Push("SCREENSHARE_STATE_UPDATE", Dict("active", true, "pid", 4321, "application", Dict("name", "Game")));
                    Eq(true, Until(() => link.State.Streaming, 4000), "a stream that started shows up");
                    Eq("4321 Game", link.State.StreamPid + " " + link.State.StreamName, "with what is shared");
                    Eq(true, link.StopShare(), "a share we know can be stopped");
                    Eq(true, Until(() => { lock (server.Commands) return server.Commands.Count(c => c == "TOGGLE_SCREENSHARE") == 2; }, 4000), "by sending its program again");
                    server.Push("SCREENSHARE_STATE_UPDATE", Dict("active", false, "pid", null, "application", null));
                    Eq(true, Until(() => !link.State.Streaming && link.State.StreamPid == 0, 4000), "and one that ended");
                    Eq(false, link.StopShare(), "with nothing shared there is nothing to stop, and nothing is sent");
                    link.StartShare(0);
                    Thread.Sleep(200);
                    lock (server.Commands) Eq(2, server.Commands.Count(c => c == "TOGGLE_SCREENSHARE"), "never asks for a share without a program: Discord would open its own picker");
                    link.StartShare(88);
                    server.Push("SCREENSHARE_STATE_UPDATE", Dict("active", true, "pid", null, "application", null));
                    Eq(true, Until(() => link.State.Streaming && link.State.StreamPid == 88, 4000), "no program named by Discord: the one we started");
                    server.Push("SCREENSHARE_STATE_UPDATE", Dict("active", false));
                    Eq(true, Until(() => !link.State.Streaming, 4000), "ended again");

                    server.Ping();
                    Eq(true, Until(() => server.PongSeen, 4000), "pings are answered");

                    // Discord restarts
                    server.Drop();
                    Eq(true, Until(() => link.State.Status != DiscordStatus.Ready, 4000), "Discord went away");
                    Eq(false, link.State.InVoice || link.State.Muted, "nothing from before is shown any more");
                    second = new FakeDiscord(prefix) { Answer = server.Answer };
                    Eq(true, Until(() => link.State.Status == DiscordStatus.Ready, 15000), "it reconnects by itself, quietly");
                    Eq(false, second.Saw("AUTHORIZE"), "without asking for permission again");
                }
                Eq(true, Until(() => second.ClientGone, 4000), "closing the link closes the pipe");
            }
            finally { server.Dispose(); if (second != null) second.Dispose(); try { Directory.Delete(dir, true); } catch (Exception) { } }
        }

        static void DiscordWithoutToken()
        {
            const string id = "223456789012345678";
            string dir = Path.Combine(Path.GetTempPath(), "bn-test-" + Guid.NewGuid().ToString("N")), vault = Path.Combine(dir, "d.dat");
            using (var server = new FakeDiscord(null))
            try
            {
                server.Answer = (cmd, args) => cmd == "AUTHORIZE" ? new Err { Code = 4000, Message = "invalid scope" } : null;
                using (var link = new DiscordLink(a => a(), vault, server.Prefix))
                {
                    link.Configure(true, id);
                    Eq(true, Until(() => link.State.Status == DiscordStatus.SignIn, 6000), "no token: waits for the user");
                    Thread.Sleep(300);
                    Eq(false, server.Saw("AUTHORIZE"), "and does not pop up a request in Discord by itself");
                    link.SignIn();
                    Eq(true, Until(() => link.State.Status == DiscordStatus.Denied, 6000), "Connect asks, and a refusal is shown");
                    lock (server.Commands)
                    {
                        var asks = Enumerable.Range(0, server.Commands.Count).Where(i => server.Commands[i] == "AUTHORIZE").ToList();
                        Eq(2, asks.Count, "it asks for all scopes first and then for the owner scope alone");
                        var a = server.Args[asks[0]]; var b = server.Args[asks[1]];
                        Eq(true, Json.List(a, "scopes").Select(x => Convert.ToString(x)).Contains("rpc.screenshare.read") && Json.List(a, "scopes").Select(x => Convert.ToString(x)).Contains("rpc.voice.write"), "first request: everything the island uses, including what sharing needs");
                        Eq("rpc", string.Join(",", Json.List(b, "scopes").Select(x => Convert.ToString(x))), "second request: the owner scope alone");
                        Eq("S256 " + id, Json.Str(a, "code_challenge_method") + " " + Json.Str(a, "client_id"), "PKCE, and the user's own application");
                        Eq(43, (Json.Str(a, "code_challenge") ?? "").Length, "a code challenge is sent, no secret needed");
                        Eq(true, Json.Str(a, "code_challenge") != Json.Str(b, "code_challenge"), "each request has its own challenge");
                        Eq(null, Json.Str(a, "client_secret"), "no secret goes to Discord's app");
                    }
                }
            }
            finally { try { Directory.Delete(dir, true); } catch (Exception) { } }

            using (var server = new FakeDiscord(null) { Refuse = true })
            using (var link = new DiscordLink(a => a(), Path.Combine(dir, "x.dat"), server.Prefix))
            {
                link.Configure(true, id);
                Eq(true, Until(() => link.State.Status == DiscordStatus.Denied, 6000), "Discord refuses the application: shown, and no retry storm");
                Eq(id, server.ClientId, "refused after the handshake");
            }
        }

        // ------------------------------------------------------------------ the picture of the song

        static void CoverTracking()
        {
            var c = new CoverTracker();
            Eq(CoverTracker.Outcome.Replaced, c.Apply(c.Begin(), "A", "picA"), "first song, first picture");

            // The title changes first, the picture comes later
            int t = c.Begin();
            Eq(CoverTracker.Outcome.Same, c.Apply(t, "B", "picA"), "new title, still the old picture: nothing is replaced yet");
            Eq(true, c.WantRetry, "but the picture is read again soon");
            Eq(700, c.RetryDelay, "after 0.7 s");
            c.Retried();
            Eq(CoverTracker.Outcome.Replaced, c.Apply(c.Begin(), "B", "picB"), "the new picture arrives and replaces it");
            Eq(false, c.WantRetry, "and then it is left alone");
            Eq("B picB", c.Key + " " + c.Hash, "state after it");

            // The same album: the same picture is right, and the rereading stops by itself
            Eq(CoverTracker.Outcome.Same, c.Apply(c.Begin(), "C", "picB"), "next song of the same album");
            Eq(true, c.WantRetry, "is checked");
            c.Retried(); Eq(CoverTracker.Outcome.Same, c.Apply(c.Begin(), "C", "picB"), "still the same");
            Eq(true, c.WantRetry, "once more");
            Eq(2500, c.RetryDelay, "after 2.5 s");
            c.Retried(); Eq(CoverTracker.Outcome.Same, c.Apply(c.Begin(), "C", "picB"), "same again");
            Eq(false, c.WantRetry, "then it stops: twice at most");

            // No picture: the placeholder, never the old cover
            Eq(CoverTracker.Outcome.Replaced, c.Apply(c.Begin(), "D", null), "a song without a picture");
            Eq(null, c.Hash, "shows the placeholder");
            Eq(true, c.WantRetry, "but may still get one");
            c.Retried();
            Eq(CoverTracker.Outcome.Replaced, c.Apply(c.Begin(), "D", "picD"), "a picture that comes late");
            Eq("picD", c.Hash, "is taken");
            Eq(CoverTracker.Outcome.Replaced, c.Apply(c.Begin(), "D", null), "a picture that goes away is dropped, not kept");
            Eq(null, c.Hash, "placeholder again");

            // A slow reading for an older song must not overwrite a newer one
            int slow = c.Begin();
            int fast = c.Begin();
            Eq(CoverTracker.Outcome.Replaced, c.Apply(fast, "F", "picF"), "the newest reading is used");
            Eq(CoverTracker.Outcome.Stale, c.Apply(slow, "E", "picE"), "an older one that comes later is ignored");
            Eq("F picF", c.Key + " " + c.Hash, "nothing was overwritten");

            // Two quick skips
            var q = new CoverTracker();
            q.Apply(q.Begin(), "1", "p1");
            int a = q.Begin(); int b = q.Begin();
            Eq(CoverTracker.Outcome.Replaced, q.Apply(b, "3", "p3"), "the third song is read first");
            Eq(CoverTracker.Outcome.Stale, q.Apply(a, "2", "p2"), "the second song's picture arrives late and is dropped");
            Eq("3 p3", q.Key + " " + q.Hash, "the third song keeps its own picture");
            q.Reset();
            Eq(CoverTracker.Outcome.Stale, q.Apply(b, "3", "p3"), "after a reset nothing old is accepted");
        }

        static void AppWindows()
        {
            var w = new List<TopWindow>
            {
                new TopWindow { Handle = new IntPtr(1), Program = "chrome", Title = "Mail" },
                new TopWindow { Handle = new IntPtr(2), Program = "opera", Title = "News" },
                new TopWindow { Handle = new IntPtr(3), Program = "chrome", Title = "Night Drive - Music" },
                new TopWindow { Handle = new IntPtr(4), Program = "chrome", Title = "Notes" },
            };
            Eq(new IntPtr(3), AppFocus.Choose(w, new[] { "chrome" }, "night drive", "Chrome"), "the window that shows the song, whatever its case");
            Eq(new IntPtr(1), AppFocus.Choose(w, new[] { "chrome" }, "Other song", "Chrome"), "no title match: the one that was in front last");
            Eq(new IntPtr(1), AppFocus.Choose(w, new[] { "chrome" }, "", "Chrome"), "no title at all: the same");
            Eq(IntPtr.Zero, AppFocus.Choose(w, new[] { "chrome" }, "Other song", "Chrome._crx_abc"), "a web app is never guessed from the browser's windows");
            Eq(new IntPtr(3), AppFocus.Choose(w, new[] { "chrome" }, "Night Drive", "Chrome._crx_abc"), "unless its own window shows the title");
            Eq(IntPtr.Zero, AppFocus.Choose(w, new[] { "firefox" }, "Mail", "308046B0AF4A39CB"), "another program's windows are never taken");
            Eq(new IntPtr(2), AppFocus.Choose(w, new[] { "opera" }, null, "OperaSoftware.OperaGXWebBrowser.1"), "one window of the program");
            Eq(IntPtr.Zero, AppFocus.Choose(new List<TopWindow>(), new[] { "opera" }, "x", "OperaSoftware.OperaGXWebBrowser.1"), "no window: nothing chosen, the app is started instead");
            Eq(true, AppFocus.Known("OperaSoftware.OperaGXWebBrowser.1") && AppFocus.Known("Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic") && !AppFocus.Known("SomeVendor.SomeApp") && !AppFocus.Known(""), "only apps that can be told for sure are opened");
            Eq(true, AppFocus.IsWebApp("Chrome._crx_abc") && !AppFocus.IsWebApp("Chrome"), "web apps are told from the browser");

            var mixed = new List<TopWindow>
            {
                new TopWindow { Handle = new IntPtr(10), Program = "chrome", Title = "Night Drive - YouTube", AppId = "Chrome._crx_music" },
                new TopWindow { Handle = new IntPtr(11), Program = "chrome", Title = "Night Drive - Tab", AppId = "Chrome" },
                new TopWindow { Handle = new IntPtr(12), Program = "chrome", Title = "Web Player", AppId = "Chrome._crx_other" },
            };
            Eq(new IntPtr(11), AppFocus.Choose(mixed, new[] { "chrome" }, "Night Drive", "Chrome"), "normal browser session skips _crx_ window even when it is in front and matches title");
            Eq(new IntPtr(11), AppFocus.Choose(mixed, new[] { "chrome" }, "Unmatched", "Chrome"), "normal browser session skips _crx_ window for frontmost fallback too");
            Eq(new IntPtr(12), AppFocus.Choose(mixed, new[] { "chrome" }, "Night Drive", "Chrome._crx_other"), "web app prefers exact AppId match over a browser tab whose title matches");
            Eq(new IntPtr(10), AppFocus.Choose(mixed, new[] { "chrome" }, "Other song", "chrome._crx_MUSIC"), "web app AppId match is case-insensitive and needs no title match");
            Eq(new IntPtr(11), AppFocus.Choose(mixed, new[] { "chrome" }, "Night Drive - Tab", "Chrome._crx_missing"), "web app falls back to title match when no window has its AppId");
            Eq(IntPtr.Zero, AppFocus.Choose(mixed, new[] { "chrome" }, "Missing", "Chrome._crx_missing"), "web app with neither AppId nor title match chooses nothing");
            Eq(IntPtr.Zero, AppFocus.Choose(new List<TopWindow> { new TopWindow { Handle = new IntPtr(10), Program = "chrome", Title = "App", AppId = "Chrome._crx_music" } }, new[] { "chrome" }, "App", "Chrome"), "normal browser session chooses nothing when only _crx_ windows exist");
        }

        static void ChannelMemory()
        {
            string dir = Path.Combine(Path.GetTempPath(), "bn-test-" + Guid.NewGuid().ToString("N")), path = Path.Combine(dir, "i.ini");
            try
            {
                string longName = new string('x', 300), rtl = "قناة الصوت | שרת";
                var m = new IslandMemory();
                foreach (var n in new[] { "Game night", "a|b|c", "100% fun \U0001F3AE", rtl, longName }) m.Channels.Add(new IslandMemory.ChannelRef { Guild = "10", Id = "id" + m.Channels.Count, Name = n });
                m.AddRecent(new IslandMemory.ChannelRef { Guild = "10", Id = "r1", Name = "Lounge" });
                m.Save(path);
                var b = IslandMemory.Load(path);
                Eq(string.Join("\n", m.Channels.Select(c => c.Id + c.Name)), string.Join("\n", b.Channels.Select(c => c.Id + c.Name)), "favourite channels survive with any name");
                Eq("Lounge", b.Recent.Single().Name, "recent channel survives");
                Eq(false, File.ReadAllText(path).Contains("a|b|c"), "a name cannot break the line");
                var r = new IslandMemory();
                for (int i = 0; i < 9; i++) r.AddRecent(new IslandMemory.ChannelRef { Id = "c" + i });
                r.AddRecent(new IslandMemory.ChannelRef { Id = "c7" });
                Eq("c7 c8 c6 c5 c4", string.Join(" ", r.Recent.Select(c => c.Id)), "five recent, newest first, no repeats");
                for (int i = 0; i < 15; i++) r.ToggleChannel(new IslandMemory.ChannelRef { Id = "f" + i });
                Eq(12, r.Channels.Count, "at most twelve favourites");
                Eq(false, r.ToggleChannel(new IslandMemory.ChannelRef { Id = "f14" }), "the star toggles off");
                Eq(true, r.ToggleChannel(new IslandMemory.ChannelRef { Id = "f14" }), "and on");
                File.WriteAllText(path, "Channels=bad|| 10|ok|%ZZ x\r\nRecent=");
                Eq("ok", IslandMemory.Load(path).Channels.Single(c => c.Id == "ok").Id, "a damaged line is read as far as it goes");
            }
            finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
        }

        static void DiscordChannelsWithFakeApp()
        {
            const string id = "323456789012345678", secretName = "ZzSecretServerName";
            string dir = Path.Combine(Path.GetTempPath(), "bn-test-" + Guid.NewGuid().ToString("N")), vault = Path.Combine(dir, "d.dat");
            using (var server = new FakeDiscord(null))
            try
            {
                new DiscordVault { ClientId = id, Access = "tok", Refresh = "r", Expires = DateTime.UtcNow.AddDays(3) }.Save(vault);
                string current = null, currentGuild = null;
                string longName = new string('n', 300);
                server.Answer = (cmd, args) =>
                {
                    switch (cmd)
                    {
                        case "GET_VOICE_SETTINGS": return Dict("mute", false, "deaf", false);
                        case "GET_SELECTED_VOICE_CHANNEL": return current == null ? null : Dict("id", current, "name", "Room " + current, "guild_id", currentGuild);
                        case "GET_GUILDS": return Dict("guilds", new object[] { Dict("id", "10", "name", secretName), Dict("id", "20", "name", "שרת") });
                        case "GET_CHANNELS":
                            return Dict("channels", new object[] { Dict("id", "101", "name", "General", "type", 2), Dict("id", "102", "name", "text", "type", 0), Dict("id", "103", "name", "Stage", "type", 13), Dict("id", "104", "name", longName, "type", 2), Dict("id", "105", "name", "Category", "type", 4) });
                        case "SELECT_VOICE_CHANNEL":
                        {
                            string ch = Json.Str(args, "channel_id");
                            if (ch == null) { current = null; server.Push("VOICE_CHANNEL_SELECT", Dict("channel_id", null, "guild_id", null)); return null; }
                            if (ch == "999") return new Err { Code = 5001, Message = "timed out" };
                            if (ch == "998") return new Err { Code = 4006, Message = "Not authenticated or invalid scope" };
                            if (ch == "997") return new Err { Code = 4006, Message = "Connect permission required to join channel" };
                            if (current != null && !Json.Flag(args, false, "force")) return new Err { Code = 5003, Message = "force required" };
                            current = ch; currentGuild = "10";
                            server.Push("VOICE_CHANNEL_SELECT", Dict("channel_id", ch, "guild_id", "10"));
                            return Dict("id", ch, "name", "Room " + ch, "guild_id", "10");
                        }
                        default: return null;
                    }
                };
                using (var link = new DiscordLink(a => a(), vault, server.Prefix))
                {
                    link.Configure(true, id);
                    Eq(true, Until(() => link.State.Status == DiscordStatus.Ready, 8000), "ready");
                    Thread.Sleep(200);
                    Eq(false, server.Saw("SELECT_VOICE_CHANNEL"), "nothing is ever joined by itself");
                    Eq(false, server.Saw("GET_GUILDS") || server.Saw("GET_CHANNELS"), "and nothing is listed before the list is opened");

                    link.LoadGuilds();
                    Eq(true, Until(() => link.State.Guilds.Length == 2, 4000), "servers are listed");
                    Eq(secretName + "|שרת", string.Join("|", link.State.Guilds.Select(g => g.Name)), "with their names, right-to-left too");
                    Eq(null, link.ChannelsOf("10"), "channels are not asked for until a server is opened");
                    Eq(false, server.Saw("GET_CHANNELS"), "not one request per server");
                    link.LoadChannels("10");
                    Eq(true, Until(() => link.ChannelsOf("10") != null, 4000), "a server's channels are listed");
                    Eq("101 103 104", string.Join(" ", link.ChannelsOf("10").Select(c => c.Id)), "voice and stage channels only");
                    Eq(300, link.ChannelsOf("10").Single(c => c.Id == "104").Name.Length, "a long name arrives whole");
                    Eq("10", Json.Str(server.ArgsOf("GET_CHANNELS"), "guild_id"), "asked for that server");

                    link.Join("101");
                    Eq(true, Until(() => link.State.InVoice && link.State.ChannelId == "101" && link.State.Joining == "", 4000), "joining: the state comes from what Discord says");
                    Eq("Room 101 10", link.State.Channel + " " + link.State.GuildId, "name and server of the channel we are in");
                    var args = server.ArgsOf("SELECT_VOICE_CHANNEL");
                    Eq("101 15", Json.Str(args, "channel_id") + " " + Json.Str(args, "timeout"), "with a timeout");
                    Eq(null, Json.Str(args, "force"), "without force when we were not in a channel");

                    link.Join("103");
                    Eq(true, Until(() => link.State.ChannelId == "103", 4000), "an explicit click moves us from one channel to another");
                    lock (server.Commands) { int last = server.Commands.LastIndexOf("SELECT_VOICE_CHANNEL"); Eq(true, Json.Flag(server.Args[last], false, "force"), "forced, as the docs require when we are somewhere else"); }

                    link.Join("999");
                    Eq(true, Until(() => link.State.Join == JoinResult.Timeout && link.State.Joining == "", 4000), "a timeout is shown");
                    Eq("103", link.State.ChannelId, "and we are where we were");
                    link.Join("998");
                    Eq(true, Until(() => link.State.Join == JoinResult.NeedScope, 4000), "a missing scope asks to press Connect again");
                    link.Join("997");
                    Eq(true, Until(() => link.State.Join == JoinResult.Failed, 4000), "any other failure is a short line");
                    link.Join("101");
                    Eq(true, Until(() => link.State.ChannelId == "101" && link.State.Join == JoinResult.None, 4000), "a join that works clears it");

                    link.Leave();
                    Eq(true, Until(() => !link.State.InVoice && link.State.ChannelId == "", 4000), "leaving");
                    current = "104"; currentGuild = "10";
                    server.Push("VOICE_CHANNEL_SELECT", Dict("channel_id", "104", "guild_id", "10"));
                    Eq(true, Until(() => link.State.ChannelId == "104", 4000), "a channel joined in Discord itself shows up");
                }
                string log = File.Exists(Log.FilePath) ? File.ReadAllText(Log.FilePath) : "";
                Eq(false, log.Contains(secretName) || log.Contains(longName), "server and channel names never go to the log");
            }
            finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
        }

        /// <summary>The buttons of the Discord page, against an app that answers the way Discord does (read from its own code).</summary>
        static void DiscordButtons()
        {
            const string id = "523456789012345678";
            string dir = Path.Combine(Path.GetTempPath(), "bn-test-" + Guid.NewGuid().ToString("N")), vault = Path.Combine(dir, "d.dat");
            using (var server = new FakeDiscord(null))
            try
            {
                new DiscordVault { ClientId = id, Access = "tok", Refresh = "r", Expires = DateTime.UtcNow.AddDays(3) }.Save(vault);
                bool mute = true, deaf = false, nitro = false, stuck = false, may = true, leaves = true;
                int game = 77;
                Func<object> voice = () => Dict("mute", mute || deaf, "deaf", deaf);
                server.Answer = (cmd, args) =>
                {
                    switch (cmd)
                    {
                        case "GET_VOICE_SETTINGS": return voice();
                        case "SET_VOICE_SETTINGS":
                            if (stuck) return voice();
                            var a = (Dictionary<string, object>)args;
                            if (a.ContainsKey("deaf")) deaf = Json.Flag(args, false, "deaf");
                            if (a.ContainsKey("mute") && Json.Flag(args, false, "mute") != (mute || deaf)) { mute = !deaf && !mute; if (!mute) deaf = false; }
                            return voice();
                        case "GET_SELECTED_VOICE_CHANNEL": return Dict("id", "101", "name", "Room", "guild_id", "10");
                        case "SELECT_VOICE_CHANNEL": return leaves ? null : (object)new Err { Code = 4006, Message = "no" };
                        case "PLAY_SOUNDBOARD_SOUND":
                            string g = Json.Str(args, "guild_id");
                            if (g != "0" && g != "10" && !nitro) return new Err { Code = 4018, Message = "Invalid Sound." };
                            return may ? null : (object)new Err { Code = 4006, Message = "Invalid Permissions." };
                        case "TOGGLE_SCREENSHARE":
                            if (Json.Int(args, 0, "pid") == game) server.Push("SCREENSHARE_STATE_UPDATE", Dict("active", true, "pid", game, "application", Dict("name", "Game")));
                            return null;
                        default: return null;
                    }
                };
                using (var link = new DiscordLink(a => a(), vault, server.Prefix) { NoticeMs = 1500, ShareWaitMs = 300 })
                {
                    link.Configure(true, id);
                    Eq(true, Until(() => link.State.Status == DiscordStatus.Ready && link.State.InVoice, 8000), "ready, in a channel");
                    link.SetDeafened(true);
                    Eq(true, Until(() => link.State.Deafened && link.State.Muted, 4000), "deafened");
                    link.SetMuted(false);
                    Eq(true, Until(() => !link.State.Deafened && !link.State.Muted, 4000), "the microphone button from deafened brings back both");
                    link.SetMuted(true);
                    Eq(true, Until(() => link.State.Muted && !link.State.Deafened, 4000), "and mutes again");
                    server.Push("VOICE_SETTINGS_UPDATE", Dict("deaf", false));
                    Thread.Sleep(150);
                    Eq(true, link.State.Muted, "news that does not mention the microphone does not change it");
                    stuck = true;
                    link.SetMuted(false);
                    Eq(true, Until(() => link.State.Notice == DiscordNotice.Refused, 4000), "a yes that changed nothing is said");
                    Eq(true, Until(() => link.State.Notice == DiscordNotice.None, 4000), "and the line goes away by itself");

                    var home = new DiscordSound { Guild = "10", Id = "1" }; var far = new DiscordSound { Guild = "20", Id = "2" }; var own = new DiscordSound { Guild = "0", Id = "3" };
                    Eq(true, link.State.CanPlay(home) && link.State.CanPlay(own) && !link.State.CanPlay(far), "this server's sounds and Discord's own work, another server's do not");
                    Eq(false, link.State.CanPlay(new DiscordSound { Guild = "10", Id = "9", Available = false }), "nor one the server has lost");
                    link.Play(far);
                    Eq(true, Until(() => link.State.Notice == DiscordNotice.SoundElsewhere, 4000), "a sound of another server without Nitro: the reason is said");
                    link.Play(home);
                    Eq(true, Until(() => link.State.Notice == DiscordNotice.None, 1000), "the next click takes the line away");
                    may = false; link.Play(own);
                    Eq(true, Until(() => link.State.Notice == DiscordNotice.SoundNoRight, 4000), "no right to play sounds here");
                    may = nitro = true; link.Play(far);
                    Eq(true, Until(() => link.State.CanPlay(far), 4000), "one that works shows that the account may play them anywhere");

                    link.StartShare(5);
                    Eq(true, Until(() => link.State.Notice == DiscordNotice.ShareRefused, 4000), "a program that Discord accepts and then drops: said, not silent");
                    Eq(false, link.StopShare(), "nothing is left to stop");
                    link.StartShare(game);
                    Eq(true, Until(() => link.State.Streaming && link.State.StreamPid == game, 4000), "a game is shared");
                    Thread.Sleep(500);
                    Eq(DiscordNotice.None, link.State.Notice, "without a complaint");

                    leaves = false; link.Leave();
                    Eq(true, Until(() => link.State.Notice == DiscordNotice.Refused, 4000), "leaving that fails is said");
                }
            }
            finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
        }

        static void HubOwnApps()
        {
            var frame = @"C:\Windows\System32\ApplicationFrameHost.exe";
            var made = Hub.BuildRows(new List<TopWindow>
            {
                new TopWindow { Handle = new IntPtr(1), Title = "Song", Path = @"C:\x\chrome.exe", AppId = "Chrome._crx_abc" },
                new TopWindow { Handle = new IntPtr(2), Title = "Page", Path = @"C:\x\chrome.exe", AppId = "Chrome" },
                new TopWindow { Handle = new IntPtr(3), Title = "Store app", Path = frame, AppId = "Some.App_x!App" },
                new TopWindow { Handle = new IntPtr(4), Title = "Store app without a name", Path = frame },
            }, null);
            Eq("True False True False", string.Join(" ", made.Select(x => x.OwnApp.ToString())), "a site installed as an app and a Store app have their own icon, the browser keeps its own");
            Eq(false, new HubRow { AppId = "Chrome._crx_abc", IsTab = true }.OwnApp, "a tab is the browser's");
        }

        static void DiscordChannelStates()
        {
            const string id = "423456789012345678";
            string dir = Path.Combine(Path.GetTempPath(), "bn-test-" + Guid.NewGuid().ToString("N")), vault = Path.Combine(dir, "d.dat");
            var server = new FakeDiscord(null);
            FakeDiscord second = null;
            try
            {
                new DiscordVault { ClientId = id, Access = "tok", Refresh = "r", Expires = DateTime.UtcNow.AddDays(3) }.Save(vault);
                string current = "101", currentGuild = "10";
                Action<object> holdGuilds = null, holdChannels = null;
                server.Answer = (cmd, args) =>
                {
                    switch (cmd)
                    {
                        case "GET_VOICE_SETTINGS": return Dict("mute", false, "deaf", false);
                        case "GET_SELECTED_VOICE_CHANNEL": return current == null ? null : Dict("id", current, "name", "Room " + current, "guild_id", currentGuild);
                        case "GET_GUILDS": return (Action<Action<object>>)(r => holdGuilds = r);
                        case "GET_CHANNELS": return (Action<Action<object>>)(r => holdChannels = r);
                        case "SELECT_VOICE_CHANNEL":
                        {
                            string ch = Json.Str(args, "channel_id");
                            if (ch == "999") return new Err { Code = 5001, Message = "timed out" };
                            if (ch == "998") return new Err { Code = 4006, Message = "Not authenticated or invalid scope" };
                            return new Err { Code = 4006, Message = "Connect permission required to join channel" };
                        }
                        default: return null;
                    }
                };
                using (var link = new DiscordLink(a => a(), vault, server.Prefix))
                using (var form = new IslandForm(new Settings { Island = IslandMode.Compact }, a => a(), Path.Combine(dir, "i.ini"), Path.Combine(dir, "d2.dat")))
                {
                    link.Configure(true, id);
                    Eq(true, Until(() => link.State.Status == DiscordStatus.Ready && link.State.ChannelId == "101", 8000), "ready in voice");

                    // 4. Failed join line clears on leave, voice change, opening channel list, collapse and reconnect
                    link.Join("999");
                    Eq(true, Until(() => link.State.Join == JoinResult.Timeout, 4000), "failed join recorded");
                    current = null;
                    server.Push("VOICE_CHANNEL_SELECT", Dict("channel_id", null, "guild_id", null));
                    Eq(true, Until(() => !link.State.InVoice && link.State.Join == JoinResult.None, 4000), "leaving voice clears failed join line");

                    link.Join("998");
                    Eq(true, Until(() => link.State.Join == JoinResult.NeedScope, 4000), "missing scope recorded");
                    current = "104"; currentGuild = "10";
                    server.Push("VOICE_CHANNEL_SELECT", Dict("channel_id", "104", "guild_id", "10"));
                    Eq(true, Until(() => link.State.ChannelId == "104" && link.State.Join == JoinResult.None, 4000), "joining in Discord clears failed join line");

                    link.Join("997");
                    Eq(true, Until(() => link.State.Join == JoinResult.Failed, 4000), "join failure recorded");
                    using (var b = form.Preview(true, IslandPage.Discord, IslandMenu.None, link.State, null, null, 1f, 0, 0, false))
                        Eq(Lang.T("island.d.joinfail"), form.DiscordLine(), "island shows failed join line before collapse");
                    form.Collapse();
                    Eq(Lang.T("island.d.voice", "Room 104"), form.DiscordLine(), "collapsing the island clears the failed join line");
                    link.ClearJoin();
                    Eq(JoinResult.None, link.State.Join, "ClearJoin clears link state too");

                    // Opening channel list again clears failed join, and shows loading (not 'no channels') while servers load
                    link.Join("997");
                    Eq(true, Until(() => link.State.Join == JoinResult.Failed, 4000), "join failure recorded again");
                    holdGuilds = null;
                    link.LoadGuilds();
                    Eq(true, Until(() => holdGuilds != null, 4000), "GET_GUILDS in flight");
                    Eq(JoinResult.None, link.State.Join, "opening channel list clears failed join line");
                    Eq(true, link.State.LoadingGuilds, "servers are loading");
                    form.ShowServer("");
                    using (var b = form.Preview(true, IslandPage.Discord, IslandMenu.Channels, link.State, null, null, 1f, 0, 0, false))
                    {
                        Eq(true, form.CurrentLayout.Find(Kind.Empty) != null, "top level uses empty line while servers load");
                        Eq(Lang.T("island.d.loading"), form.EmptyLine(), "top level shows loading, not no channels, while servers load");
                    }
                    holdGuilds(Dict("guilds", new object[0]));
                    Eq(true, Until(() => !link.State.LoadingGuilds, 4000), "empty server list arrived");
                    using (var b = form.Preview(true, IslandPage.Discord, IslandMenu.Channels, link.State, null, null, 1f, 0, 0, false))
                        Eq(Lang.T("island.d.nochannels"), form.EmptyLine(), "top level shows no channels when servers are empty");

                    // Inside a server: loading while loading, then 'no channels' when failed or empty, below the back row
                    holdGuilds = null;
                    link.LoadGuilds();
                    Eq(true, Until(() => holdGuilds != null, 4000), "second GET_GUILDS in flight");
                    holdGuilds(Dict("guilds", new object[] { Dict("id", "10", "name", "Squad") }));
                    Eq(true, Until(() => link.State.Guilds.Length == 1 && !link.State.LoadingGuilds, 4000), "server loaded");

                    holdChannels = null;
                    link.LoadChannels("10");
                    Eq(true, Until(() => holdChannels != null, 4000), "GET_CHANNELS in flight");
                    form.ChannelSource = link.ChannelsOf;
                    form.ShowServer("10");
                    using (var b = form.Preview(true, IslandPage.Discord, IslandMenu.Channels, link.State, null, null, 1f, 0, 0, false))
                    {
                        Eq("B:Squad|I:" + Lang.T("island.d.loading"), string.Join("|", form.ChannelRowLines), "inside server shows loading below back row");
                        Eq(false, form.CurrentLayout.Items.First(i => i.Kind == Kind.ChannelRow && i.Index == 1).Enabled, "loading row is not clickable");
                    }
                    holdChannels(new Err { Code = 4004, Message = "failed" });
                    Eq(true, Until(() => link.ChannelsOf("10") != null, 4000), "failed channel read stops loading");
                    using (var b = form.Preview(true, IslandPage.Discord, IslandMenu.Channels, link.State, null, null, 1f, 0, 0, false))
                    {
                        Eq("B:Squad|I:" + Lang.T("island.d.nochannels"), string.Join("|", form.ChannelRowLines), "inside server shows no channels below back row on failure");
                        Eq(false, form.CurrentLayout.Items.First(i => i.Kind == Kind.ChannelRow && i.Index == 1).Enabled, "no-channels row is not clickable");
                    }
                    holdChannels = null;
                    link.LoadChannels("10");
                    Eq(true, Until(() => holdChannels != null, 4000), "retry GET_CHANNELS in flight");
                    Eq(null, link.ChannelsOf("10"), "retrying a failed server shows loading again");
                    holdChannels(Dict("channels", new object[] { Dict("id", "200", "name", "text-only", "type", 0) }));
                    Eq(true, Until(() => link.ChannelsOf("10") != null, 4000), "empty voice channel list arrived");
                    using (var b = form.Preview(true, IslandPage.Discord, IslandMenu.Channels, link.State, null, null, 1f, 0, 0, false))
                        Eq("B:Squad|I:" + Lang.T("island.d.nochannels"), string.Join("|", form.ChannelRowLines), "inside server shows no channels below back row when empty");

                    // Failed join clears on a new connection
                    link.Join("997");
                    Eq(true, Until(() => link.State.Join == JoinResult.Failed, 4000), "join failure before reconnect");
                    server.Drop();
                    Eq(true, Until(() => link.State.Status != DiscordStatus.Ready, 4000), "dropped");
                    second = new FakeDiscord(server.Prefix) { Answer = (cmd, args) => cmd == "GET_VOICE_SETTINGS" ? (object)Dict("mute", false, "deaf", false) : cmd == "GET_SELECTED_VOICE_CHANNEL" ? (object)new Err { Code = 5000, Message = "skip" } : null };
                    Eq(true, Until(() => link.State.Status == DiscordStatus.Ready, 15000), "reconnected");
                    Eq(JoinResult.None, link.State.Join, "new connection starts without an old join failure");
                }
            }
            finally { server.Dispose(); if (second != null) second.Dispose(); try { Directory.Delete(dir, true); } catch (Exception) { } }
        }

        static void DiscordJoinAndReadRaces()
        {
            const string id = "523456789012345678";
            string dir = Path.Combine(Path.GetTempPath(), "bn-test-" + Guid.NewGuid().ToString("N")), vault = Path.Combine(dir, "d.dat");
            using (var server = new FakeDiscord(null))
            try
            {
                new DiscordVault { ClientId = id, Access = "tok", Refresh = "r", Expires = DateTime.UtcNow.AddDays(3) }.Save(vault);
                string current = "101";
                var joins = new Dictionary<string, Action<object>>();
                var reads = new List<Action<object>>();
                bool holdRead = false;
                server.Answer = (cmd, args) =>
                {
                    switch (cmd)
                    {
                        case "GET_VOICE_SETTINGS": return Dict("mute", false, "deaf", false);
                        case "GET_SELECTED_VOICE_CHANNEL":
                            if (holdRead) return (Action<Action<object>>)(r => { lock (reads) reads.Add(r); });
                            return current == null ? null : Dict("id", current, "name", "Room " + current, "guild_id", "10");
                        case "SELECT_VOICE_CHANNEL":
                        {
                            string ch = Json.Str(args, "channel_id");
                            return (Action<Action<object>>)(r => { lock (joins) joins[ch] = r; });
                        }
                        default: return null;
                    }
                };
                using (var link = new DiscordLink(a => a(), vault, server.Prefix))
                {
                    link.Configure(true, id);
                    Eq(true, Until(() => link.State.Status == DiscordStatus.Ready && link.State.ChannelId == "101", 8000), "ready in 101");

                    // 6a. channel_id null while a join is running must not clear Joining nor show 'not in voice'
                    link.Join("103");
                    Eq(true, Until(() => { lock (joins) return joins.ContainsKey("103"); }, 4000), "first join in flight");
                    server.Push("VOICE_CHANNEL_SELECT", Dict("channel_id", null, "guild_id", null));
                    server.Push("VOICE_SETTINGS_UPDATE", Dict("mute", true, "deaf", false));
                    Eq(true, Until(() => link.State.Muted, 4000), "null event processed");
                    Eq("103 True 101", link.State.Joining + " " + link.State.InVoice + " " + link.State.ChannelId, "null event during join keeps Joining and does not flash not-in-voice");

                    // 6b. Older join timeout/error must not touch a newer join
                    link.Join("104");
                    Eq(true, Until(() => { lock (joins) return joins.ContainsKey("104"); }, 4000), "second join in flight");
                    Action<object> j103, j104;
                    lock (joins) { j103 = joins["103"]; j104 = joins["104"]; }
                    j103(new Err { Code = 5001, Message = "timed out" });
                    Thread.Sleep(150);
                    Eq("104 None", link.State.Joining + " " + link.State.Join, "older join timeout does not touch newer join");
                    current = "104";
                    j104(Dict("id", "104", "name", "Room 104", "guild_id", "10"));
                    Eq(true, Until(() => link.State.ChannelId == "104" && link.State.Joining == "" && link.State.Join == JoinResult.None, 4000), "newer join succeeds");

                    // 6c. Older join failing after newer join already succeeded must not touch state
                    lock (joins) joins.Clear();
                    link.Join("105");
                    Eq(true, Until(() => { lock (joins) return joins.ContainsKey("105"); }, 4000), "older join 105 in flight");
                    link.Join("106");
                    Eq(true, Until(() => { lock (joins) return joins.ContainsKey("106"); }, 4000), "newer join 106 in flight");
                    Action<object> j105, j106;
                    lock (joins) { j105 = joins["105"]; j106 = joins["106"]; }
                    current = "106";
                    j106(Dict("id", "106", "name", "Room 106", "guild_id", "10"));
                    Eq(true, Until(() => link.State.ChannelId == "106" && link.State.Joining == "", 4000), "newer join 106 finished");
                    j105(new Err { Code = 4004, Message = "failed" });
                    Thread.Sleep(150);
                    Eq("106 None ", link.State.ChannelId + " " + link.State.Join + " " + link.State.Joining, "older join failure does not overwrite finished newer join");

                    // 7a. Older ReadChannel answer must never overwrite a newer VOICE_CHANNEL_SELECT(null)
                    holdRead = true;
                    server.Push("VOICE_CHANNEL_SELECT", Dict("channel_id", "101", "guild_id", "10"));
                    Eq(true, Until(() => { lock (reads) return reads.Count == 1; }, 4000), "first ReadChannel in flight");
                    server.Push("VOICE_CHANNEL_SELECT", Dict("channel_id", null, "guild_id", null));
                    Eq(true, Until(() => !link.State.InVoice, 4000), "newer leave applied");
                    Action<object> r1;
                    lock (reads) r1 = reads[0];
                    r1(Dict("id", "101", "name", "Room 101", "guild_id", "10"));
                    Thread.Sleep(150);
                    Eq("False ", link.State.InVoice + " " + link.State.ChannelId, "older ReadChannel cannot overwrite newer leave");

                    // 7b. Older ReadChannel answer must never overwrite a newer VOICE_CHANNEL_SELECT(channel)
                    lock (reads) reads.Clear();
                    server.Push("VOICE_CHANNEL_SELECT", Dict("channel_id", "101", "guild_id", "10"));
                    Eq(true, Until(() => { lock (reads) return reads.Count == 1; }, 4000), "slow ReadChannel 1 in flight");
                    server.Push("VOICE_CHANNEL_SELECT", Dict("channel_id", "108", "guild_id", "10"));
                    Eq(true, Until(() => { lock (reads) return reads.Count == 2; }, 4000), "newer ReadChannel 2 in flight");
                    Action<object> slowRead, fastRead;
                    lock (reads) { slowRead = reads[0]; fastRead = reads[1]; }
                    fastRead(Dict("id", "108", "name", "Room 108", "guild_id", "10"));
                    Eq(true, Until(() => link.State.ChannelId == "108", 4000), "newer ReadChannel applied");
                    slowRead(Dict("id", "101", "name", "Room 101", "guild_id", "10"));
                    Thread.Sleep(150);
                    Eq("108", link.State.ChannelId, "older ReadChannel cannot overwrite newer channel");
                }
            }
            finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
        }

        /// <summary>Discord asks for a sign of life and goes on writing before it reads. An answer written by the thread that reads would leave both waiting for each other.</summary>
        static void DiscordPingWhileWriting()
        {
            string prefix = "bn-test-" + Guid.NewGuid().ToString("N").Substring(0, 10) + "-";
            using (var pipe = new NamedPipeServerStream(prefix + "0", PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous))
            {
                bool pong = false, heard = false;
                Action<int, string> send = (op, text) => { var b = Ipc.Encode(op, text); pipe.WriteAsync(b, 0, b.Length).GetAwaiter().GetResult(); };
                var server = new Thread(() =>
                {
                    try
                    {
                        pipe.WaitForConnection();
                        Ipc.Read(pipe).GetAwaiter().GetResult();      // the handshake
                        send(Ipc.Frame, "{\"cmd\":\"DISPATCH\",\"evt\":\"READY\",\"data\":{},\"nonce\":null}");
                        send(Ipc.Ping, "{\"x\":1}");
                        for (int i = 0; i < 3; i++) send(Ipc.Frame, "{\"cmd\":\"DISPATCH\",\"evt\":\"TEST\",\"data\":{},\"nonce\":null}");
                        var p = Ipc.Read(pipe).GetAwaiter().GetResult();
                        pong = p != null && p.Op == Ipc.Pong && p.Text == "{\"x\":1}";
                    }
                    catch (Exception) { }      // the pipe was closed under it: the checks below say what is missing
                }) { IsBackground = true };
                server.Start();
                int events = 0;
                var link = DiscordPipe.Open(prefix, "1", d => { d.Event += (e, x) => { if (Interlocked.Increment(ref events) == 3) heard = true; }; return true; }).Result;
                Eq(true, link != null, "connected");
                Eq(true, Until(() => Volatile.Read(ref heard), 4000), "what Discord writes after a ping is read");
                Eq(true, Until(() => Volatile.Read(ref pong), 4000), "and the ping is answered");
                if (link != null) link.Dispose();
            }
        }

        static void DiscordNotThere()
        {
            string prefix = "bn-test-none-" + Guid.NewGuid().ToString("N").Substring(0, 8) + "-";
            string vault = Path.Combine(Path.GetTempPath(), "bn-test-none-" + Guid.NewGuid().ToString("N") + ".dat");
            using (var link = new DiscordLink(a => a(), vault, prefix))
            {
                link.Configure(true, "");
                Eq(DiscordStatus.NoSetup, link.State.Status, "no application id: not set up");
                link.Configure(true, "123456789012345678");
                Eq(true, Until(() => link.State.Status == DiscordStatus.Waiting, 4000), "Discord not running: waiting, quietly");
                link.Configure(false, "123456789012345678");
                Eq(DiscordStatus.Off, link.State.Status, "switched off");
                link.SetMuted(true); link.Play(new DiscordSound { Id = "1" }); link.StartShare(1); link.StopShare(); link.LoadSounds(); link.Join("1"); link.Leave(); link.LoadGuilds(); link.LoadChannels("1");
                Eq(DiscordStatus.Off, link.State.Status, "commands without a connection do nothing");
                link.SignIn();
                Eq(DiscordStatus.Off, link.State.Status, "Connect while switched off does nothing");
            }
            Eq(null, DiscordPipe.Open(prefix, "1", null).Result, "no pipe, no connection");
        }
    }
}
