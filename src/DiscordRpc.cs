using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace BetterNotifications
{
    /// <summary>Small helpers around JSON, which is what Discord speaks. Objects come back as dictionaries, lists as arrays.</summary>
    static class Json
    {
        static readonly JavaScriptSerializer js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 32 };

        public static object Parse(string s) { try { return js.DeserializeObject(s); } catch (Exception) { return null; } }
        public static string Write(object o) { return js.Serialize(o); }

        public static object At(object o, params string[] path)
        {
            foreach (var key in path)
            {
                var d = o as Dictionary<string, object>;
                if (d == null || !d.TryGetValue(key, out o)) return null;
            }
            return o;
        }

        public static string Str(object o, params string[] path)
        {
            var v = At(o, path);
            return v == null ? null : Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture);
        }

        public static bool Flag(object o, bool def, params string[] path)
        {
            var v = At(o, path);
            return v is bool ? (bool)v : def;
        }

        public static int Int(object o, int def, params string[] path)
        {
            int n;
            string s = Str(o, path);
            return s != null && int.TryParse(s, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out n) ? n : def;
        }

        public static List<object> List(object o, params string[] path)
        {
            var l = new List<object>();
            var a = At(o, path) as IEnumerable;
            if (a != null && !(a is string)) foreach (var x in a) l.Add(x);
            return l;
        }
    }

    /// <summary>Discord's local connection: frames of an int32 operation, an int32 length and that many bytes of JSON.</summary>
    static class Ipc
    {
        public const int Handshake = 0, Frame = 1, Close = 2, Ping = 3, Pong = 4;
        public const int MaxLength = 8 << 20;       // a long soundboard list is far below this

        public sealed class Packet { public int Op; public string Text; }

        public static byte[] Encode(int op, string json)
        {
            var body = Encoding.UTF8.GetBytes(json);
            var all = new byte[8 + body.Length];
            BitConverter.GetBytes(op).CopyTo(all, 0);
            BitConverter.GetBytes(body.Length).CopyTo(all, 4);
            body.CopyTo(all, 8);
            return all;
        }

        public static bool Header(byte[] h, out int op, out int length)
        {
            op = BitConverter.ToInt32(h, 0);
            length = BitConverter.ToInt32(h, 4);
            return op >= 0 && op <= Pong && length >= 0 && length <= MaxLength;
        }

        static async Task<bool> Fill(Stream s, byte[] buf, int count)
        {
            for (int got = 0; got < count; )
            {
                int n = await s.ReadAsync(buf, got, count - got).ConfigureAwait(false);
                if (n <= 0) return false;
                got += n;
            }
            return true;
        }

        /// <returns>null when the other side has gone or sent something that is not a frame</returns>
        public static async Task<Packet> Read(Stream s)
        {
            var h = new byte[8];
            int op, len;
            if (!await Fill(s, h, 8).ConfigureAwait(false) || !Header(h, out op, out len)) return null;
            var body = new byte[len];
            if (!await Fill(s, body, len).ConfigureAwait(false)) return null;
            return new Packet { Op = op, Text = Encoding.UTF8.GetString(body) };
        }
    }

    sealed class Reply
    {
        public bool Ok;
        public int Code;
        public string Message = "";
        public object Data;
        public static Reply Fail(int code, string message) { return new Reply { Code = code, Message = message }; }
    }

    /// <summary>One connection to the Discord app on this computer. Events and replies come on pool threads.</summary>
    sealed class DiscordPipe : IDisposable
    {
        readonly NamedPipeClientStream pipe;
        readonly object writing = new object();
        readonly Dictionary<string, TaskCompletionSource<Reply>> waiting = new Dictionary<string, TaskCompletionSource<Reply>>();
        readonly TaskCompletionSource<string> ready = new TaskCompletionSource<string>();    // "" or what went wrong
        bool closed, quiet;

        public event Action<string, object> Event;
        public event Action Closed;
        public bool IsClosed { get { lock (waiting) return closed; } }

        DiscordPipe(NamedPipeClientStream p) { pipe = p; }

        /// <param name="prefix">"discord-ipc-"; Discord takes the first free number from 0 to 9</param>
        /// <returns>the connection, or null with the reason in error ("" if Discord is simply not running)</returns>
        public static async Task<DiscordPipe> Open(string prefix, string clientId, Func<DiscordPipe, bool> attach)
        {
            for (int i = 0; i < 10; i++)
            {
                if (!Exists(prefix + i)) continue;       // asking for a pipe that is not there would make the connect spin
                var p = new NamedPipeClientStream(".", prefix + i, PipeDirection.InOut, PipeOptions.Asynchronous);
                try { await p.ConnectAsync(200).ConfigureAwait(false); }
                catch (Exception) { p.Dispose(); continue; }
                var d = new DiscordPipe(p);
                if (attach != null && !attach(d)) { d.Dispose(); return null; }
                d.Loop();
                d.Send(Ipc.Handshake, Json.Write(new Dictionary<string, object> { { "v", 1 }, { "client_id", clientId } }));
                var done = await Task.WhenAny(d.ready.Task, Task.Delay(5000)).ConfigureAwait(false);
                string why = done == d.ready.Task ? d.ready.Task.Result : "no answer";
                if (why.Length == 0) return d;
                d.Dispose();
                LastRefusal = why;
                return null;
            }
            LastRefusal = "";
            return null;
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
        static extern bool WaitNamedPipe(string name, uint timeout);

        /// <summary>Whether a pipe of this name exists, without connecting to it (it does not use up Discord's only instance).</summary>
        static bool Exists(string name)
        {
            if (WaitNamedPipe(@"\\.\pipe\" + name, 1)) return true;
            return System.Runtime.InteropServices.Marshal.GetLastWin32Error() != 2;     // 2: no such file
        }

        /// <summary>Why the last connection attempt was refused ("" if Discord was not there).</summary>
        public static string LastRefusal = "";

        async void Loop()
        {
            try
            {
                while (true)
                {
                    var p = await Ipc.Read(pipe).ConfigureAwait(false);
                    if (p == null) break;
                    if (!Handle(p)) break;
                }
            }
            catch (Exception ex) { Log.Write("Discord connection read failed: " + ex.GetType().Name); }
            Close();
        }

        bool Handle(Ipc.Packet p)
        {
            // Not from here: this is the thread that reads (see Call). Discord may be writing to us at this moment, and both would wait forever.
            if (p.Op == Ipc.Ping) { Task.Run(() => Send(Ipc.Pong, p.Text)); return true; }
            var d = Json.Parse(p.Text) as Dictionary<string, object>;
            if (p.Op == Ipc.Close) { ready.TrySetResult(d != null ? (Json.Str(d, "message") ?? "closed") : "closed"); return false; }
            if (d == null) return true;
            string evt = Json.Str(d, "evt"), nonce = Json.Str(d, "nonce");
            if (evt == "READY") { ready.TrySetResult(""); return true; }
            if (nonce != null)
            {
                TaskCompletionSource<Reply> tcs;
                lock (waiting) { if (waiting.TryGetValue(nonce, out tcs)) waiting.Remove(nonce); }
                if (tcs != null)
                {
                    object data = Json.At(d, "data");
                    tcs.TrySetResult(evt == "ERROR" ? Reply.Fail(Json.Int(data, 0, "code"), Json.Str(data, "message") ?? "") : new Reply { Ok = true, Data = data });
                }
                return true;
            }
            if (evt == "ERROR") { ready.TrySetResult(Json.Str(d, "data", "message") ?? "error"); return true; }
            if (evt != null) { var h = Event; if (h != null) h(evt, Json.At(d, "data")); }
            return true;
        }

        void Send(int op, string json)
        {
            try
            {
                var bytes = Ipc.Encode(op, json);
                lock (writing) { pipe.Write(bytes, 0, bytes.Length); pipe.Flush(); }
            }
            catch (Exception) { Close(); }
        }

        public async Task<Reply> Call(string cmd, object args, string evt, int timeoutMs)
        {
            string nonce = Guid.NewGuid().ToString("N");
            // Whoever waits for the answer goes on in its own turn: the thread that reads must never write, or two sides that write at once could wait for each other
            var tcs = new TaskCompletionSource<Reply>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (waiting) { if (closed) return Reply.Fail(-2, "closed"); waiting[nonce] = tcs; }
            var msg = new Dictionary<string, object> { { "cmd", cmd }, { "args", args ?? new Dictionary<string, object>() }, { "nonce", nonce } };
            if (evt != null) msg["evt"] = evt;
            Send(Ipc.Frame, Json.Write(msg));
            var done = await Task.WhenAny(tcs.Task, Task.Delay(timeoutMs)).ConfigureAwait(false);
            if (done == tcs.Task) return tcs.Task.Result;
            lock (waiting) waiting.Remove(nonce);
            return Reply.Fail(-1, "no answer");
        }

        public Task<Reply> Call(string cmd, object args) { return Call(cmd, args, null, 6000); }

        void Close()
        {
            TaskCompletionSource<Reply>[] open;
            lock (waiting)
            {
                if (closed) return;
                closed = true;
                open = new TaskCompletionSource<Reply>[waiting.Count];
                waiting.Values.CopyTo(open, 0);
                waiting.Clear();
            }
            foreach (var t in open) t.TrySetResult(Reply.Fail(-2, "closed"));
            ready.TrySetResult("closed");
            try { pipe.Dispose(); } catch (Exception) { }
            var h = Closed;
            if (h != null && !quiet) h();
        }

        public void Dispose() { quiet = true; Close(); }
    }

    /// <summary>The sign-in of the Discord connection: PKCE, so that no secret has to be kept, and the tokens that come out of it.</summary>
    static class DiscordAuth
    {
        public const string TokenUrl = "https://discord.com/api/oauth2/token";
        /// <summary>Has to be added under Redirects of the user's own application. Nothing ever listens there.</summary>
        public const string Redirect = "http://127.0.0.1";

        public static string Base64Url(byte[] b) { return Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_'); }

        public static string NewVerifier()
        {
            var b = new byte[48];
            using (var r = new RNGCryptoServiceProvider()) r.GetBytes(b);
            return Base64Url(b);
        }

        public static string Challenge(string verifier)
        {
            using (var sha = SHA256.Create()) return Base64Url(sha.ComputeHash(Encoding.ASCII.GetBytes(verifier)));
        }

        static string Form(params string[] pairs)
        {
            var sb = new StringBuilder();
            for (int i = 0; i + 1 < pairs.Length; i += 2)
            {
                if (pairs[i + 1] == null || pairs[i + 1].Length == 0) continue;
                if (sb.Length > 0) sb.Append('&');
                sb.Append(Uri.EscapeDataString(pairs[i])).Append('=').Append(Uri.EscapeDataString(pairs[i + 1]));
            }
            return sb.ToString();
        }

        public static string ExchangeBody(string clientId, string code, string verifier, string secret)
        {
            return Form("grant_type", "authorization_code", "code", code, "redirect_uri", Redirect, "client_id", clientId, "code_verifier", verifier, "client_secret", secret);
        }

        public static string RefreshBody(string clientId, string refresh, string secret)
        {
            return Form("grant_type", "refresh_token", "refresh_token", refresh, "client_id", clientId, "client_secret", secret);
        }

        /// <summary>Takes the tokens out of Discord's answer; false if there are none.</summary>
        public static bool ReadTokens(string json, DiscordVault into, DateTime now)
        {
            var d = Json.Parse(json) as Dictionary<string, object>;
            string access = Json.Str(d, "access_token");
            if (string.IsNullOrEmpty(access)) return false;
            into.Access = access;
            into.Refresh = Json.Str(d, "refresh_token") ?? into.Refresh;
            into.Expires = now.AddSeconds(Json.Int(d, 3600, "expires_in"));
            return true;
        }

        /// <summary>The only request for Discord, and only to discord.com.</summary>
        public static async Task<string> Post(string body, CancellationToken ct)
        {
            try
            {
                var u = new Uri(TokenUrl);
                if (u.Host != "discord.com" || u.Scheme != "https") return null;
                var answer = await Net.Send(new NetRequest { Url = TokenUrl, Body = body, Agent = "BetterNotifications", TotalMs = 15000, Finish = true }, ct).ConfigureAwait(false);
                using (var r = new StreamReader(new MemoryStream(answer.Body), Encoding.UTF8)) return r.ReadToEnd();
            }
            catch (OperationCanceledException) { return null; }      // switched off, or this connection is not wanted any more
            catch (TimeoutException) { Log.Write("Discord sign-in step timed out."); return null; }
            catch (WebException ex)
            {
                var r = ex.Response as HttpWebResponse;
                Log.Write("Discord sign-in step failed: " + (r != null ? ((int)r.StatusCode).ToString() : ex.Status.ToString()));
                return null;
            }
            catch (Exception ex) { Log.Write("Discord sign-in step failed: " + ex.GetType().Name); return null; }
        }
    }

    /// <summary>Tokens and the optional secret, encrypted for this Windows account and kept in a file of their own (never in the settings).</summary>
    sealed class DiscordVault
    {
        public string ClientId = "", Access = "", Refresh = "", Secret = "", SecretFor = "";      // the secret only counts for the application id it was typed for
        public DateTime Expires = DateTime.MinValue;       // UTC

        /// <summary>One thread at a time reads or writes the file, so a refresh and a sign-out cannot undo each other.</summary>
        public static readonly object Gate = new object();

        /// <summary>The secret that belongs to this application, or "".</summary>
        public string SecretOf(string clientId) { return SecretFor == clientId ? Secret : ""; }

        /// <summary>Reads, lets change() work on the contents and writes them back, all under the lock.</summary>
        public static void Update(string path, Action<DiscordVault> change)
        {
            lock (Gate) { var v = Load(path); change(v); v.Save(path); }
        }

        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("BetterNotifications Discord 1");

        public static string DefaultPath { get { return Path.Combine(Settings.Dir, "discord.dat"); } }

        public static DiscordVault Load(string path)
        {
            try
            {
                lock (Gate) { if (!File.Exists(path)) return new DiscordVault(); }
                byte[] raw;
                lock (Gate) raw = File.ReadAllBytes(path);
                var plain = ProtectedData.Unprotect(raw, Entropy, DataProtectionScope.CurrentUser);
                var d = Json.Parse(Encoding.UTF8.GetString(plain));
                long ticks;
                return new DiscordVault
                {
                    ClientId = Json.Str(d, "client") ?? "", Access = Json.Str(d, "access") ?? "", Refresh = Json.Str(d, "refresh") ?? "", Secret = Json.Str(d, "secret") ?? "", SecretFor = Json.Str(d, "secretfor") ?? "",
                    Expires = long.TryParse(Json.Str(d, "expires"), out ticks) ? new DateTime(ticks, DateTimeKind.Utc) : DateTime.MinValue,
                };
            }
            catch (Exception ex) { Log.Write("Discord sign-in file could not be read: " + ex.GetType().Name); return new DiscordVault(); }
        }

        public void Save(string path)
        {
            try
            {
                var d = new Dictionary<string, object> { { "client", ClientId }, { "access", Access }, { "refresh", Refresh }, { "secret", Secret }, { "secretfor", SecretFor }, { "expires", Expires.Ticks.ToString() } };
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string tmp = path + ".tmp";
                var sealedBytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(Json.Write(d)), Entropy, DataProtectionScope.CurrentUser);
                lock (Gate)
                {
                    File.WriteAllBytes(tmp, sealedBytes);
                    if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
                }
            }
            catch (Exception ex) { Log.Write("Discord sign-in file could not be saved: " + ex.GetType().Name); }
        }

        public static void Delete(string path) { try { lock (Gate) { if (File.Exists(path)) File.Delete(path); } } catch (Exception) { } }
    }

    enum DiscordStatus { Off, NoSetup, Waiting, Connecting, SignIn, Ready, Denied }

    sealed class DiscordSound
    {
        public string Guild = "0", Id = "", Name = "";
        public bool Available = true;           // false when the server has lost the level it needs for this sound
        public string Key { get { return Guild + ":" + Id; } }
    }

    /// <summary>Why the last attempt to join a channel did not work.</summary>
    enum JoinResult { None, Failed, Timeout, NeedScope }

    /// <summary>What the last click did not manage to do, said in the island instead of nothing happening.</summary>
    enum DiscordNotice { None, Refused, SoundElsewhere, SoundNoRight, ShareRefused }

    sealed class DiscordGuild { public string Id = "", Name = ""; }

    sealed class DiscordChannel
    {
        public string Guild = "", Id = "", Name = "";
        public int Type;
        public bool IsVoice { get { return Type == 2 || Type == 13; } }       // voice and stage
    }

    sealed class DiscordState
    {
        public string ChannelId = "", GuildId = "";      // of the voice channel we are in, as Discord says
        public string Joining = "";                      // the channel we have asked to join and Discord has not answered about
        public JoinResult Join;
        public DiscordGuild[] Guilds = new DiscordGuild[0];
        public bool LoadingGuilds;
        public DiscordStatus Status;
        public bool InVoice, Muted, Deafened, Streaming;
        public bool ShareKnown;                 // Discord accepted the request to tell us about sharing; without that we do not know whether a stream runs
        public string Channel = "", StreamName = "";
        public int StreamPid;                   // 0 while it is not known which program is shared, so it cannot be stopped from here
        public DiscordSound[] Sounds = new DiscordSound[0];
        public DiscordNotice Notice;
        public bool? SoundsAnywhere;            // whether this account may play one server's sounds in another (Nitro); Discord does not say, so it is learned from what it answers

        /// <summary>Discord plays its own sounds everywhere, but a server's sounds only in that server unless the account has Nitro.</summary>
        public bool CanPlay(DiscordSound s) { return s.Available && (IsHome(s) || SoundsAnywhere == true); }
        public bool IsHome(DiscordSound s) { return s.Guild == "0" || (GuildId.Length > 0 && s.Guild == GuildId); }
        public DiscordState Copy() { return (DiscordState)MemberwiseClone(); }
    }

    /// <summary>
    /// Mute, deafen, soundboard and screen sharing of the Discord app, over its local connection. It signs in only when
    /// the user asks, and after that reconnects quietly, with longer and longer waits while Discord is not there.
    /// Everything that is slow (files, encryption, writing to the pipe, the web) runs off the UI thread.
    /// </summary>
    sealed class DiscordLink : IDisposable
    {
        const int FirstWait = 4000, LongestWait = 60000;
        // Everything the island uses, asked for in one go; "rpc" alone for the application's owner is the fallback
        static readonly string[][] ScopeSets =
        {
            new[] { "rpc", "rpc.voice.read", "rpc.voice.write", "rpc.screenshare.read", "rpc.screenshare.write" },
            new[] { "rpc" },
        };

        readonly Action<Action> post;
        readonly string vaultPath, prefix;
        readonly object gate = new object();
        DiscordState state = new DiscordState();
        string clientId = "";
        int generation, sharePid, joinSeq, channelSeq, guildsSeq, channelLoadSeq;
        readonly Dictionary<string, DiscordChannel[]> channels = new Dictionary<string, DiscordChannel[]>();      // of this connection only
        readonly Dictionary<string, int> channelLoads = new Dictionary<string, int>();
        volatile bool signInAsked, secretSaved;
        TaskCompletionSource<bool> wake = new TaskCompletionSource<bool>();
        DiscordPipe pipe;
        CancellationTokenSource cancel = new CancellationTokenSource();

        public event Action Changed;      // on the UI thread

        /// <param name="post">runs something on the UI thread</param>
        public DiscordLink(Action<Action> post, string vaultPath, string pipePrefix)
        {
            this.post = post; this.vaultPath = vaultPath; prefix = pipePrefix;
        }

        public DiscordState State { get { lock (gate) return state.Copy(); } }
        /// <summary>A secret is saved for the application in use. Worked out in the background, so the UI never waits for the file.</summary>
        public bool HasSecret { get { return secretSaved; } }

        public static bool ValidId(string id) { return !string.IsNullOrEmpty(id) && id.Length >= 15 && id.Length <= 22 && id.Trim().Length == id.Length && IsDigits(id); }
        static bool IsDigits(string s) { foreach (char c in s) if (c < '0' || c > '9') return false; return true; }

        /// <param name="gen">the connection this belongs to; a connection that has been replaced or switched off changes nothing (-1: whoever calls is in charge)</param>
        void Set(int gen, Action<DiscordState> change)
        {
            lock (gate) { if (gen >= 0 && gen != generation) return; change(state); }
            post(delegate { var h = Changed; if (h != null) h(); });
        }

        static void Work(Action a) { ThreadPool.QueueUserWorkItem(delegate { try { a(); } catch (Exception ex) { Log.Write("Discord background work failed: " + ex.GetType().Name); } }); }

        // ------------------------------------------------------------------ switching on and off

        /// <summary>Call whenever the settings change.</summary>
        public void Configure(bool on, string id)
        {
            id = (id ?? "").Trim();
            if (on && ValidId(id) && id == clientId && generation > 0 && state.Status != DiscordStatus.Off && state.Status != DiscordStatus.NoSetup) return;
            Stop();
            clientId = id;
            if (!on) { Set(-1, s => s.Status = DiscordStatus.Off); return; }
            if (!ValidId(id)) { Set(-1, s => s.Status = DiscordStatus.NoSetup); return; }
            Set(-1, s => s.Status = DiscordStatus.Waiting);
            int gen = ++generation;
            var token = cancel.Token;
            Work(() => { Tidy(id); Loop(gen, token); });
        }

        /// <summary>What was saved for another application is of no use for this one, and is not kept.</summary>
        void Tidy(string id)
        {
            lock (DiscordVault.Gate)
            {
                var v = DiscordVault.Load(vaultPath);
                if (v.ClientId.Length == 0 && v.Secret.Length == 0) { SecretFlag(id); return; }
                bool changed = false;
                if (v.ClientId != id && (v.Access.Length > 0 || v.Refresh.Length > 0)) { v.Access = v.Refresh = ""; v.ClientId = id; changed = true; }
                if (v.SecretFor != id && v.Secret.Length > 0) { v.Secret = v.SecretFor = ""; changed = true; }
                if (changed) v.Save(vaultPath);
                secretSaved = v.SecretOf(id).Length > 0;
            }
            post(delegate { var h = Changed; if (h != null) h(); });
        }

        void SecretFlag(string id) { secretSaved = false; post(delegate { var h = Changed; if (h != null) h(); }); }

        void Stop()
        {
            lock (gate) { generation++; joinSeq++; channelSeq++; guildsSeq++; channelLoadSeq++; channels.Clear(); channelLoads.Clear(); }
            var old = cancel; cancel = new CancellationTokenSource();
            old.Cancel();                       // ends the waits of a connection that is no longer wanted
            var p = pipe; pipe = null;
            if (p != null) p.Dispose();
            var w = wake; wake = new TaskCompletionSource<bool>(); w.TrySetResult(true);
            signInAsked = false; sharePid = 0;
            Set(-1, s => { s.InVoice = s.Muted = s.Deafened = s.Streaming = s.ShareKnown = s.LoadingGuilds = false; s.Channel = s.StreamName = s.ChannelId = s.GuildId = s.Joining = ""; s.StreamPid = 0; s.Join = JoinResult.None; s.Notice = DiscordNotice.None; s.SoundsAnywhere = null; s.Guilds = new DiscordGuild[0]; });
        }

        public void Dispose() { Changed = null; Stop(); old_dispose(); }
        void old_dispose() { cancel.Dispose(); }

        /// <summary>The user pressed Connect: the next connection asks Discord for permission.</summary>
        public void SignIn()
        {
            if (state.Status == DiscordStatus.Off || state.Status == DiscordStatus.NoSetup || !Net.Enabled) return;
            signInAsked = true;
            var w = wake; wake = new TaskCompletionSource<bool>(); w.TrySetResult(true);
        }

        /// <summary>The internet is back: a connection that was left waiting for a new sign-in tries what is stored again.</summary>
        public void Reconnect()
        {
            if (state.Status != DiscordStatus.SignIn) return;
            string id = clientId;
            Stop();
            clientId = "";
            Configure(true, id);
        }

        public void SignOut()
        {
            string id = clientId;
            bool was = state.Status != DiscordStatus.Off && state.Status != DiscordStatus.NoSetup;
            Stop();
            clientId = "";
            secretSaved = false;
            Work(() =>
            {
                DiscordVault.Delete(vaultPath);
                if (was) post(() => Configure(true, id));
            });
        }

        public void SetSecret(string secret)
        {
            string id = clientId, s = (secret ?? "").Trim();
            Work(() =>
            {
                DiscordVault.Update(vaultPath, v => { v.Secret = s; v.SecretFor = s.Length > 0 ? id : ""; });
                secretSaved = s.Length > 0;
                post(delegate { var h = Changed; if (h != null) h(); });
            });
        }

        // ------------------------------------------------------------------ the connection

        async void Loop(int gen, CancellationToken ct)
        {
            int wait = FirstWait;
            while (gen == generation)
            {
                bool wasReady = false;
                try { wasReady = await Session(gen, ct).ConfigureAwait(false); }
                catch (Exception ex) { Log.Write("Discord connection failed: " + ex.GetType().Name); }
                if (gen != generation) return;
                if (!wasReady) signInAsked = false;      // Discord was not there: do not pop up a request when it starts later
                if (state.Status != DiscordStatus.Denied) Set(gen, s => s.Status = DiscordStatus.Waiting);
                var w = wake;
                if (!signInAsked) await Task.WhenAny(w.Task, Task.Delay(wait, ct)).ConfigureAwait(false);
                wait = wasReady ? FirstWait : Math.Min(wait * 2, LongestWait);
            }
        }

        /// <returns>true if the connection was up and working until it ended</returns>
        async Task<bool> Session(int gen, CancellationToken ct)
        {
            var closed = new TaskCompletionSource<bool>();
            var p = await DiscordPipe.Open(prefix, clientId, d =>
            {
                d.Closed += () => closed.TrySetResult(true);
                d.Event += (evt, data) => OnEvent(gen, evt, data);
                return true;
            }).ConfigureAwait(false);
            if (p == null)
            {
                if (DiscordPipe.LastRefusal.Length > 0) Set(gen, s => s.Status = DiscordStatus.Denied);
                return false;
            }
            lock (gate) { if (gen != generation) { p.Dispose(); return false; } joinSeq++; channelSeq++; guildsSeq++; channelLoadSeq++; }
            pipe = p;
            using (ct.Register(() => closed.TrySetResult(true)))
            {
                Set(gen, s => { s.Status = DiscordStatus.Connecting; s.Joining = ""; s.Join = JoinResult.None; s.LoadingGuilds = false; });
                try
                {
                    if (!await SignInWith(p, gen, closed, ct).ConfigureAwait(false) || gen != generation) return false;
                    signInAsked = false;
                    await Prepare(p, gen).ConfigureAwait(false);
                    Set(gen, s => s.Status = DiscordStatus.Ready);
                    await closed.Task.ConfigureAwait(false);
                    return gen == generation;
                }
                finally
                {
                    p.Dispose();
                    if (ReferenceEquals(pipe, p)) pipe = null;
                    lock (gate) { if (gen == generation) { channels.Clear(); channelLoads.Clear(); joinSeq++; channelSeq++; guildsSeq++; channelLoadSeq++; } }
                    Set(gen, s => { s.InVoice = s.Muted = s.Deafened = s.Streaming = s.ShareKnown = s.LoadingGuilds = false; s.Channel = s.StreamName = s.ChannelId = s.GuildId = s.Joining = ""; s.StreamPid = 0; s.Join = JoinResult.None; s.Notice = DiscordNotice.None; s.SoundsAnywhere = null; s.Guilds = new DiscordGuild[0]; });
                }
            }
        }

        async Task<bool> Authenticate(DiscordPipe p, string token)
        {
            var r = await p.Call("AUTHENTICATE", new Dictionary<string, object> { { "access_token", token } }).ConfigureAwait(false);
            return r.Ok;
        }

        /// <summary>Signs in with what is stored; asks Discord only if the user pressed Connect.</summary>
        async Task<bool> SignInWith(DiscordPipe p, int gen, TaskCompletionSource<bool> closed, CancellationToken ct)
        {
            var v = DiscordVault.Load(vaultPath);
            if (v.ClientId == clientId && v.Access.Length > 0)
            {
                if (v.Expires < DateTime.UtcNow.AddMinutes(5) && v.Refresh.Length > 0) await Renew(v, gen, ct).ConfigureAwait(false);
                if (gen != generation) return false;
                if (v.Access.Length > 0 && await Authenticate(p, v.Access).ConfigureAwait(false)) return true;
                if (gen == generation && v.Refresh.Length > 0 && await Renew(v, gen, ct).ConfigureAwait(false) && await Authenticate(p, v.Access).ConfigureAwait(false)) return true;
            }
            while (gen == generation && !p.IsClosed)
            {
                var w = wake;
                if (signInAsked)
                {
                    signInAsked = false;
                    Set(gen, s => s.Status = DiscordStatus.Connecting);
                    if (await Ask(p, gen, ct).ConfigureAwait(false)) return true;
                    // switched off on the way: it was not Discord that said no
                    Set(gen, s => s.Status = Net.Enabled ? DiscordStatus.Denied : DiscordStatus.SignIn);
                }
                else Set(gen, s => { if (s.Status != DiscordStatus.Denied) s.Status = DiscordStatus.SignIn; });
                if (!signInAsked) await Task.WhenAny(w.Task, closed.Task).ConfigureAwait(false);
            }
            return false;
        }

        /// <summary>Keeps the new tokens, unless this connection has been replaced in the meantime.</summary>
        void Keep(DiscordVault v, int gen)
        {
            lock (DiscordVault.Gate)
            {
                if (gen != generation) return;
                DiscordVault.Update(vaultPath, s => { s.ClientId = clientId; s.Access = v.Access; s.Refresh = v.Refresh; s.Expires = v.Expires; });
            }
        }

        readonly SemaphoreSlim renewing = new SemaphoreSlim(1);

        async Task<bool> Renew(DiscordVault v, int gen, CancellationToken ct)
        {
            if (!Net.Enabled) return false;       // the old token stays, and is used for as long as Discord takes it
            await renewing.WaitAsync().ConfigureAwait(false);      // one at a time: a refresh token is good once
            try
            {
                if (gen != generation) return false;
                string id = clientId, used = v.Refresh;
                var now = DiscordVault.Load(vaultPath);
                if (now.ClientId == id && now.Refresh != used && now.Access.Length > 0)
                {
                    // an earlier connection renewed in the meantime
                    v.Access = now.Access; v.Refresh = now.Refresh; v.Expires = now.Expires;
                    return true;
                }
                string text = await DiscordAuth.Post(DiscordAuth.RefreshBody(id, used, v.SecretOf(id)), ct).ConfigureAwait(false);
                bool got = text != null && DiscordAuth.ReadTokens(text, v, DateTime.UtcNow);
                // Discord may have made the old refresh token void: the new one is stored whatever has happened here since,
                // unless the sign-in it replaces is gone (signed out) or another one
                if (got)
                    lock (DiscordVault.Gate)
                    {
                        var s = DiscordVault.Load(vaultPath);
                        if (s.ClientId == id && s.Refresh == used) { s.Access = v.Access; s.Refresh = v.Refresh; s.Expires = v.Expires; s.Save(vaultPath); }
                    }
                if (gen != generation) return false;
                if (!got && Net.Enabled) v.Access = "";
                return got;
            }
            finally { renewing.Release(); }
        }

        /// <summary>Discord shows its own permission window; the code that comes out is traded for tokens at discord.com.</summary>
        async Task<bool> Ask(DiscordPipe p, int gen, CancellationToken ct)
        {
            var v = DiscordVault.Load(vaultPath);
            foreach (var scopes in ScopeSets)
            {
                string verifier = DiscordAuth.NewVerifier();
                var args = new Dictionary<string, object>
                {
                    { "client_id", clientId }, { "scopes", scopes }, { "code_challenge", DiscordAuth.Challenge(verifier) }, { "code_challenge_method", "S256" },
                };
                var r = await p.Call("AUTHORIZE", args, null, 120000).ConfigureAwait(false);
                if (gen != generation) return false;
                if (!r.Ok) { Log.Write("Discord did not authorize: " + r.Code); if (r.Code == 5000 || r.Code == 4009) return false; continue; }
                string code = Json.Str(r.Data, "code");
                if (string.IsNullOrEmpty(code)) return false;
                string text = await DiscordAuth.Post(DiscordAuth.ExchangeBody(clientId, code, verifier, v.SecretOf(clientId)), ct).ConfigureAwait(false);
                if (gen != generation || text == null || !DiscordAuth.ReadTokens(text, v, DateTime.UtcNow)) return false;
                Keep(v, gen);
                return await Authenticate(p, v.Access).ConfigureAwait(false);
            }
            return false;
        }

        /// <summary>Listens for changes and reads what is true now.</summary>
        async Task Prepare(DiscordPipe p, int gen)
        {
            bool share = false;
            foreach (var evt in new[] { "VOICE_SETTINGS_UPDATE", "VOICE_CHANNEL_SELECT", "SCREENSHARE_STATE_UPDATE" })
            {
                var r = await p.Call("SUBSCRIBE", null, evt, 4000).ConfigureAwait(false);
                if (!r.Ok) Log.Write("Discord would not tell us about " + evt + ": " + r.Code);
                if (evt == "SCREENSHARE_STATE_UPDATE") share = r.Ok;
            }
            Set(gen, s => s.ShareKnown = share);
            var vs = await p.Call("GET_VOICE_SETTINGS", null).ConfigureAwait(false);
            if (vs.Ok) ReadVoice(gen, vs.Data);
            await ReadChannel(p, gen, 0).ConfigureAwait(false);
        }

        void ReadVoice(int gen, object data)
        {
            if (data == null) return;
            // What is not mentioned has not changed
            Set(gen, s => { s.Muted = Json.Flag(data, s.Muted, "mute"); s.Deafened = Json.Flag(data, s.Deafened, "deaf"); });
        }

        async Task ReadChannel(DiscordPipe p, int gen, int forJoin)
        {
            int seq;
            lock (gate) { if (gen != generation) return; seq = ++channelSeq; }
            await ReadChannel(p, gen, seq, forJoin).ConfigureAwait(false);
        }

        async Task ReadChannel(DiscordPipe p, int gen, int seq, int forJoin)
        {
            var c = await p.Call("GET_SELECTED_VOICE_CHANNEL", null).ConfigureAwait(false);
            if (!c.Ok) return;
            string name = c.Data == null ? null : (Json.Str(c.Data, "name") ?? ""), id = Json.Str(c.Data, "id") ?? "", guild = Json.Str(c.Data, "guild_id") ?? "";
            bool changed = false;
            lock (gate)
            {
                if (gen != generation || seq != channelSeq) return;
                if (forJoin > 0 && forJoin != joinSeq) return;
                if (forJoin == 0 && name == null && state.Joining.Length > 0) return;
                state.InVoice = name != null; state.Channel = name ?? ""; state.ChannelId = name != null ? id : ""; state.GuildId = name != null ? guild : "";
                if (forJoin > 0 || (name != null && state.Joining == id)) state.Joining = "";
                state.Join = JoinResult.None;
                if (name == null) { state.Streaming = false; state.StreamName = ""; state.StreamPid = 0; }
                changed = true;
            }
            if (changed) post(delegate { var h = Changed; if (h != null) h(); });
        }

        void OnEvent(int gen, string evt, object data)
        {
            switch (evt)
            {
                case "VOICE_SETTINGS_UPDATE": ReadVoice(gen, data); break;
                case "VOICE_CHANNEL_SELECT":
                {
                    var p = pipe;
                    if (Json.Str(data, "channel_id") == null)
                    {
                        bool changed = false;
                        lock (gate)
                        {
                            if (gen != generation) break;
                            channelSeq++;
                            if (state.Joining.Length == 0)
                            {
                                state.InVoice = false; state.Channel = state.ChannelId = state.GuildId = ""; state.Join = JoinResult.None; state.Streaming = false; state.StreamName = ""; state.StreamPid = 0;
                                changed = true;
                            }
                        }
                        if (changed) post(delegate { var h = Changed; if (h != null) h(); });
                    }
                    else if (p != null)
                    {
                        int seq;
                        bool cleared = false;
                        lock (gate)
                        {
                            if (gen != generation) break;
                            seq = ++channelSeq;
                            if (state.Join != JoinResult.None) { state.Join = JoinResult.None; cleared = true; }
                        }
                        if (cleared) post(delegate { var h = Changed; if (h != null) h(); });
                        Task.Run(() => ReadChannel(p, gen, seq, 0));
                    }
                    break;
                }
                case "SCREENSHARE_STATE_UPDATE":
                    bool on = Json.Flag(data, false, "active");
                    int pid = Json.Int(data, 0, "pid");
                    string app = Json.Str(data, "application", "name") ?? "";
                    if (on && pid <= 0) pid = sharePid;       // Discord did not say which program: the one we started, if we did
                    if (!on) sharePid = 0;
                    Set(gen, s => { if (on && s.Notice == DiscordNotice.ShareRefused) s.Notice = DiscordNotice.None; s.Streaming = on; s.StreamPid = on ? pid : 0; s.StreamName = on ? app : ""; });
                    break;
            }
        }

        // ------------------------------------------------------------------ what the island can ask for

        /// <summary>Writing to the pipe can wait, so it is never done on the UI thread.</summary>
        /// <param name="then">gets Discord's answer</param>
        void Command(string cmd, object args, Action<int, Reply> then)
        {
            var p = pipe;
            int gen = generation;
            if (p == null || state.Status != DiscordStatus.Ready) return;
            Note(gen, DiscordNotice.None, 0);
            Task.Run(async () =>
            {
                try
                {
                    var r = await p.Call(cmd, args).ConfigureAwait(false);
                    if (!r.Ok) Log.Write("Discord refused " + cmd + ": " + r.Code);
                    then(gen, r);
                }
                catch (Exception ex) { Log.Write("Discord command failed: " + ex.GetType().Name); }
            });
        }

        int noticeSeq, shareSeq;
        internal int NoticeMs = 6000, ShareWaitMs = 5000;

        /// <summary>Shows a line for a while. None takes the line away.</summary>
        void Note(int gen, DiscordNotice n, int ms)
        {
            int seq;
            lock (gate)
            {
                if (gen != generation) return;
                seq = ++noticeSeq;
                if (state.Notice == n) { if (n == DiscordNotice.None) return; }
                state.Notice = n;
            }
            post(delegate { var h = Changed; if (h != null) h(); });
            if (n == DiscordNotice.None) return;
            Task.Run(async () =>
            {
                await Task.Delay(ms).ConfigureAwait(false);
                bool cleared = false;
                lock (gate) { if (gen == generation && seq == noticeSeq) { state.Notice = DiscordNotice.None; cleared = true; } }
                if (cleared) post(delegate { var h = Changed; if (h != null) h(); });
            });
        }

        /// <summary>
        /// Muting while deafened: Discord counts that as muted already. "Not muted" is what brings both the sound and the
        /// microphone back, as the button in Discord does; only ending the deafening can leave the microphone off.
        /// </summary>
        public void SetMuted(bool mute) { SetVoice("mute", mute); }
        public void SetDeafened(bool deaf) { SetVoice("deaf", deaf); }

        void SetVoice(string what, bool on)
        {
            Command("SET_VOICE_SETTINGS", new Dictionary<string, object> { { what, on } }, (gen, r) =>
            {
                if (r.Ok) ReadVoice(gen, r.Data);
                bool kept = r.Ok && Json.Flag(r.Data, on, what) != on;      // it said yes and did nothing
                if (kept) Log.Write("Discord did not change " + what + ".");
                if (!r.Ok || kept) Note(gen, DiscordNotice.Refused, NoticeMs);
            });
        }

        public void Play(DiscordSound s)
        {
            bool home = State.IsHome(s);
            Command("PLAY_SOUNDBOARD_SOUND", new Dictionary<string, object> { { "guild_id", s.Guild }, { "sound_id", s.Id } }, (gen, r) =>
            {
                if (r.Ok) { if (!home) Set(gen, x => x.SoundsAnywhere = true); return; }
                bool elsewhere = r.Code == InvalidSound && !home;
                if (elsewhere) Set(gen, x => x.SoundsAnywhere = false);
                Note(gen, elsewhere ? DiscordNotice.SoundElsewhere : r.Code == InvalidPermissions ? DiscordNotice.SoundNoRight : DiscordNotice.Refused, NoticeMs);
            });
        }

        /// <summary>Starts sharing the windows of this program. Without a program Discord would show its own picker, so that is never asked.</summary>
        public void StartShare(int pid)
        {
            if (pid <= 0) return;
            sharePid = pid;
            int seq = Interlocked.Increment(ref shareSeq);
            Command("TOGGLE_SCREENSHARE", new Dictionary<string, object> { { "pid", pid } }, (gen, r) =>
            {
                if (!r.Ok) { sharePid = 0; Note(gen, DiscordNotice.ShareRefused, NoticeMs * 3); return; }
                // Discord says yes to any program, but only starts those it has recognised as a game. The others end at once, without a word.
                Task.Run(async () =>
                {
                    await Task.Delay(ShareWaitMs).ConfigureAwait(false);
                    if (gen != generation || seq != shareSeq) return;
                    var now = State;
                    if (now.Streaming || !now.InVoice || !now.ShareKnown) return;
                    sharePid = 0;
                    Log.Write("Discord did not start the share.");
                    Note(gen, DiscordNotice.ShareRefused, NoticeMs * 3);
                });
            });
        }

        /// <summary>Stops the share of the program we know about. Nothing is sent when it is not known, because Discord would only open its picker.</summary>
        /// <returns>false if it cannot be stopped from here</returns>
        public bool StopShare()
        {
            int pid = state.StreamPid > 0 ? state.StreamPid : sharePid;
            if (pid <= 0) return false;
            Interlocked.Increment(ref shareSeq);
            Command("TOGGLE_SCREENSHARE", new Dictionary<string, object> { { "pid", pid } }, (gen, r) => { if (!r.Ok) Note(gen, DiscordNotice.Refused, NoticeMs); });
            return true;
        }

        // ------------------------------------------------------------------ voice channels

        /// <summary>Clears the line of a failed join so the real state shows again.</summary>
        public void ClearJoin()
        {
            bool clear;
            lock (gate) { clear = state.Join != JoinResult.None; state.Join = JoinResult.None; }
            if (clear) post(delegate { var h = Changed; if (h != null) h(); });
        }

        public DiscordChannel[] ChannelsOf(string guild) { lock (gate) { DiscordChannel[] c; return channels.TryGetValue(guild, out c) ? c : null; } }

        /// <summary>Read again every time the list is opened; one request, not one per server.</summary>
        public void LoadGuilds()
        {
            var p = pipe; int gen, seq;
            lock (gate)
            {
                if (p == null || state.Status != DiscordStatus.Ready) return;
                gen = generation;
                seq = ++guildsSeq;
                state.Join = JoinResult.None;
                state.LoadingGuilds = true;
            }
            post(delegate { var h = Changed; if (h != null) h(); });
            Task.Run(async () =>
            {
                try
                {
                    var r = await p.Call("GET_GUILDS", null).ConfigureAwait(false);
                    if (!r.Ok)
                    {
                        Log.Write("Servers could not be read: " + r.Code);
                        bool need = Classify(r.Code, r.Message) == JoinResult.NeedScope, applied = false;
                        lock (gate)
                        {
                            if (gen == generation && guildsSeq == seq) { state.LoadingGuilds = false; if (need) state.Join = JoinResult.NeedScope; applied = true; }
                        }
                        if (applied) post(delegate { var h = Changed; if (h != null) h(); });
                        return;
                    }
                    var list = new List<DiscordGuild>();
                    foreach (var o in Json.List(r.Data, "guilds")) { string id = Json.Str(o, "id"); if (!string.IsNullOrEmpty(id)) list.Add(new DiscordGuild { Id = id, Name = Json.Str(o, "name") ?? "" }); }
                    var arr = list.ToArray();
                    bool done = false;
                    lock (gate) { if (gen == generation && guildsSeq == seq) { state.Guilds = arr; state.LoadingGuilds = false; done = true; } }
                    if (done) post(delegate { var h = Changed; if (h != null) h(); });
                }
                catch (Exception ex)
                {
                    Log.Write("Servers could not be read: " + ex.GetType().Name);
                    bool done = false;
                    lock (gate) { if (gen == generation && guildsSeq == seq) { state.LoadingGuilds = false; done = true; } }
                    if (done) post(delegate { var h = Changed; if (h != null) h(); });
                }
            });
        }

        /// <summary>The voice and stage channels of one server, asked for only when that server is opened.</summary>
        public void LoadChannels(string guild)
        {
            var p = pipe; int gen, seq;
            lock (gate)
            {
                if (p == null || state.Status != DiscordStatus.Ready || string.IsNullOrEmpty(guild)) return;
                gen = generation;
                seq = ++channelLoadSeq;
                channelLoads[guild] = seq;
                DiscordChannel[] cur;
                if (channels.TryGetValue(guild, out cur) && cur.Length == 0) channels.Remove(guild);
            }
            Task.Run(async () =>
            {
                try
                {
                    var r = await p.Call("GET_CHANNELS", new Dictionary<string, object> { { "guild_id", guild } }).ConfigureAwait(false);
                    var list = new List<DiscordChannel>();
                    if (!r.Ok) Log.Write("Channels could not be read: " + r.Code);
                    else
                        foreach (var o in Json.List(r.Data, "channels"))
                        {
                            var c = new DiscordChannel { Guild = guild, Id = Json.Str(o, "id") ?? "", Name = Json.Str(o, "name") ?? "", Type = Json.Int(o, -1, "type") };
                            if (c.Id.Length > 0 && c.IsVoice) list.Add(c);
                        }
                    bool applied = false;
                    lock (gate)
                    {
                        int latest;
                        if (gen == generation && channelLoads.TryGetValue(guild, out latest) && latest == seq) { channels[guild] = list.ToArray(); applied = true; }
                    }
                    if (applied) post(delegate { var h = Changed; if (h != null) h(); });
                }
                catch (Exception ex)
                {
                    Log.Write("Channels could not be read: " + ex.GetType().Name);
                    bool applied = false;
                    lock (gate)
                    {
                        int latest;
                        if (gen == generation && channelLoads.TryGetValue(guild, out latest) && latest == seq) { channels[guild] = new DiscordChannel[0]; applied = true; }
                    }
                    if (applied) post(delegate { var h = Changed; if (h != null) h(); });
                }
            });
        }

        const int InvalidPermissions = 4006, InvalidSound = 4018;

        public static JoinResult Classify(int code, string message)
        {
            // The same code means "you may not enter this channel" and "the sign-in lacks a right"; only the text tells them apart
            if (code == InvalidPermissions && (message ?? "").IndexOf("scope", StringComparison.OrdinalIgnoreCase) >= 0) return JoinResult.NeedScope;
            if (code == 5001 || code == -1) return JoinResult.Timeout;
            return JoinResult.Failed;
        }

        /// <summary>Only ever called for a click. If we are in another channel, the click is the approval to be moved, so it is forced.</summary>
        public void Join(string channelId)
        {
            var p = pipe; int gen, seq;
            bool force;
            lock (gate)
            {
                if (p == null || state.Status != DiscordStatus.Ready || string.IsNullOrEmpty(channelId)) return;
                gen = generation;
                seq = ++joinSeq;
                force = state.InVoice && state.ChannelId != channelId;
                state.Joining = channelId;
                state.Join = JoinResult.None;
            }
            post(delegate { var h = Changed; if (h != null) h(); });
            var args = new Dictionary<string, object> { { "channel_id", channelId }, { "timeout", 15 } };
            if (force) args["force"] = true;
            Task.Run(async () =>
            {
                try
                {
                    var r = await p.Call("SELECT_VOICE_CHANNEL", args, null, 20000).ConfigureAwait(false);
                    bool current;
                    lock (gate) current = gen == generation && seq == joinSeq;
                    if (!current) return;
                    if (r.Ok)
                    {
                        await ReadChannel(p, gen, seq).ConfigureAwait(false);
                        ClearJoining(gen, seq);
                    }
                    else
                    {
                        Log.Write("Joining a channel failed: " + r.Code);
                        var res = Classify(r.Code, r.Message);
                        bool applied = false;
                        lock (gate)
                        {
                            if (gen == generation && seq == joinSeq) { state.Joining = ""; state.Join = res; applied = true; }
                        }
                        if (applied) post(delegate { var h = Changed; if (h != null) h(); });
                    }
                }
                catch (Exception ex)
                {
                    Log.Write("Joining a channel failed: " + ex.GetType().Name);
                    ClearJoining(gen, seq);
                }
            });
        }

        void ClearJoining(int gen, int seq)
        {
            bool cleared = false;
            lock (gate) { if (gen == generation && seq == joinSeq && state.Joining.Length > 0) { state.Joining = ""; cleared = true; } }
            if (cleared) post(delegate { var h = Changed; if (h != null) h(); });
        }

        public void Leave()
        {
            var p = pipe; int gen;
            lock (gate)
            {
                if (p == null || state.Status != DiscordStatus.Ready) return;
                gen = generation;
                joinSeq++;
                state.Joining = "";
                state.Join = JoinResult.None;
            }
            post(delegate { var h = Changed; if (h != null) h(); });
            Task.Run(async () =>
            {
                try
                {
                    var r = await p.Call("SELECT_VOICE_CHANNEL", new Dictionary<string, object> { { "channel_id", null } }).ConfigureAwait(false);
                    if (r.Ok) await ReadChannel(p, gen, 0).ConfigureAwait(false);
                    else { Log.Write("Leaving the channel failed: " + r.Code); Note(gen, DiscordNotice.Refused, NoticeMs); }
                }
                catch (Exception ex) { Log.Write("Leaving the channel failed: " + ex.GetType().Name); }
            });
        }

        public static DiscordSound[] ReadSounds(object data)
        {
            var list = new List<DiscordSound>();
            foreach (var o in Json.List(new Dictionary<string, object> { { "x", data } }, "x"))
            {
                string id = Json.Str(o, "sound_id");
                if (string.IsNullOrEmpty(id)) continue;
                string name = Json.Str(o, "name") ?? "", emoji = Json.Str(o, "emoji_name") ?? "";
                list.Add(new DiscordSound { Id = id, Guild = Json.Str(o, "guild_id") ?? "0", Name = (emoji + " " + name).Trim(), Available = Json.Flag(o, true, "available") });
            }
            return list.ToArray();
        }

        public void LoadSounds()
        {
            var p = pipe;
            int gen = generation;
            if (p == null || state.Status != DiscordStatus.Ready) return;
            Task.Run(async () =>
            {
                try
                {
                    var r = await p.Call("GET_SOUNDBOARD_SOUNDS", null).ConfigureAwait(false);
                    if (r.Ok) { var sounds = ReadSounds(r.Data); Set(gen, s => s.Sounds = sounds); }
                }
                catch (Exception ex) { Log.Write("Soundboard could not be read: " + ex.GetType().Name); }
            });
        }
    }
}