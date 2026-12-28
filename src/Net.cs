using System;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace BetterNotifications
{
    sealed class NetRequest
    {
        public string Url;
        public string Body;                 // null: a GET; else a form that is posted
        public string Agent;                // the User-Agent; null: none
        public int StepMs;                  // connecting, the answer's start and each read; 0: the system's usual
        public int TotalMs;                 // the whole exchange; 0: no limit of its own
        public int MaxBytes = 1 << 20;      // a longer answer is refused
        internal Func<bool> Going;          // set by Send; asked right before the body leaves
        public bool Finish;                 // once its body is leaving, neither the switch nor ct ends it, only TotalMs: the answer must not be lost
    }

    sealed class NetAnswer
    {
        public int Status;
        public byte[] Body;
        public string To;       // where a redirect points, which is never followed here
    }

    /// <summary>
    /// The only way out of this computer. Nothing else in the app makes a web request (a test checks that), so the switch
    /// "Use the internet" holds for all of it: it is asked when a request is made and again when it is about to be sent,
    /// and switching it off cancels what is on the way (but see NetRequest.Finish). Addresses and answers never go to the log here.
    /// </summary>
    static class Net
    {
        static readonly object gate = new object();
        static bool on = true;
        static CancellationTokenSource all = new CancellationTokenSource();      // cancelled when the switch goes off

        /// <summary>Does the exchange. Tests put their own in its place, so that they never go online.</summary>
        internal static Func<NetRequest, CancellationToken, Task<NetAnswer>> Transport = Wire;

        static Net()
        {
            // The compiler that ships with Windows would otherwise start at SSL 3 and TLS 1.0
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;     // TLS 1.2
        }

        public static bool Enabled { get { lock (gate) return on; } }

        public static void Switch(bool use)
        {
            CancellationTokenSource old = null;
            lock (gate)
            {
                if (on == use) return;
                on = use;
                if (!use) { old = all; all = new CancellationTokenSource(); }
            }
            if (old != null) old.Cancel();
        }

        /// <summary>
        /// Throws OperationCanceledException when the internet is switched off, before or during the request, or ct says stop;
        /// TimeoutException after TotalMs; and what the web throws (WebException, for one with an error status).
        /// </summary>
        public static async Task<NetAnswer> Send(NetRequest rq, CancellationToken ct)
        {
            Uri u;
            if (!Uri.TryCreate(rq.Url, UriKind.Absolute, out u) || u.Scheme != "https") throw new ArgumentException("only https");
            CancellationToken off;
            lock (gate)
            {
                if (!on) throw new OperationCanceledException();
                off = all.Token;
            }
            ct.ThrowIfCancellationRequested();
            using (var cts = new CancellationTokenSource())
            {
                // The switch and ct end it, except a request to be finished that has started to leave
                var door = new object();
                bool gone = false, stopped = false;
                Action halt = () =>
                {
                    lock (door) { if (gone) return; stopped = true; }
                    cts.Cancel();
                };
                rq.Going = () =>
                {
                    lock (door)
                    {
                        if (stopped || ct.IsCancellationRequested || !Enabled) return false;
                        gone = rq.Finish;
                        return true;
                    }
                };
                using (ct.Register(halt))
                using (off.Register(halt))
                {
                    cts.Token.ThrowIfCancellationRequested();
                    var work = Transport(rq, cts.Token);
                    var stop = Task.Delay(rq.TotalMs > 0 ? rq.TotalMs : Timeout.Infinite, cts.Token);
                    var done = await Task.WhenAny(work, stop).ConfigureAwait(false);
                    bool cancelled = cts.IsCancellationRequested;
                    cts.Cancel();                   // ends the wait, and whatever of the request is still going on
                    if (cancelled) throw new OperationCanceledException();
                    if (done != work) throw new TimeoutException();
                    var answer = await work.ConfigureAwait(false);
                    if (answer != null && answer.Body != null && answer.Body.Length > rq.MaxBytes) throw new InvalidDataException("answer too large");
                    return answer;
                }
            }
        }

        /// <summary>The status a server refused with; 0: no server was reached.</summary>
        public static int StatusOf(WebException ex)
        {
            var r = ex == null ? null : ex.Response as HttpWebResponse;
            return r == null ? 0 : (int)r.StatusCode;
        }

        internal static Task<NetAnswer> Wire(NetRequest r, CancellationToken ct) { return Task.Run(() => Exchange(r, ct)); }

        static NetAnswer Exchange(NetRequest r, CancellationToken ct)
        {
            var rq = (HttpWebRequest)WebRequest.Create(r.Url);
            if (r.StepMs > 0) rq.Timeout = rq.ReadWriteTimeout = r.StepMs;
            rq.AllowAutoRedirect = false;       // nothing is sent anywhere but where it was meant to go
            rq.KeepAlive = false;       // no connection stays open behind a switch that goes off
            if (r.Agent != null) rq.UserAgent = r.Agent;
            using (ct.Register(rq.Abort))
            {
                if (ct.IsCancellationRequested || !Enabled) throw new OperationCanceledException();       // asked again at the moment of sending
                if (r.Body != null)
                {
                    var bytes = Encoding.ASCII.GetBytes(r.Body);
                    rq.Method = "POST";
                    rq.ContentType = "application/x-www-form-urlencoded";
                    // the body follows the headers at once, and is not kept for a second sending
                    rq.ServicePoint.Expect100Continue = false;
                    rq.AllowWriteStreamBuffering = false;
                    rq.ContentLength = bytes.Length;
                    var s = rq.GetRequestStream();      // looks the name up, connects and shakes hands, which can take long
                    if (r.Going != null && !r.Going())
                    {
                        rq.Abort();
                        throw new OperationCanceledException();
                    }
                    using (s) s.Write(bytes, 0, bytes.Length);
                }
                else if (r.Going != null && !r.Going()) throw new OperationCanceledException();
                using (var rs = (HttpWebResponse)rq.GetResponse())
                {
                    var answer = new NetAnswer { Status = (int)rs.StatusCode, To = rs.Headers["Location"] };
                    using (var s = rs.GetResponseStream()) answer.Body = ReadAll(s, r.MaxBytes);
                    return answer;
                }
            }
        }

        static byte[] ReadAll(Stream s, int most)
        {
            using (var ms = new MemoryStream())
            {
                var buf = new byte[16384];
                int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0)
                {
                    ms.Write(buf, 0, n);
                    if (ms.Length > most) throw new InvalidDataException("answer too large");
                }
                return ms.ToArray();
            }
        }
    }
}
