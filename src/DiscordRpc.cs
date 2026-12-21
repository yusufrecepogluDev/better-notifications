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
                var p = new NamedPipeClientStream(".", prefix + i, PipeDirection.InOut, PipeOptions.Asynchronous);
                try { await p.ConnectAsync(80).ConfigureAwait(false); }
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
            catch (Exception) { }
            Close();
        }

        bool Handle(Ipc.Packet p)
        {
            if (p.Op == Ipc.Ping) { Send(Ipc.Pong, p.Text); return true; }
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
            var tcs = new TaskCompletionSource<Reply>();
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

        /// <summary>The only place the app talks to the internet for Discord, and only to discord.com.</summary>
        public static async Task<string> Post(string body)
        {
            try
            {
                ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;     // TLS 1.2
                var rq = (HttpWebRequest)WebRequest.Create(TokenUrl);
                if (rq.RequestUri.Host != "discord.com" || rq.RequestUri.Scheme != "https") return null;
                rq.Method = "POST";
                rq.ContentType = "application/x-www-form-urlencoded";
                rq.UserAgent = "BetterNotifications";
                rq.Timeout = 15000;
                var bytes = Encoding.ASCII.GetBytes(body);
                using (var s = await rq.GetRequestStreamAsync().ConfigureAwait(false)) await s.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
                using (var rs = (HttpWebResponse)await rq.GetResponseAsync().ConfigureAwait(false))
                using (var r = new StreamReader(rs.GetResponseStream(), Encoding.UTF8)) return await r.ReadToEndAsync().ConfigureAwait(false);
            }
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
        public string ClientId = "", Access = "", Refresh = "", Secret = "";
        public DateTime Expires = DateTime.MinValue;       // UTC

        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("BetterNotifications Discord 1");

        public static string DefaultPath { get { return Path.Combine(Settings.Dir, "discord.dat"); } }

        public static DiscordVault Load(string path)
        {
            try
            {
                if (!File.Exists(path)) return new DiscordVault();
                var plain = ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy, DataProtectionScope.CurrentUser);
                var d = Json.Parse(Encoding.UTF8.GetString(plain));
                long ticks;
                return new DiscordVault
                {
                    ClientId = Json.Str(d, "client") ?? "", Access = Json.Str(d, "access") ?? "", Refresh = Json.Str(d, "refresh") ?? "", Secret = Json.Str(d, "secret") ?? "",
                    Expires = long.TryParse(Json.Str(d, "expires"), out ticks) ? new DateTime(ticks, DateTimeKind.Utc) : DateTime.MinValue,
                };
            }
            catch (Exception ex) { Log.Write("Discord sign-in file could not be read: " + ex.GetType().Name); return new DiscordVault(); }
        }

        public void Save(string path)
        {
            try
            {
                var d = new Dictionary<string, object> { { "client", ClientId }, { "access", Access }, { "refresh", Refresh }, { "secret", Secret }, { "expires", Expires.Ticks.ToString() } };
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string tmp = path + ".tmp";
                File.WriteAllBytes(tmp, ProtectedData.Protect(Encoding.UTF8.GetBytes(Json.Write(d)), Entropy, DataProtectionScope.CurrentUser));
                if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
            }
            catch (Exception ex) { Log.Write("Discord sign-in file could not be saved: " + ex.GetType().Name); }
        }

        public static void Delete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch (Exception) { } }
    }

    enum DiscordStatus { Off, NoSetup, Waiting, Connecting, SignIn, Ready, Denied }

    sealed class DiscordSound
    {
        public string Guild = "0", Id = "", Name = "";
        public string Key { get { return Guild + ":" + Id; } }
    }

    sealed class DiscordState
    {
        public DiscordStatus Status;
        public bool InVoice, Muted, Deafened, Streaming;
        public string Channel = "", StreamName = "";
        public int StreamPid;
        public DiscordSound[] Sounds = new DiscordSound[0];
        public DiscordState Copy() { return (DiscordState)MemberwiseClone(); }
    }

    /// <summary>
    /// Mute, deafen, soundboard and screen sharing of the Discord app, over its local connection. It signs in only when
    /// the user asks, and after that reconnects quietly, with longer and longer waits while Discord is not there.
    /// </summary>
    sealed class DiscordLink : IDisposable
    {
        const int FirstWait = 4000, LongestWait = 60000;
        static readonly string[][] ScopeSets =
        {
            new[] { "rpc" },
            new[] { "rpc", "rpc.voice.read", "rpc.voice.write", "rpc.screenshare.read", "rpc.screenshare.write" },
        };

        readonly Action<Action> post;
        readonly string vaultPath, prefix;
        readonly object gate = new object();
        DiscordState state = new DiscordState();
        string clientId = "";
        int generation;
        bool signInAsked;
        TaskCompletionSource<bool> wake = new TaskCompletionSource<bool>();
        DiscordPipe pipe;

        public event Action Changed;      // on the UI thread

        /// <param name="post">runs something on the UI thread</param>
        public DiscordLink(Action<Action> post, string vaultPath, string pipePrefix)
        {
            this.post = post; this.vaultPath = vaultPath; prefix = pipePrefix;
        }

        public DiscordState State { get { lock (gate) return state.Copy(); } }
        public bool HasSecret { get { return DiscordVault.Load(vaultPath).Secret.Length > 0; } }

        public static bool ValidId(string id) { return !string.IsNullOrEmpty(id) && id.Length >= 15 && id.Length <= 22 && id.Trim().Length == id.Length && IsDigits(id); }
        static bool IsDigits(string s) { foreach (char c in s) if (c < '0' || c > '9') return false; return true; }

        void Update(Action<DiscordState> change)
        {
            lock (gate) change(state);
            post(delegate { var h = Changed; if (h != null) h(); });
        }

        // ------------------------------------------------------------------ switching on and off

        /// <summary>Call whenever the settings change.</summary>
        public void Configure(bool on, string id)
        {
            id = (id ?? "").Trim();
            if (on && ValidId(id) && id == clientId && generation > 0 && state.Status != DiscordStatus.Off && state.Status != DiscordStatus.NoSetup) return;
            Stop();
            clientId = id;
            if (!on) { Update(s => s.Status = DiscordStatus.Off); return; }
            if (!ValidId(id)) { Update(s => s.Status = DiscordStatus.NoSetup); return; }
            Update(s => s.Status = DiscordStatus.Waiting);
            Loop(++generation);
        }

        void Stop()
        {
            generation++;
            var p = pipe; pipe = null;
            if (p != null) p.Dispose();
            var w = wake; wake = new TaskCompletionSource<bool>(); w.TrySetResult(true);
            signInAsked = false;
            Update(s => { s.InVoice = s.Muted = s.Deafened = s.Streaming = false; s.Channel = s.StreamName = ""; s.StreamPid = 0; });
        }

        public void Dispose() { Changed = null; Stop(); }

        /// <summary>The user pressed Connect: the next connection asks Discord for permission.</summary>
        public void SignIn()
        {
            if (state.Status == DiscordStatus.Off || state.Status == DiscordStatus.NoSetup) return;
            signInAsked = true;
            var w = wake; wake = new TaskCompletionSource<bool>(); w.TrySetResult(true);
        }

        public void SignOut()
        {
            DiscordVault.Delete(vaultPath);
            string id = clientId;
            bool was = state.Status != DiscordStatus.Off && state.Status != DiscordStatus.NoSetup;
            Stop();
            clientId = "";
            if (was) Configure(true, id);
        }

        public void SetSecret(string secret)
        {
            var v = DiscordVault.Load(vaultPath);
            v.Secret = (secret ?? "").Trim();
            v.Save(vaultPath);
        }

        // ------------------------------------------------------------------ the connection

        async void Loop(int gen)
        {
            int wait = FirstWait;
            while (gen == generation)
            {
                bool wasReady = false;
                try { wasReady = await Session(gen).ConfigureAwait(false); }
                catch (Exception ex) { Log.Write("Discord connection failed: " + ex.GetType().Name); }
                if (gen != generation) return;
                if (!wasReady) signInAsked = false;      // Discord was not there: do not pop up a request when it starts later
                if (state.Status != DiscordStatus.Denied) Update(s => s.Status = DiscordStatus.Waiting);
                var w = wake;
                if (!signInAsked) await Task.WhenAny(w.Task, Task.Delay(wait)).ConfigureAwait(false);
                wait = wasReady ? FirstWait : Math.Min(wait * 2, LongestWait);
            }
        }

        /// <returns>true if the connection was up and working until it ended</returns>
        async Task<bool> Session(int gen)
        {
            var closed = new TaskCompletionSource<bool>();
            var p = await DiscordPipe.Open(prefix, clientId, d => { d.Closed += () => closed.TrySetResult(true); d.Event += OnEvent; return true; }).ConfigureAwait(false);
            if (p == null)
            {
                if (DiscordPipe.LastRefusal.Length > 0) Update(s => s.Status = DiscordStatus.Denied);
                return false;
            }
            if (gen != generation) { p.Dispose(); return false; }
            pipe = p;
            Update(s => s.Status = DiscordStatus.Connecting);
            try
            {
                if (!await SignInWith(p, gen, closed).ConfigureAwait(false)) return false;
                signInAsked = false;
                await Prepare(p).ConfigureAwait(false);
                Update(s => s.Status = DiscordStatus.Ready);
                await closed.Task.ConfigureAwait(false);
                return true;
            }
            finally
            {
                p.Dispose();
                if (ReferenceEquals(pipe, p)) pipe = null;
                if (gen == generation) Update(s => { s.InVoice = s.Muted = s.Deafened = s.Streaming = false; s.Channel = s.StreamName = ""; s.StreamPid = 0; });
            }
        }

        async Task<bool> Authenticate(DiscordPipe p, string token)
        {
            var r = await p.Call("AUTHENTICATE", new Dictionary<string, object> { { "access_token", token } }).ConfigureAwait(false);
            return r.Ok;
        }

        /// <summary>Signs in with what is stored; asks Discord only if the user pressed Connect.</summary>
        async Task<bool> SignInWith(DiscordPipe p, int gen, TaskCompletionSource<bool> closed)
        {
            var v = DiscordVault.Load(vaultPath);
            if (v.ClientId == clientId && v.Access.Length > 0)
            {
                if (v.Expires < DateTime.UtcNow.AddMinutes(5) && v.Refresh.Length > 0) await Renew(v).ConfigureAwait(false);
                if (v.Access.Length > 0 && await Authenticate(p, v.Access).ConfigureAwait(false)) return true;
                if (v.Refresh.Length > 0 && await Renew(v).ConfigureAwait(false) && await Authenticate(p, v.Access).ConfigureAwait(false)) return true;
            }
            while (gen == generation && !p.IsClosed)
            {
                var w = wake;
                if (signInAsked)
                {
                    signInAsked = false;
                    Update(s => s.Status = DiscordStatus.Connecting);
                    if (await Ask(p).ConfigureAwait(false)) return true;
                    Update(s => s.Status = DiscordStatus.Denied);
                }
                else Update(s => { if (s.Status != DiscordStatus.Denied) s.Status = DiscordStatus.SignIn; });
                if (!signInAsked) await Task.WhenAny(w.Task, closed.Task).ConfigureAwait(false);
            }
            return false;
        }

        async Task<bool> Renew(DiscordVault v)
        {
            string text = await DiscordAuth.Post(DiscordAuth.RefreshBody(clientId, v.Refresh, v.Secret)).ConfigureAwait(false);
            if (text == null || !DiscordAuth.ReadTokens(text, v, DateTime.UtcNow)) { v.Access = ""; return false; }
            v.ClientId = clientId;
            v.Save(vaultPath);
            return true;
        }

        /// <summary>Discord shows its own permission window; the code that comes out is traded for tokens at discord.com.</summary>
        async Task<bool> Ask(DiscordPipe p)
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
                if (!r.Ok) { Log.Write("Discord did not authorize: " + r.Code); if (r.Code == 5000 || r.Code == 4009) return false; continue; }
                string code = Json.Str(r.Data, "code");
                if (string.IsNullOrEmpty(code)) return false;
                string text = await DiscordAuth.Post(DiscordAuth.ExchangeBody(clientId, code, verifier, v.Secret)).ConfigureAwait(false);
                if (text == null || !DiscordAuth.ReadTokens(text, v, DateTime.UtcNow)) return false;
                v.ClientId = clientId;
                v.Save(vaultPath);
                return await Authenticate(p, v.Access).ConfigureAwait(false);
            }
            return false;
        }

        /// <summary>Listens for changes and reads what is true now.</summary>
        async Task Prepare(DiscordPipe p)
        {
            foreach (var evt in new[] { "VOICE_SETTINGS_UPDATE", "VOICE_CHANNEL_SELECT", "SCREENSHARE_STATE_UPDATE" })
                await p.Call("SUBSCRIBE", null, evt, 4000).ConfigureAwait(false);
            var vs = await p.Call("GET_VOICE_SETTINGS", null).ConfigureAwait(false);
            if (vs.Ok) ReadVoice(vs.Data);
            await ReadChannel(p).ConfigureAwait(false);
        }

        void ReadVoice(object data)
        {
            if (data == null) return;
            bool mute = Json.Flag(data, false, "mute"), deaf = Json.Flag(data, false, "deaf");
            Update(s => { s.Muted = mute; s.Deafened = deaf; });
        }

        async Task ReadChannel(DiscordPipe p)
        {
            var c = await p.Call("GET_SELECTED_VOICE_CHANNEL", null).ConfigureAwait(false);
            if (!c.Ok) return;
            string name = c.Data == null ? null : (Json.Str(c.Data, "name") ?? "");
            Update(s => { s.InVoice = name != null; s.Channel = name ?? ""; if (name == null) { s.Streaming = false; s.StreamName = ""; s.StreamPid = 0; } });
        }

        void OnEvent(string evt, object data)
        {
            switch (evt)
            {
                case "VOICE_SETTINGS_UPDATE": ReadVoice(data); break;
                case "VOICE_CHANNEL_SELECT":
                    var p = pipe;
                    if (Json.Str(data, "channel_id") == null) Update(s => { s.InVoice = false; s.Channel = ""; s.Streaming = false; s.StreamName = ""; s.StreamPid = 0; });
                    else if (p != null) { var ignored = ReadChannel(p); }
                    break;
                case "SCREENSHARE_STATE_UPDATE":
                    bool on = Json.Flag(data, false, "active");
                    int pid = Json.Int(data, 0, "pid");
                    string app = Json.Str(data, "application", "name") ?? "";
                    Update(s => { s.Streaming = on; s.StreamPid = on ? pid : 0; s.StreamName = on ? app : ""; });
                    break;
            }
        }

        // ------------------------------------------------------------------ what the island can ask for

        async void Command(string cmd, object args, bool voiceSettings)
        {
            var p = pipe;
            if (p == null || state.Status != DiscordStatus.Ready) return;
            try
            {
                var r = await p.Call(cmd, args).ConfigureAwait(false);
                if (!r.Ok) Log.Write("Discord refused " + cmd + ": " + r.Code);
                else if (voiceSettings) ReadVoice(r.Data);
            }
            catch (Exception ex) { Log.Write("Discord command failed: " + ex.GetType().Name); }
        }

        public void SetMuted(bool mute) { Command("SET_VOICE_SETTINGS", new Dictionary<string, object> { { "mute", mute } }, true); }
        public void SetDeafened(bool deaf) { Command("SET_VOICE_SETTINGS", new Dictionary<string, object> { { "deaf", deaf } }, true); }

        public void Play(DiscordSound s)
        {
            Command("PLAY_SOUNDBOARD_SOUND", new Dictionary<string, object> { { "guild_id", s.Guild }, { "sound_id", s.Id } }, false);
        }

        /// <summary>Starts sharing the windows of this program, or stops sharing if it is running.</summary>
        public void ToggleShare(int pid)
        {
            Command("TOGGLE_SCREENSHARE", pid > 0 ? new Dictionary<string, object> { { "pid", pid } } : null, false);
        }

        public static DiscordSound[] ReadSounds(object data)
        {
            var list = new List<DiscordSound>();
            foreach (var o in Json.List(new Dictionary<string, object> { { "x", data } }, "x"))
            {
                string id = Json.Str(o, "sound_id");
                if (string.IsNullOrEmpty(id)) continue;
                string name = Json.Str(o, "name") ?? "", emoji = Json.Str(o, "emoji_name") ?? "";
                list.Add(new DiscordSound { Id = id, Guild = Json.Str(o, "guild_id") ?? "0", Name = (emoji + " " + name).Trim() });
            }
            return list.ToArray();
        }

        public async void LoadSounds()
        {
            var p = pipe;
            if (p == null || state.Status != DiscordStatus.Ready) return;
            try
            {
                var r = await p.Call("GET_SOUNDBOARD_SOUNDS", null).ConfigureAwait(false);
                if (r.Ok) { var sounds = ReadSounds(r.Data); Update(s => s.Sounds = sounds); }
            }
            catch (Exception ex) { Log.Write("Soundboard could not be read: " + ex.GetType().Name); }
        }
    }
}
